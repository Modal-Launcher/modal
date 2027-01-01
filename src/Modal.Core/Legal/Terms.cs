using System.Globalization;
using Modal.Core.Settings;

namespace Modal.Core.Legal;

/// <summary>What one version of the Terms changed, and when it took effect.</summary>
public sealed record TermsChange(string Version, DateTime Effective, string Text);

/// <summary>
/// Modal's Terms of Use, as they came with this copy: the text on modallauncher.com/terms, put in Terms.md by
/// tools/terms/update.py. Modal can show them without a connection, and what someone agreed to is what they were shown.
/// </summary>
public sealed class Terms
{
    public const string Url = "https://modallauncher.com/terms";

    private Terms(string version, DateTime effective, IReadOnlyList<TermsChange> changes, string text)
    {
        Version = version;
        Effective = effective;
        Changes = changes;
        Text = text;
    }

    private static readonly Lazy<Terms> Loaded = new(() =>
    {
        using var stream = typeof(Terms).Assembly.GetManifestResourceStream("Modal.Terms.md")
                           ?? throw new InvalidOperationException("The Terms of Use are missing from this copy of Modal.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    });

    public static Terms Current => Loaded.Value;

    public string Version { get; }

    public DateTime Effective { get; }

    /// <summary>Every version there has been, newest first.</summary>
    public IReadOnlyList<TermsChange> Changes { get; }

    /// <summary>The whole text, in Markdown.</summary>
    public string Text { get; }

    /// <summary>What's different since a version, newest first. Null when it isn't one of them, so nobody can say.</summary>
    public IReadOnlyList<TermsChange>? ChangesSince(string? version)
    {
        for (var i = 0; i < Changes.Count; i++)
            if (Changes[i].Version == version) return Changes.Take(i).ToList();
        return null;
    }

    public static Terms Parse(string file)
    {
        file = file.Replace("\r\n", "\n");
        var end = file.IndexOf("\n---\n", StringComparison.Ordinal);
        if (end < 0) throw new FormatException("The Terms have no text.");
        string? version = null;
        DateTime? effective = null;
        var changes = new List<TermsChange>();
        foreach (var line in file[..end].Split('\n'))
        {
            var at = line.IndexOf(": ", StringComparison.Ordinal);
            if (at < 0) throw new FormatException("Not a line of the Terms' heading: " + line);
            var value = line[(at + 2)..];
            switch (line[..at])
            {
                case "version": version = value; break;
                case "effective": effective = Day(value); break;
                case "change":
                    var parts = value.Split(" | ", 3);
                    if (parts.Length != 3) throw new FormatException("Not a change of the Terms: " + value);
                    changes.Add(new TermsChange(parts[0], Day(parts[1]), parts[2]));
                    break;
            }
        }
        if (version is null || effective is null || changes.Count == 0 || changes[0].Version != version)
            throw new FormatException("The Terms don't say which version they are.");
        return new Terms(version, effective.Value, changes, file[(end + 5)..].Trim());
    }

    private static DateTime Day(string text) => DateTime.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------ agreeing

    /// <summary>
    /// Whether Modal has to ask: nobody has agreed yet, or not in this version of Modal. Every update asks again, also
    /// one that leaves the Terms as they were.
    /// </summary>
    public static bool IsNeeded(LauncherSettings settings, string modal)
        => settings.TermsAgreedIn != modal || string.IsNullOrEmpty(settings.TermsVersion);

    /// <summary>They agreed to these Terms, in this version of Modal. Kept on this PC only.</summary>
    public void Agree(LauncherSettings settings, string modal, DateTimeOffset now)
    {
        settings.TermsAgreedIn = modal;
        settings.TermsVersion = Version;
        settings.TermsAgreedAt = now;
    }
}
