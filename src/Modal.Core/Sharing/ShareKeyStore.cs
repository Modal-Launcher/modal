using Modal.Core.Security;
using Modal.Core.Util;

namespace Modal.Core.Sharing;

/// <summary>
/// The keys of what this PC shares, by name (an instance's id), encrypted before they reach the disk the way Modal's own
/// sign-ins are. The file is read anew each time, so two Modals don't undo each other's changes.
/// </summary>
public sealed class ShareKeyStore
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(3);

    private readonly string _file;
    private readonly object _lock = new();

    public ShareKeyStore(string file) => _file = Path.GetFullPath(file);

    /// <summary>The names keys are kept under.</summary>
    public IReadOnlyList<string> Names
    {
        get { lock (_lock) return Read()?.Keys.ToList() ?? []; }
    }

    /// <summary>Null when there are none, and when they're damaged or another PC's (the file is copied aside then).</summary>
    public ShareKeys? Get(string name)
    {
        lock (_lock)
        {
            if (Read() is not { } kept || !kept.TryGetValue(name, out var hidden)) return null;
            if (SecretProtector.Unprotect(hidden) is { } json && ShareKeys.ReadKept(name, json) is { } keys) return keys;
            ModalJson.KeepDamaged(_file);
            return null;
        }
    }

    /// <summary>
    /// Keeps them, or forgets them (null). Throws <see cref="ShareException"/> when they can't be saved: don't share
    /// anything then, as it couldn't be changed or taken back later.
    /// </summary>
    public void Set(string name, ShareKeys? keys)
    {
        lock (_lock)
        {
            try
            {
                using var turn = TakeTurn();
                // (one that's there but can't be read just now isn't written over: other lists' keys are in it)
                var kept = Read() ?? throw new IOException();
                if (keys is not null) kept[name] = SecretProtector.Protect(keys.Keep(name));
                else if (!kept.Remove(name)) return;
                ModalJson.WritePrivateFile(_file, kept);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                throw new ShareException("Modal couldn't save the keys of what you share. Check that your disk isn't full, then try again.");
            }
        }
    }

    /// <summary>What's in the file; empty when there's none or it's damaged, null when it can't be read just now.</summary>
    private Dictionary<string, string>? Read()
    {
        try
        {
            return ModalJson.ReadKept<Dictionary<string, string>>(_file) ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Only one Modal changes the file at a time.</summary>
    private FileStream TakeTurn()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        for (var until = DateTime.UtcNow + Wait; ; Thread.Sleep(20))
        {
            try
            {
                return new FileStream(_file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < until)
            {
            }
        }
    }
}
