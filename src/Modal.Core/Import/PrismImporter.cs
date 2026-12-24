using System.Diagnostics;
using Modal.Core.Instances;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Core.Security;
using Modal.Core.Util;

namespace Modal.Core.Import;

/// <summary>
/// Makes Modal instances of Prism Launcher's. Each is a copy with nothing shared, so Prism Launcher goes on with its own as
/// before. One that's cancelled or fails goes away whole (see <see cref="InstanceDraft"/>).
/// </summary>
public sealed class PrismImporter
{
    /// <summary>Left free on the disk, so there's room for the game itself.</summary>
    public const long Spare = 512L * 1024 * 1024;

    private readonly ModalPaths _paths;
    private readonly InstanceManager _instances;

    public PrismImporter(ModalPaths paths, InstanceManager instances)
    {
        _paths = paths;
        _instances = instances;
    }

    /// <summary>Asks how much room there is, and makes a file of the copy (a test says the disk is full).</summary>
    internal Func<string, long?> FreeSpace { get; init; } = DiskSpace.FreeFor;
    internal Func<string, long, Stream>? Create { get; init; }

    /// <summary>What can be put on the disk Modal's instances are on, or null when that isn't known.</summary>
    public long? Room() => FreeSpace(_paths.Instances) is { } free ? Math.Max(0, free - Spare) : null;

    /// <summary>Whether an instance is a copy of this one of Prism Launcher's.</summary>
    public static bool IsCopyOf(Instance instance, PrismInstance original)
    {
        try
        {
            return instance.Config.ImportedFrom is { Length: > 0 } from && SafePaths.SameFile(from, original.Directory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return false; // a path written by hand that isn't one
        }
    }

    /// <summary>A new instance with everything but its files, under a name nothing else has.</summary>
    public InstanceDraft Begin(PrismInstance from, string name)
    {
        if (from.Problem is { } problem) throw new InvalidOperationException(problem);
        var draft = _instances.Draft(new InstanceConfig
        {
            Name = name,
            GameVersion = from.GameVersion,
            Loader = from.Loader,
            LoaderVersion = from.LoaderVersion,
            LastPlayed = from.LastPlayed,
            PlaytimeSeconds = from.PlaytimeSeconds,
            MemoryMb = from.MemoryMb,
            JvmArguments = from.JvmArguments,
            WindowWidth = from.WindowWidth,
            WindowHeight = from.WindowHeight,
            ModpackProjectId = from.PackProjectId,
            ModpackVersionId = from.PackVersionId,
            ModpackSource = from.PackProjectId is null || from.PackSource == ModSource.Modrinth ? null : from.PackSource,
            VersionLabel = from.PackVersionName is { Length: > 0 } version ? version : null,
            ImportedFrom = from.Directory,
        });
        try
        {
            if (from.ReadIcon() is { } icon) draft.Instance.SetIconImage(icon.Bytes, icon.Extension);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It has a letter instead; a disk that's full says so with the first file
        }
        return draft;
    }

    /// <summary>
    /// Copies the instance's files into the draft, and makes it an instance. Takes as long as the files are big: not on
    /// the UI thread. If it doesn't get to the end, letting go of the draft takes away what was copied.
    /// </summary>
    /// <param name="progress">How much of it is there, from 0 to 1, a few times a second.</param>
    public void Fill(InstanceDraft draft, PrismInstance from, IProgress<double>? progress, CancellationToken ct)
    {
        var target = draft.Instance.GameDirectory;
        try
        {
            if (from.GameFolder is { } source)
            {
                if (GameFolderCopy.OpenWorld(source) is { } world) throw new IOException($"The world {world} is open in the game. Close the game, then try again.");
                var size = GameFolderCopy.Measure(source, ct);
                if (Room() is { } room && size.OnDisk > room) throw new IOException(Full);
                var copy = Create is null ? new GameFolderCopy(source, target) : new GameFolderCopy(source, target) { Create = Create };
                long done = 0;
                var since = Stopwatch.StartNew();
                long told = 0;
                copy.Run(count =>
                {
                    var now = Interlocked.Add(ref done, count);
                    // Each file would be thousands of times a second
                    var at = since.ElapsedMilliseconds;
                    var last = Interlocked.Read(ref told);
                    if (at - last < 100 || Interlocked.CompareExchange(ref told, at, last) != last) return;
                    progress?.Report(size.Bytes == 0 ? 1 : Math.Min(1, (double)now / size.Bytes));
                }, ct);
            }
            // As with any new instance
            Directory.CreateDirectory(target);
            if (draft.Instance.SupportsMods) Directory.CreateDirectory(draft.Instance.ModsDirectory);
            draft.Keep();
        }
        catch (IOException ex) when (DiskSpace.IsFull(ex))
        {
            throw new IOException(Full, ex);
        }
        progress?.Report(1);
    }

    private const string Full = "There isn't enough free space on the disk.";
}
