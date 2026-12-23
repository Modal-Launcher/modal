using Modal.Core.Linux;

namespace Modal.Core.Java;

/// <param name="Path">Its java program.</param>
/// <param name="Version">As it calls itself: "21.0.13", "1.8.0_442".</param>
/// <param name="Maker">Who built it ("Eclipse Adoptium"), or null.</param>
public sealed record InstalledJava(string Path, int MajorVersion, string Version, string? Maker);

/// <summary>
/// The Javas already on this computer, where systems, their package managers and developers' tools put them. Read from
/// the "release" file each one has; none is started.
/// </summary>
public static class JavaFinder
{
    public static IReadOnlyList<InstalledJava> Find() => OperatingSystem.IsLinux() ? Find(LinuxHost.Current) : ReadAll(Homes(), null);

    /// <summary>The ones on a Linux computer.</summary>
    public static IReadOnlyList<InstalledJava> Find(LinuxHost host) => ReadAll(LinuxHomes(host), host);

    private static IReadOnlyList<InstalledJava> ReadAll(IEnumerable<string> homes, LinuxHost? host)
    {
        var found = new List<InstalledJava>();
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var home in homes)
        {
            try
            {
                // "/usr/lib/jvm/default" and friends are links to one of the others: each Java once, by where it really is.
                var folder = host is null ? home : host.At(home);
                if (!Directory.Exists(folder)) continue;
                var real = new DirectoryInfo(folder).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? Path.GetFullPath(folder);
                if (!seen.Add(real)) continue;
                var java = Path.Combine(real, "bin", OperatingSystem.IsWindows() && host is null ? "java.exe" : "java");
                if (!File.Exists(java)) continue;
                var (version, maker) = ReadRelease(Path.Combine(real, "release"));
                if (version is null && Path.GetFileName(real) == "jre") (version, maker) = ReadRelease(Path.Combine(real, "..", "release"));
                if (version is null) continue; // a folder with a program called java in it
                found.Add(new InstalledJava(java, Major(version), version, maker));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // one that can't be read isn't one the game could run
            }
        }
        return found.OrderByDescending(j => j.MajorVersion).ThenByDescending(j => j.Version, StringComparer.Ordinal).ToList();
    }

    private static (string? Version, string? Maker) ReadRelease(string file)
    {
        if (!File.Exists(file)) return (null, null);
        string? version = null, maker = null;
        foreach (var line in File.ReadLines(file))
        {
            if (line.StartsWith("JAVA_VERSION=", StringComparison.Ordinal)) version = line["JAVA_VERSION=".Length..].Trim().Trim('"');
            else if (line.StartsWith("IMPLEMENTOR=", StringComparison.Ordinal)) maker = line["IMPLEMENTOR=".Length..].Trim().Trim('"');
        }
        return (string.IsNullOrEmpty(version) ? null : version, string.IsNullOrWhiteSpace(maker) || maker == "N/A" ? null : maker);
    }

    private static int Major(string version)
    {
        var parts = version.Split('.', '-', '+', '_');
        return parts[0] == "1" && parts.Length > 1 && int.TryParse(parts[1], out var old) ? old : int.TryParse(parts[0], out var major) ? major : 0;
    }

    private static IEnumerable<string> LinuxHomes(LinuxHost host)
    {
        IEnumerable<string> In(string folder, Func<string, bool>? which = null) =>
            host.Names(folder).Where(n => which?.Invoke(n) != false).SelectMany(n => new[] { $"{folder}/{n}", $"{folder}/{n}/jre" });
        static bool Named(string name) => name is "java" || new[] { "java-", "jdk", "jre", "openjdk-", "openj9-", "zulu", "graalvm" }.Any(s => name.StartsWith(s, StringComparison.Ordinal));

        if (host.Variable("JAVA_HOME") is { } own) yield return own;
        // Distributions' packages: most of them, Fedora and openSUSE's 64-bit folder, Oracle's RPM, Gentoo and AOSC, IBM's
        foreach (var folder in new[] { "/usr/lib/jvm", "/usr/lib64/jvm", "/usr/lib32/jvm", "/usr/java", "/opt/jdk", "/opt/jdks", "/opt/jvm", "/opt/ibm", "/app/jdk", "/usr/lib/sdk", "/run/current-system/sw/lib" })
            foreach (var home in In(folder)) yield return home;
        foreach (var folder in new[] { "/opt", "/usr/lib", "/usr/lib64", "/usr/local" })
            foreach (var home in In(folder, Named)) yield return home;
        // What developers' tools fetched into the home folder
        if (host.Variable("HOME") is { } user)
        {
            foreach (var folder in new[]
                     {
                         (host.Variable("SDKMAN_DIR") ?? user + "/.sdkman") + "/candidates/java",
                         (host.Variable("ASDF_DATA_DIR") ?? user + "/.asdf") + "/installs/java",
                         (host.Variable("MISE_DATA_DIR") ?? (host.Variable("XDG_DATA_HOME") ?? user + "/.local/share") + "/mise") + "/installs/java",
                         user + "/.jdks", user + "/.gradle/jdks", user + "/.jabba/jdk",
                     })
                foreach (var home in In(folder)) yield return home;
        }
        // The one "java" starts in a terminal: /usr/bin/java links to it through /etc/alternatives
        if (host.FindCommand("java") is { } command && Resolve(host.At(command)) is { } real && Path.GetDirectoryName(Path.GetDirectoryName(real)) is { } last)
            yield return last;
    }

    private static string? Resolve(string file)
    {
        try { return new FileInfo(file).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? file; }
        catch (IOException) { return null; }
    }

    private static IEnumerable<string> Homes()
    {
        static IEnumerable<string> In(string? folder) =>
            string.IsNullOrEmpty(folder) || !Directory.Exists(folder) ? Array.Empty<string>() : SafeFolders(folder);
        static IEnumerable<string> SafeFolders(string folder)
        {
            try { return Directory.GetDirectories(folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
        }

        if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } own) yield return own.Trim('"');
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var home in In(Path.Combine(user, ".jdks")).Concat(In(Path.Combine(user, ".gradle", "jdks")))) yield return home;
        if (OperatingSystem.IsWindows())
        {
            var programs = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            };
            foreach (var folder in programs)
                foreach (var maker in new[] { "Java", "Eclipse Adoptium", "Eclipse Foundation", "Microsoft", "Zulu", "BellSoft", "Semeru", "Amazon Corretto" })
                    foreach (var home in In(Path.Combine(folder, maker))) yield return home;
            foreach (var app in In(Path.Combine(user, "scoop", "apps"))) yield return Path.Combine(app, "current");
        }
        else
        {
            foreach (var home in In("/Library/Java/JavaVirtualMachines").Concat(In(Path.Combine(user, "Library", "Java", "JavaVirtualMachines"))))
                yield return Path.Combine(home, "Contents", "Home");
        }
    }
}
