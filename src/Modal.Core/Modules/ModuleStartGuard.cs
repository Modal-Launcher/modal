namespace Modal.Core.Modules;

/// <summary>
/// Keeps a module from locking the player out of Modal: each start with modules is counted before they run, and the
/// count goes once Modal has been up for a while or closes by itself. When it was cut off twice in a row while starting
/// (it crashed, or froze and had to be ended), the next start leaves the modules off, so Settings can be reached.
/// </summary>
public sealed class ModuleStartGuard(string file)
{
    public const int MostFailed = 2;

    /// <summary>How long Modal has to run with its modules for a start to count as a good one.</summary>
    public static readonly TimeSpan SettlesAfter = TimeSpan.FromSeconds(30);

    /// <summary>How many starts in a row were cut off.</summary>
    public int Failed
    {
        get
        {
            try
            {
                return File.Exists(file) && int.TryParse(File.ReadAllText(file).Trim(), out var n) ? Math.Clamp(n, 0, 99) : 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return 0;
            }
        }
    }

    /// <summary>Whether modules may start this time.</summary>
    public bool MayStart => Failed < MostFailed;

    /// <summary>Modules are about to start: counted as cut off until <see cref="Settle"/> says otherwise.</summary>
    public void Begin()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, (Failed + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Can't be counted: Modal still opens, only without this
        }
    }

    /// <summary>This start went well (or the player turned the modules back on): counting starts over.</summary>
    public void Settle()
    {
        try
        {
            if (File.Exists(file)) File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Tried again at the next start
        }
    }
}
