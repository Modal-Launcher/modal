using Modal.Core.Security;
using Modal.Core.Util;

namespace Modal.Core.Modules;

/// <summary>
/// "instances.files": which files of an instance a module may read and write. Text only (configs, options, notes), inside
/// the instance's game folder, never in the folders that hold code (mods, scripts), and never a program or a mod: a
/// module can change how a game is set up, but it can't put anything there that runs.
/// </summary>
public static class ModuleFiles
{
    public const int MaxBytes = 1024 * 1024;

    /// <summary>Kinds of file it may touch: text that games and mods read as settings.</summary>
    private static readonly HashSet<string> TextKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".json", ".json5", ".toml", ".properties", ".cfg", ".conf", ".yml", ".yaml", ".ini", ".mcmeta", ".snbt", ".csv", ".md", ".lang",
    };

    /// <summary>Folders whose files run (or are loaded as code) in the game: not reachable at all.</summary>
    private static readonly HashSet<string> CodeFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "mods", "coremods", "kubejs", "scripts", "libraries", "natives", "plugins", "jarmods", "resourcepacks", "shaderpacks", "versions",
    };

    /// <summary>
    /// The full path of <paramref name="relative"/> in <paramref name="gameDirectory"/>, or a <see cref="ModuleException"/>
    /// saying why it can't be reached. For listing (<paramref name="folder"/>), a folder rather than a text file.
    /// </summary>
    public static string Resolve(string gameDirectory, string relative, bool folder = false) => Find(gameDirectory, relative, folder).Path;

    /// <summary><see cref="Resolve"/>, with the folder the path is allowed in (another instance's, through a link).</summary>
    private static (string Folder, string Path) Find(string gameDirectory, string relative, bool folder = false)
    {
        relative = (relative ?? "").Replace('\\', '/').Trim('/');
        var parts = relative.Length == 0 ? Array.Empty<string>() : relative.Split('/');
        if (parts.Length > 12 || parts.Any(p => !SafePaths.IsSafeName(p)))
            throw new ModuleException($"\"{Short(relative)}\" isn't a path inside the instance.");
        if (parts.Length > 0) RefuseCode(gameDirectory, parts[0]);
        if (!folder && (parts.Length == 0 || !TextKinds.Contains(Path.GetExtension(parts[^1]))))
            throw new ModuleException($"Modules can only read and write text files (like .json, .toml or .txt), not \"{Short(relative)}\".");
        var full = Path.GetFullPath(Path.Combine(new[] { gameDirectory }.Concat(parts).ToArray()));
        if (parts.Length > 0 && !SafePaths.IsInside(full, gameDirectory))
            throw new ModuleException($"\"{Short(relative)}\" isn't inside the instance.");
        var place = Place(full, gameDirectory, relative);
        // A link can give another name to a folder or a file that's closed
        if (place.Path != full)
        {
            RefuseCode(place.Folder, Path.GetRelativePath(place.Folder, place.Path).Split(Path.DirectorySeparatorChar)[0]);
            if (!folder && !TextKinds.Contains(Path.GetExtension(place.Path)))
                throw new ModuleException($"Modules can only read and write text files (like .json, .toml or .txt), not \"{Short(relative)}\".");
        }
        return place;
    }

    private static void RefuseCode(string gameDirectory, string name)
    {
        if (CodeFolders.Contains(name) || IsShortName(gameDirectory, name))
            throw new ModuleException($"Modules can't reach {name}/: what's there runs in the game.");
    }

    /// <summary>The short name Windows keeps for a folder ("RESOUR~1" for resourcepacks): it opens, but isn't in the listing.</summary>
    private static bool IsShortName(string gameDirectory, string name) =>
        OperatingSystem.IsWindows() && name.Contains('~') && Directory.Exists(Path.Combine(gameDirectory, name))
        && !Directory.EnumerateDirectories(gameDirectory).Any(d => string.Equals(Path.GetFileName(d), name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Where <paramref name="path"/> really is, every link on the way followed to its end, and the folder it's allowed in.
    /// A link may only lead into the game folder of this instance or another, or into the shared pool (Sync's do): the
    /// game can make links too, and an instance's own settings, next to its game folder, say what runs. Only links below
    /// the game folder count: the player's home can be one itself (Fedora Silverblue and Bazzite link /home to /var/home).
    /// </summary>
    private static (string Folder, string Path) Place(string path, string gameDirectory, string relative)
    {
        if (!SafeFiles.PassesThroughLink(gameDirectory, path)) return (gameDirectory, path);
        var instances = Path.GetDirectoryName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(gameDirectory))!)!;
        if (SafeFiles.RealPath(path) is { } real)
        {
            var folders = new List<string?> { SafeFiles.RealPath(gameDirectory), SafeFiles.RealPath(Path.Combine(Path.GetDirectoryName(instances)!, "shared")) };
            if (SafeFiles.RealPath(instances) is { } all && SafePaths.IsInside(real, all))
                folders.Add(Path.Combine(all, Path.GetRelativePath(all, real).Split(Path.DirectorySeparatorChar)[0], Path.GetFileName(Path.TrimEndingDirectorySeparator(gameDirectory))));
            if (folders.OfType<string>().FirstOrDefault(f => SafePaths.IsInside(real, f)) is { } folder) return (folder, real);
        }
        throw new ModuleException($"\"{Short(relative)}\" leads outside Modal's instances.");
    }

    public static string Read(string gameDirectory, string relative)
    {
        var (folder, path) = Find(gameDirectory, relative);
        using var file = SafeFiles.OpenRead(folder, path) ?? throw new ModuleException($"There's no {Short(relative)} in that instance.");
        if (file.Length > MaxBytes) throw new ModuleException($"{Short(relative)} is bigger than modules can read (1 MB).");
        using var reader = new StreamReader(file);
        return reader.ReadToEnd();
    }

    public static void Write(string gameDirectory, string relative, string text)
    {
        var (folder, path) = Find(gameDirectory, relative);
        if (System.Text.Encoding.UTF8.GetByteCount(text) > MaxBytes) throw new ModuleException("That's more than modules can write at once (1 MB).");
        SafeFiles.WriteAllText(folder, path, text);
    }

    /// <summary>What's in a folder of the instance: its folders (ending in "/") and the text files modules can open.</summary>
    public static IReadOnlyList<string> List(string gameDirectory, string relative)
    {
        var path = Resolve(gameDirectory, relative, folder: true);
        if (!Directory.Exists(path)) return Array.Empty<string>();
        var atTop = path.TrimEnd('/', '\\').Length <= gameDirectory.TrimEnd('/', '\\').Length;
        return Directory.EnumerateDirectories(path).Select(Path.GetFileName).OfType<string>()
            .Where(n => !atTop || !CodeFolders.Contains(n)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Select(n => n + "/")
            .Concat(Directory.EnumerateFiles(path).Select(Path.GetFileName).OfType<string>().Where(n => TextKinds.Contains(Path.GetExtension(n)))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            .Take(500).ToList();
    }

    // ------------------------------------------------------------ "instances.unsafe"

    /// <summary>What the red permission may put in an instance: mods and archives, and the text kinds. Still no programs.</summary>
    private static readonly HashSet<string> UnsafeKinds = new(StringComparer.OrdinalIgnoreCase) { ".jar", ".zip", ".litemod" };

    /// <summary>
    /// A path for a file a module adds or removes with the red permission (each time asked about): any folder of the game
    /// folder, mods/ included, but still only inside it, and never a Windows or shell program.
    /// </summary>
    public static string ResolveAny(string gameDirectory, string relative)
    {
        relative = (relative ?? "").Replace('\\', '/').Trim('/');
        var parts = relative.Length == 0 ? Array.Empty<string>() : relative.Split('/');
        if (parts.Length == 0 || parts.Length > 12 || parts.Any(p => !SafePaths.IsSafeName(p)))
            throw new ModuleException($"\"{Short(relative)}\" isn't a path inside the instance.");
        var kind = Path.GetExtension(parts[^1]);
        if (!UnsafeKinds.Contains(kind) && !TextKinds.Contains(kind))
            throw new ModuleException($"Modules can't add or remove \"{Short(parts[^1])}\": only mods, archives and text files.");
        var full = Path.GetFullPath(Path.Combine(new[] { gameDirectory }.Concat(parts).ToArray()));
        if (!SafePaths.IsInside(full, gameDirectory)) throw new ModuleException($"\"{Short(relative)}\" isn't inside the instance.");
        return full;
    }

    /// <summary>A Java to run with: an existing java or javaw program, and nothing else by another name.</summary>
    public static string ResolveJava(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new ModuleException("That isn't a file on this PC.");
        if (Path.GetFileNameWithoutExtension(path).ToLowerInvariant() is not ("java" or "javaw"))
            throw new ModuleException("A Java program is called java or javaw.");
        return Path.GetFullPath(path);
    }

    // ------------------------------------------------------------ "logs"

    private const int MaxLogBytes = 512 * 1024;
    private const int MaxUnpackedLogBytes = 16 * 1024 * 1024;

    /// <summary>Its logs and crash reports, newest first ("logs/latest.log", "crash-reports/crash-….txt").</summary>
    public static IReadOnlyList<(string Name, long Size, DateTime Modified)> ListLogs(string gameDirectory)
    {
        var list = new List<(string, long, DateTime)>();
        foreach (var folder in new[] { "logs", "crash-reports" })
        {
            var dir = new DirectoryInfo(Place(Path.Combine(gameDirectory, folder), gameDirectory, folder).Path);
            if (!dir.Exists) continue;
            foreach (var file in dir.EnumerateFiles())
                if (file.Extension.ToLowerInvariant() is ".log" or ".gz" or ".txt") list.Add(($"{folder}/{file.Name}", file.Length, file.LastWriteTimeUtc));
        }
        return list.OrderByDescending(f => f.Item3).Take(300).ToList();
    }

    /// <summary>The end of one of those (unpacked if it's .gz): at most 512 KB, the newest part.</summary>
    public static string ReadLog(string gameDirectory, string name)
    {
        var parts = (name ?? "").Replace('\\', '/').Split('/');
        if (parts.Length != 2 || parts[0] is not ("logs" or "crash-reports") || !SafePaths.IsSafeName(parts[1])
            || Path.GetExtension(parts[1]).ToLowerInvariant() is not (".log" or ".gz" or ".txt"))
            throw new ModuleException($"\"{Short(name ?? "")}\" isn't one of its logs.");
        var path = Path.Combine(gameDirectory, parts[0], parts[1]);
        if (!File.Exists(path)) throw new ModuleException($"There's no {parts[1]} in that instance.");
        (var folder, path) = Place(path, gameDirectory, parts[1]);
        using var file = SafeFiles.OpenRead(folder, path) ?? throw new ModuleException($"There's no {parts[1]} in that instance.");
        byte[] bytes;
        if (path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
        {
            using var unzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress);
            using var unpacked = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            // (A small .gz can unpack to a lot: only so much of it is ever looked at)
            while (unpacked.Length < MaxUnpackedLogBytes && (read = unzip.Read(chunk)) > 0) unpacked.Write(chunk, 0, read);
            bytes = unpacked.ToArray();
        }
        else
        {
            file.Seek(Math.Max(0, file.Length - MaxLogBytes), SeekOrigin.Begin);
            using var rest = new MemoryStream();
            file.CopyTo(rest);
            bytes = rest.ToArray();
        }
        var start = Math.Max(0, bytes.Length - MaxLogBytes);
        return System.Text.Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
    }

    private static string Short(string text) => text.Length > 60 ? text[..60] + "…" : text;
}
