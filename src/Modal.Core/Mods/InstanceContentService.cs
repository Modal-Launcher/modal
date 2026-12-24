using Modal.Core.Instances;

namespace Modal.Core.Mods;

/// <summary>A resource pack, shader pack, data pack or world found in an instance's game folder.</summary>
public sealed class InstalledContent
{
    public required ContentType Type { get; init; }
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required bool IsFolder { get; init; }
    public long Size { get; init; }
    public DateTime Modified { get; init; }

    /// <summary>Data packs inside a world (worlds only).</summary>
    public int DataPackCount { get; init; }

    /// <summary>Set when Modal installed it from Modrinth or CurseForge.</summary>
    public ModRecord? Record { get; init; }

    /// <summary>Its own picture: a pack's pack.png, a world's icon.png.</summary>
    public byte[]? IconBytes { get; set; }
}

/// <summary>Lists and removes the non-mod content of an instance.</summary>
public static class InstanceContentService
{
    public static IReadOnlyList<InstalledContent> List(Instance instance, ContentType type)
    {
        if (type == ContentType.Mod) throw new ArgumentException("Use InstalledModsService for mods.", nameof(type));
        var index = ModInstaller.LoadContentIndex(instance);
        ModRecord? RecordFor(string path)
            => index.TryGetValue(System.IO.Path.GetRelativePath(instance.GameDirectory, path), out var r) ? r : null;

        var result = new List<InstalledContent>();
        if (type == ContentType.World)
        {
            if (!Directory.Exists(instance.SavesDirectory)) return result;
            foreach (var dir in Directory.EnumerateDirectories(instance.SavesDirectory))
            {
                if (!File.Exists(System.IO.Path.Combine(dir, "level.dat"))) continue;
                var datapacks = System.IO.Path.Combine(dir, "datapacks");
                var record = RecordFor(dir);
                result.Add(new InstalledContent
                {
                    Type = type,
                    Name = System.IO.Path.GetFileName(dir),
                    Path = dir,
                    IsFolder = true,
                    Modified = Directory.GetLastWriteTime(dir),
                    DataPackCount = Directory.Exists(datapacks) ? Directory.EnumerateFileSystemEntries(datapacks).Count() : 0,
                    Record = record,
                    IconBytes = ReadIcon(dir, "icon.png"),
                });
            }
            return result.OrderByDescending(w => w.Modified).ToList();
        }

        IEnumerable<string> folders = type == ContentType.DataPack
            ? (Directory.Exists(instance.SavesDirectory)
                ? Directory.EnumerateDirectories(instance.SavesDirectory).Select(w => System.IO.Path.Combine(w, "datapacks"))
                : Enumerable.Empty<string>())
            : new[] { System.IO.Path.Combine(instance.GameDirectory, ContentTypes.Folder(type)) };

        foreach (var folder in folders.Where(Directory.Exists))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                var isFolder = Directory.Exists(entry);
                if (!isFolder && !entry.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                var record = RecordFor(entry);
                var name = record?.Title ?? System.IO.Path.GetFileNameWithoutExtension(entry);
                if (type == ContentType.DataPack)
                    name += " · " + System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(folder));
                result.Add(new InstalledContent
                {
                    Type = type,
                    Name = name,
                    Path = entry,
                    IsFolder = isFolder,
                    Size = isFolder ? 0 : new FileInfo(entry).Length,
                    Modified = isFolder ? Directory.GetLastWriteTime(entry) : File.GetLastWriteTime(entry),
                    Record = record,
                    // Resource and data packs carry the picture the game shows for them; shader packs have none.
                    IconBytes = type is ContentType.ResourcePack or ContentType.DataPack ? ReadIcon(entry, "pack.png") : null,
                });
            }
        }
        return result.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

/// <summary>A picture inside a folder or a .zip (at its top level), or null. Large pictures are skipped.</summary>
    private static byte[]? ReadIcon(string folderOrZip, string name)
    {
        const long max = 1_000_000;
        try
        {
            if (Directory.Exists(folderOrZip))
            {
                var file = System.IO.Path.Combine(folderOrZip, name);
                // Counted as read (a link to /dev/zero claims to be empty), and never through a link or from a pipe.
                return File.Exists(file) ? Util.SafeFiles.ReadAllBytes(folderOrZip, file, max) : null;
            }
            using var zip = new System.IO.Compression.ZipArchive(
                Util.SafeFiles.OpenRead(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(folderOrZip))!, folderOrZip)
                ?? throw new IOException("Not a plain file."), System.IO.Compression.ZipArchiveMode.Read);
            var entry = zip.GetEntry(name)
                        ?? zip.Entries.FirstOrDefault(e => e.FullName.Count(c => c == '/') == 1 && e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (entry is null || entry.Length > max) return null;
            using var stream = entry.Open();
            return Util.SafeFiles.ReadCapped(stream, max);
        }
        catch
        {
            return null; // a damaged pack just has no picture
        }
    }

    /// <summary>
    /// Removes the content. On Windows it goes to the Recycle Bin and on a Mac to the Trash, so a world deleted by mistake can be restored.
    /// </summary>
    public static void Delete(Instance instance, InstalledContent content)
    {
        if (OperatingSystem.IsWindows())
        {
            if (content.IsFolder)
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(content.Path,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            else
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(content.Path,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        else if (OperatingSystem.IsMacOS())
        {
            Mac.MacTrash.Move(content.Path);
        }
        else if (content.IsFolder)
        {
            Directory.Delete(content.Path, recursive: true);
        }
        else
        {
            File.Delete(content.Path);
        }

        var relative = System.IO.Path.GetRelativePath(instance.GameDirectory, content.Path);
        // Deleting a world also forgets the data packs Modal put into it.
        bool Gone(string key) => key.Equals(relative, StringComparison.OrdinalIgnoreCase)
                                 || key.StartsWith(relative + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        if (!ModInstaller.LoadContentIndex(instance).Keys.Any(Gone)) return;
        // Through the index's lock and off the calling thread, as in InstalledModsService.Delete.
        Task.Run(() => ModInstaller.UpdateContentIndexAsync(instance, index =>
        {
            foreach (var key in index.Keys.Where(Gone).ToList()) index.Remove(key);
        })).GetAwaiter().GetResult();
    }

    /// <summary>World folder names, newest first (for picking where a data pack goes).</summary>
    public static IReadOnlyList<string> WorldNames(Instance instance)
        => List(instance, ContentType.World).Select(w => w.Name).ToList();
}
