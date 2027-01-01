using System.Text.RegularExpressions;
using Modal.Core.Legal;
using Modal.Core.Net;
using Modal.Core.Settings;

namespace Modal.Smoke;

/// <summary>The copy of the Terms of Use inside Modal, and when it has to be agreed to.</summary>
internal static class TermsSmoke
{
    private static int _failures;

    private static void Check(string what, bool ok)
    {
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
        if (!ok) _failures++;
    }

    public static int Run()
    {
        _failures = 0;
        var terms = Terms.Current;

        Console.WriteLine("The text");
        Check($"version {terms.Version}, in effect since {terms.Effective:yyyy-MM-dd}", terms.Changes[0].Version == terms.Version && terms.Changes[0].Effective == terms.Effective);
        var sections = Regex.Matches(terms.Text, @"^## (\d+)\. ", RegexOptions.Multiline).Select(m => int.Parse(m.Groups[1].Value)).ToList();
        Check($"{sections.Count} sections, numbered in order", sections.Count > 0 && sections.SequenceEqual(Enumerable.Range(1, sections.Count)));
        Check("it's the whole text", terms.Text.Length > 10_000);
        Check("no HTML left from the website", !Regex.IsMatch(terms.Text, @"</?[a-z]+[ >]|&[a-z]+;"));
        Check("links go to whole addresses", Regex.Matches(terms.Text, @"\]\(([^)]*)\)").All(m => m.Groups[1].Value.StartsWith("https://") || m.Groups[1].Value.StartsWith("mailto:")));
        Check("the changes are newest first", terms.Changes.Zip(terms.Changes.Skip(1)).All(p => p.First.Effective >= p.Second.Effective && p.First.Version != p.Second.Version));

        Console.WriteLine("When it asks");
        var now = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
        var settings = new LauncherSettings();
        Check("on the first start", Terms.IsNeeded(settings, "2.1.1"));
        Check("after an update from a version that never asked", Terms.IsNeeded(new LauncherSettings { OnboardingDone = true }, "2.1.1"));
        terms.Agree(settings, "2.1.1", now);
        Check("not again once agreed", !Terms.IsNeeded(settings, "2.1.1"));
        Check("after the next update", Terms.IsNeeded(settings, "2.1.2"));
        Check("after going back a version", Terms.IsNeeded(settings, "2.1.0"));
        Check("it keeps which Terms, and when", settings.TermsVersion == terms.Version && settings.TermsAgreedAt == now);
        var folder = Path.Combine(Path.GetTempPath(), "modal-terms-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, "settings.json");
            File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(settings));
            var again = System.Text.Json.JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(file))!;
            Check("still agreed after a restart", !Terms.IsNeeded(again, "2.1.1") && again.TermsAgreedAt == now);
        }
        finally
        {
            Directory.Delete(folder, true);
        }

        Console.WriteLine("What changed");
        Check("nothing since these", terms.ChangesSince(terms.Version) is { Count: 0 });
        Check("one since the version before", terms.ChangesSince(terms.Changes[1].Version) is { Count: 1 } one && one[0].Version == terms.Version);
        Check("all but the first since the first", terms.ChangesSince(terms.Changes[^1].Version)?.Count == terms.Changes.Count - 1);
        Check("unknown when they never agreed", terms.ChangesSince(null) is null);
        Check("unknown for a version there never was", terms.ChangesSince("0.1") is null);

        Console.WriteLine("This version of Modal");
        Check($"{ModalHttp.LauncherVersion} is a version to agree in", !string.IsNullOrWhiteSpace(ModalHttp.LauncherVersion));
        return _failures;
    }
}
