using Modal.Core.Security;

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
    public static string Resolve(string gameDirectory, string relative, bool folder = false)
    {
        relative = (relative ?? "").Replace('\\', '/').Trim('/');
        var parts = relative.Length == 0 ? Array.Empty<string>() : relative.Split('/');
        if (parts.Length > 12 || parts.Any(p => !SafePaths.IsSafeName(p)))
            throw new ModuleException($"\"{Short(relative)}\" isn't a path inside the instance.");
        if (parts.Length > 0 && CodeFolders.Contains(parts[0]))
            throw new ModuleException($"Modules can't reach {parts[0]}/: what's there runs in the game.");
        if (!folder && (parts.Length == 0 || !TextKinds.Contains(Path.GetExtension(parts[^1]))))
            throw new ModuleException($"Modules can only read and write text files (like .json, .toml or .txt), not \"{Short(relative)}\".");
        var full = Path.GetFullPath(Path.Combine(new[] { gameDirectory }.Concat(parts).ToArray()));
        if (parts.Length > 0 && !SafePaths.IsInside(full, gameDirectory))
            throw new ModuleException($"\"{Short(relative)}\" isn't inside the instance.");
        return CheckLinks(full, gameDirectory, relative);
    }

    /// <summary>
    /// The folder holding Modal's instances. Links to a sibling instance, or to the shared pool, are fine.
    /// </summary>
    private static string InstancesRoot(string gameDirectory) =>
        Path.GetDirectoryName(Path.GetDirectoryName(gameDirectory.TrimEnd('/', '\\'))!)!;

    private static string SharedRoot(string instancesRoot) =>
        Path.Combine(Path.GetDirectoryName(instancesRoot.TrimEnd('/', '\\'))!, "shared");

    /// <summary>
    /// Every link in a path resolved, not just the final entry's: an ancestor of Modal's data can be a link too
    /// (Fedora Silverblue and Bazzite link /home to /var/home). ResolveLinkTarget alone only follows the last one.
    /// </summary>
    private static string RealPath(string path)
    {
        var full = Path.GetFullPath(path);
        var current = Path.GetPathRoot(full)!;
        var parts = full[current.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar,
            StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            current = Path.Combine(current, part);
            if (Info(current).LinkTarget is { } link)
                current = Path.GetFullPath(link, Path.GetDirectoryName(current)!);
        }
        return current;
    }

    /// <summary>
    /// Roots a resolved link may point into: another instance or the shared pool. Both the lexical path and the
    /// real path are listed so a linked ancestor of the instances folder doesn't make every file look outside.
    /// </summary>
    private static IReadOnlyList<string> AllowedRoots(string gameDirectory)
    {
        var instances = InstancesRoot(gameDirectory);
        var shared = SharedRoot(instances);
        var roots = new List<string> { instances, shared };
        foreach (var root in new[] { instances, shared })
        {
            var real = RealPath(root);
            if (!roots.Any(r => string.Equals(r, real, StringComparison.OrdinalIgnoreCase))) roots.Add(real);
        }
        return roots;
    }

    private static bool Allowed(string path, IReadOnlyList<string> roots) => roots.Any(r => SafePaths.IsInside(path, r));

    /// <summary>
    /// Follows a final link and returns the path actually opened, checking its target against the allowed roots.
    /// Only the final entry and links below the game folder are inspected: walking to the filesystem root would
    /// reject legitimate installs on systems whose home directory is itself a link.
    /// </summary>
    private static string CheckLinks(string path, string gameDirectory, string relative)
    {
        var roots = AllowedRoots(gameDirectory);
        var file = Info(path);
        FileSystemInfo target;
        try { target = file.ResolveLinkTarget(returnFinalTarget: true) ?? file; }
        catch (IOException)
        {
            // A file that does not exist yet (or a broken link) throws here. The checks below still examine the
            // final entry and every existing parent below the game folder.
            target = file;
        }
        if (!string.Equals(target.FullName, file.FullName, StringComparison.Ordinal) && !Allowed(target.FullName, roots))
            throw new ModuleException($"\"{Short(relative)}\" leads outside Modal's instances.");
        foreach (var item in BelowGameDirectory(file, gameDirectory))
            if (item.LinkTarget is { } link && !Allowed(Path.GetFullPath(link, ParentOf(item)!.FullName), roots))
                throw new ModuleException($"\"{Short(relative)}\" leads outside Modal's instances.");
        return target.FullName;
    }

    private static FileSystemInfo Info(string path) => Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);

    /// <summary>The entry itself, then its parents while they are strictly below the game directory.</summary>
    private static IEnumerable<FileSystemInfo> BelowGameDirectory(FileSystemInfo file, string gameDirectory)
    {
        yield return file;
        var game = gameDirectory.TrimEnd('/', '\\');
        for (var dir = ParentOf(file); dir is not null && dir.FullName.TrimEnd('/', '\\').Length > game.Length; dir = dir.Parent)
            yield return dir;
    }

    private static DirectoryInfo? ParentOf(FileSystemInfo item) =>
        item is DirectoryInfo dir ? dir.Parent : ((FileInfo)item).Directory;

    public static string Read(string gameDirectory, string relative)
    {
        var path = Resolve(gameDirectory, relative);
        var info = new FileInfo(path);
        if (!info.Exists) throw new ModuleException($"There's no {Short(relative)} in that instance.");
        if (info.Length > MaxBytes) throw new ModuleException($"{Short(relative)} is bigger than modules can read (1 MB).");
        return File.ReadAllText(path);
    }

    public static void Write(string gameDirectory, string relative, string text)
    {
        var path = Resolve(gameDirectory, relative);
        if (System.Text.Encoding.UTF8.GetByteCount(text) > MaxBytes) throw new ModuleException("That's more than modules can write at once (1 MB).");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".modal-tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite: true);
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
            var dir = new DirectoryInfo(CheckLinks(Path.Combine(gameDirectory, folder), gameDirectory, folder));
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
        path = CheckLinks(path, gameDirectory, parts[1]);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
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
