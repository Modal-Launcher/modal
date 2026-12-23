using System.Globalization;
using Modal.Core.Instances;

namespace Modal.Core.Worlds;

/// <summary>A screenshot taken in one of the instances (F2 in game).</summary>
public sealed record Screenshot(string Path, DateTime Taken, long Size, Instance Instance)
{
    public string FileName => System.IO.Path.GetFileName(Path);

    /// <summary>Its instance's folder and its own name: what it's known by, wherever Modal's own folder is.</summary>
    public string Key => Instance.Id + "/" + FileName;
}

/// <summary>Finds the screenshots in every instance's screenshots folder.</summary>
public static class ScreenshotLibrary
{
    private static readonly string[] Extensions = { ".png", ".jpg", ".jpeg" };

    public static string Folder(Instance instance) => Path.Combine(instance.GameDirectory, "screenshots");

    /// <summary>All screenshots, newest first.</summary>
    public static IReadOnlyList<Screenshot> List(IEnumerable<Instance> instances)
    {
        var list = new List<Screenshot>();
        foreach (var instance in instances)
        {
            var folder = Folder(instance);
            if (!Directory.Exists(folder)) continue;
            try
            {
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
                {
                    if (!Extensions.Contains(file.Extension.ToLowerInvariant())) continue;
                    list.Add(new Screenshot(file.FullName, TakenAt(file), file.Length, instance));
                }
            }
            catch (IOException)
            {
                // a folder that can't be read is skipped
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
        return list.OrderByDescending(s => s.Taken).ToList();
    }

    /// <summary>Removes a screenshot. On Windows it goes to the Recycle Bin and on a Mac to the Trash, so it can still be restored.</summary>
    public static void Delete(Screenshot screenshot)
    {
        if (OperatingSystem.IsWindows())
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(screenshot.Path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        else if (OperatingSystem.IsMacOS())
            Mac.MacTrash.Move(screenshot.Path);
        else
            File.Delete(screenshot.Path);
    }

    /// <summary>The game names screenshots after when they were taken ("2026-10-13_16.38.31.png", sometimes with "_2").</summary>
    private static DateTime TakenAt(FileInfo file)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(file.Name);
        if (name.Length >= 19 && DateTime.TryParseExact(name[..19], "yyyy-MM-dd_HH.mm.ss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal, out var taken))
            return taken;
        return file.LastWriteTime;
    }
}
