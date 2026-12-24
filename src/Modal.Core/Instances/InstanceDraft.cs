namespace Modal.Core.Instances;

/// <summary>
/// A new instance that takes a while to fill (a copy from another launcher). Its folder has a mark in it until
/// <see cref="Keep"/>, and a folder with the mark isn't an instance: it's never listed, and one left by a Modal that was
/// closed half way is cleared away the next time (<see cref="InstanceManager.ClearUnfinished"/>). Let go of before
/// <see cref="Keep"/>, everything in it goes again.
/// </summary>
public sealed class InstanceDraft : IDisposable
{
    private const string MarkName = ".unfinished";
    private const byte Filling = (byte)'0', Finished = (byte)'1';

    private readonly InstanceManager _manager;
    private FileStream? _mark;

    internal InstanceDraft(InstanceManager manager, Instance instance)
    {
        _manager = manager;
        Instance = instance;
        // Held open all the while, so another Modal that starts meanwhile can tell it from one that was left behind
        _mark = new FileStream(MarkIn(instance.Directory), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            Write(Filling);
        }
        catch
        {
            Dispose(); // (a full disk)
            throw;
        }
    }

    public Instance Instance { get; }

    private static string MarkIn(string directory) => Path.Combine(directory, MarkName);

    private void Write(byte state)
    {
        _mark!.Position = 0;
        _mark.WriteByte(state);
        _mark.Flush(flushToDisk: true);
    }

    /// <summary>It's whole: from here on it's an instance like any other.</summary>
    public void Keep()
    {
        if (_mark is null) return;
        _manager.Save(Instance);
        // Said in the mark before the mark goes: if something keeps it from going, the instance isn't taken for half of one
        Write(Finished);
        _mark.Dispose();
        _mark = null;
        TakeAway(MarkIn(Instance.Directory));
    }

    public void Dispose()
    {
        if (_mark is null) return;
        _mark.Dispose();
        _mark = null;
        Clear(_manager, Instance);
    }

    /// <summary>
    /// Whether a folder is one that's still being filled, or was when Modal closed. One that can't be looked into counts
    /// as being filled.
    /// </summary>
    internal static bool IsUnfinished(string directory)
    {
        var mark = MarkIn(directory);
        if (!File.Exists(mark)) return false;
        try
        {
            using var stream = new FileStream(mark, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.ReadByte() != Finished) return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
        TakeAway(mark);
        return false;
    }

    /// <summary>Clears away an instance that was being filled by a Modal that's gone (one that's still at it is left alone).</summary>
    internal static void ClearAbandoned(InstanceManager manager, Instance instance)
    {
        try
        {
            using var stream = new FileStream(MarkIn(instance.Directory), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            if (stream.ReadByte() == Finished) return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        Clear(manager, instance);
    }

    private static void Clear(InstanceManager manager, Instance instance)
    {
        try
        {
            // The game's folder first: while any of it is left (a file in use), so is the mark, for the next try
            if (Directory.Exists(instance.GameDirectory) && !InstanceSync.IsLink(instance.GameDirectory))
            {
                InstanceSync.RemoveLinks(instance.Directory);
                Directory.Delete(instance.GameDirectory, recursive: true);
            }
            manager.Delete(instance);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not listed as long as the mark is there, and tried again when Modal next starts
        }
    }

    private static void TakeAway(string mark)
    {
        try
        {
            File.Delete(mark);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It says "finished", so it does no harm
        }
    }
}
