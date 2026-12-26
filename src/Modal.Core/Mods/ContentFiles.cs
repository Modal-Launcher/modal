using System.IO.Compression;
using Modal.Core.Instances;

namespace Modal.Core.Mods;

/// <summary>What became of one file added to an instance's content (dropped on its Content tab).</summary>
/// <param name="Type">What it was added as; null when it wasn't added.</param>
/// <param name="Target">Where it is now (the file, or the world's folder).</param>
/// <param name="Problem">Why it wasn't added.</param>
public sealed record AddedContent(string Path, ContentType? Type, string? Problem, string? Target = null);

/// <summary>
/// Files added to an instance's content by hand: each is looked at to see what it is and copied where Minecraft looks
/// for that kind (a mod's .jar into mods, a pack's zip into resourcepacks or shaderpacks, a world's zip unpacked into
/// saves).
/// </summary>
public static class ContentFiles
{
    /// <summary>What a file is, from its name and, for a zip, what's inside; null when it's none of the kinds.</summary>
    public static ContentType? Classify(string path)
    {
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".jar") return ContentType.Mod;
        if (ext == ".mrpack") return ContentType.Modpack;
        if (ext != ".zip") return null;
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var names = zip.Entries.Select(e => e.FullName.Replace('\\', '/')).ToList();
            if (WorldRoot(names) is not null) return ContentType.World;
            if (names.Any(n => n.StartsWith("shaders/", StringComparison.OrdinalIgnoreCase))) return ContentType.Shader;
            if (names.Contains("manifest.json") && names.Any(n => n.StartsWith("overrides/", StringComparison.OrdinalIgnoreCase)))
                return ContentType.Modpack; // a CurseForge modpack
            if (names.Contains("pack.mcmeta"))
                return names.Any(n => n.StartsWith("data/", StringComparison.OrdinalIgnoreCase)) && !names.Any(n => n.StartsWith("assets/", StringComparison.OrdinalIgnoreCase))
                    ? ContentType.DataPack
                    : ContentType.ResourcePack;
        }
        catch (InvalidDataException)
        {
        }
        return null;
    }

    /// <summary>The folder in a zip holding a world (its level.dat): "" at the top, "My World/" inside one; null if none.</summary>
    private static string? WorldRoot(IEnumerable<string> names) =>
        names.Where(n => n.Equals("level.dat", StringComparison.OrdinalIgnoreCase) || n.EndsWith("/level.dat", StringComparison.OrdinalIgnoreCase))
            .Select(n => n[..^"level.dat".Length])
            .Where(root => root.Count(c => c == '/') <= 1)
            .OrderBy(root => root.Length)
            .FirstOrDefault();

    /// <summary>Adds each file where it belongs. Files already there are replaced; a world gets a name of its own.</summary>
    public static IReadOnlyList<AddedContent> Add(Instance instance, IEnumerable<string> paths)
    {
        var results = new List<AddedContent>();
        foreach (var path in paths)
        {
            var type = Classify(path);
            try
            {
                results.Add(type switch
                {
                    ContentType.Mod when !instance.SupportsMods => new AddedContent(path, null, "this instance has no mod loader"),
                    ContentType.Shader when !instance.SupportsMods => new AddedContent(path, null, "shaders need a mod loader, and this instance has none"),
                    ContentType.Mod or ContentType.ResourcePack or ContentType.Shader => CopyInto(instance, path, type.Value),
                    ContentType.World => UnpackWorld(instance, path),
                    ContentType.DataPack => new AddedContent(path, null, "data packs go into a world: add it from the world's folder in Files"),
                    ContentType.Modpack => new AddedContent(path, null, "modpacks become their own instance: drop it on the Instances page"),
                    _ => new AddedContent(path, null, "it isn't a mod, resource pack, shader pack or world"),
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                results.Add(new AddedContent(path, null, ex.Message));
            }
        }
        return results;
    }

    private static AddedContent CopyInto(Instance instance, string path, ContentType type)
    {
        var dir = System.IO.Path.Combine(instance.GameDirectory, ContentTypes.Folder(type));
        // Not into a folder the game turned into a link (it could lead anywhere). Sync's own links, to the resource or
        // shader packs instances share, are fine.
        var modalRoot = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(instance.Directory));
        Util.SafeFiles.EnsureNoLink(instance.GameDirectory, dir, modalRoot);
        Directory.CreateDirectory(dir);
        var target = System.IO.Path.Combine(dir, System.IO.Path.GetFileName(path));
        // Already where it belongs (dropped from its own folder): copying it onto itself could only empty it.
        if (Security.SafePaths.SameFile(path, target)) return new AddedContent(path, type, null, target);
        // Copied whole beside it first, then put in place (Util.SafeFiles): a copy that fails half way leaves the file
        // that was there as it was, and a link there (the game's) is replaced, never written through.
        Util.SafeFiles.CopyInto(instance.GameDirectory, path, target, modalRoot);
        // A file turned off in Modal has ".disabled" on the end: the new copy replaces it, turned on (once the copy is in)
        var disabled = target + InstalledModsService.DisabledSuffix;
        if (File.Exists(disabled) && !Security.SafePaths.SameFile(path, disabled)) File.Delete(disabled);
        return new AddedContent(path, type, null, target);
    }

    private static AddedContent UnpackWorld(Instance instance, string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var root = WorldRoot(zip.Entries.Select(e => e.FullName.Replace('\\', '/')))!;
        var fileName = System.IO.Path.GetFileNameWithoutExtension(path);
        var name = root.Length > 0 ? root.TrimEnd('/') : fileName;
        // The folder's name comes from the zip: "C:" or ".." would put the world somewhere else entirely.
        if (!Security.SafePaths.IsSafeName(name)) name = Security.SafePaths.IsSafeName(fileName) ? fileName : "World";
        var target = FreeName(instance.SavesDirectory, name);
        try
        {
            Unpack(zip, root, target);
        }
        catch
        {
            DiscardHalf(target);
            throw;
        }
        return new AddedContent(path, ContentType.World, null, target);
    }

    /// <summary>
    /// A new world's folder that couldn't be unpacked whole (a full disk, a damaged zip): the game would list half a world
    /// as a real one.
    /// </summary>
    internal static void DiscardHalf(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* in use: it stays */ }
    }

    private static void Unpack(ZipArchive zip, string root, string target)
    {
        var full = System.IO.Path.GetFullPath(target) + System.IO.Path.DirectorySeparatorChar;
        foreach (var entry in zip.Entries)
        {
            var entryName = entry.FullName.Replace('\\', '/');
            if (!entryName.StartsWith(root, StringComparison.Ordinal) || entryName.Length == root.Length) continue;
            var dest = System.IO.Path.GetFullPath(System.IO.Path.Combine(target, entryName[root.Length..]));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!dest.StartsWith(full, comparison)) continue; // a "../" path: never outside the world
            if (entryName.EndsWith('/'))
            {
                Directory.CreateDirectory(dest);
                continue;
            }
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
        }
    }

    /// <summary>"name", or "name (2)" and so on when a world by that name is already there.</summary>
    private static string FreeName(string folder, string name)
    {
        var target = System.IO.Path.Combine(folder, name);
        if (!Security.SafePaths.IsInside(target, folder)) throw new InvalidDataException($"\"{name}\" isn't a usable world name.");
        for (var i = 2; Directory.Exists(target); i++) target = System.IO.Path.Combine(folder, $"{name} ({i})");
        return target;
    }
}
