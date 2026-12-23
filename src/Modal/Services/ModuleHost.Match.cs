using System.Text.Json;
using Modal.Controls.Scenes;
using Modal.Core.Instances;
using Modal.Core.Modules;
using Modal.Core.Mods;
using Modal.UI.Icons;
using Modal.ViewModels;
using Modal.ViewModels.Dialogs;

namespace Modal.Services;

/// <summary>
/// Module API 4: a whole list of mods at once. What an instance's mods really are (by their files), what a list of
/// versions is called, and changing many mods with one question that names every one of them.
/// </summary>
public sealed partial class ModuleHost
{
    private IModLookup Lookup => _services.ModChanges.Lookup;
    private ModMatch Match => _services.ModChanges.Match;

    private static string NameOf(ModSource source) => source.ToString().ToLowerInvariant();

    /// <summary>"instances.identify": every mod in an instance, with what it is on the platforms and what its file says.</summary>
    private async Task<object?> IdentifyModsAsync(ModuleViewModel vm, InstanceViewModel instance)
    {
        Limit($"identify:{vm.Id}", 60, TimeSpan.FromMinutes(1), "That's more than 60 instances looked through in a minute.");
        var (mods, complete) = await Match.IdentifyAsync(instance.Model);
        return new
        {
            complete,
            mods = mods.Take(2000).Select(m => new
            {
                file = m.Mod.FileName,
                title = m.Mod.DisplayName,
                version = m.Mod.Version,
                enabled = m.Mod.Enabled,
                size = m.Mod.Size,
                icon = m.Mod.IconUrl,
                ids = m.Traits.Ids,
                needs = m.Traits.Needs,
                clientOnly = m.Traits.ClientOnly,
                // (Under both platforms when Modal installed it from CurseForge and Modrinth has the same file)
                projects = m.Keys.Select(k => new { source = NameOf(k.Source), project = k.ProjectId, version = k.VersionId }).ToList(),
            }).ToList(),
        };
    }

    private static List<JsonElement> Objects(JsonElement list) => list.ValueKind == JsonValueKind.Array
        ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).ToList() : new List<JsonElement>();

    private static List<string> Files(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).Where(f => f.Length is > 0 and <= 300).ToList() : new List<string>();

    private static ModKey KeyOf(JsonElement e)
    {
        var (project, version) = (Prop(e, "project") ?? "", Prop(e, "version") ?? "");
        // (An id as the platforms write them: it becomes part of an address)
        static bool IsId(string id) => id.Length is > 0 and <= 40 && id.All(char.IsAsciiLetterOrDigit);
        return IsId(project) && IsId(version) ? new ModKey(SourceFrom(Prop(e, "source")), project, version)
            : throw new ModuleException("Each needs a project's id and a version's id: { source: \"modrinth\", project: \"AANobbMI\", version: \"...\" }.");
    }

    /// <summary>"platforms.versions": what these exact versions are called, a whole list in one lookup.</summary>
    private async Task<object?> PlatformVersionsAsync(ModuleViewModel vm, JsonElement list)
    {
        var keys = Objects(list).Select(KeyOf).Distinct().ToList();
        if (keys.Count > ModMatch.MaxChanges) throw new ModuleException($"That's more than {ModMatch.MaxChanges} versions at once.");
        if (keys.Count == 0) return new List<object>();
        LimitLookups(vm);
        var filesTask = Lookup.FilesAsync(keys, CancellationToken.None);
        var projects = await Lookup.ProjectsAsync(keys.Select(k => (k.Source, k.ProjectId)).ToList(), CancellationToken.None);
        var files = await filesTask;
        return keys.Select(k =>
        {
            var project = projects.GetValueOrDefault((k.Source, k.ProjectId));
            var file = files.GetValueOrDefault(k);
            return new
            {
                source = NameOf(k.Source),
                project = k.ProjectId,
                version = k.VersionId,
                title = project?.Title,
                icon = project?.IconUrl,
                url = project?.WebUrl,
                name = file?.VersionName,
                size = file?.Size,
                found = project is { Type: ContentType.Mod } && file is not null,
                // Its author only lets CurseForge's own site serve it
                byHand = file is { DownloadUrl: null },
                available = Lookup.IsAvailable(k.Source),
            };
        }).ToList();
    }

    /// <summary>
    /// "instances.changeMods": puts in exact versions, and turns others off or on, after one question that names every
    /// one. Everything downloads first; the mods as they were are kept as a snapshot; then all of it happens, or none.
    /// </summary>
    private async Task<object?> ChangeModsAsync(ModuleViewModel vm, InstanceViewModel instance, JsonElement o)
    {
        var (off, on) = (Files(o, "off"), Files(o, "on"));
        if ((off.Count > 0 || on.Count > 0) && !vm.Has("instances.mods")) throw new ModuleException("It wasn't allowed \"instances.mods\".");
        var add = (o.ValueKind == JsonValueKind.Object && o.TryGetProperty("add", out var list) ? Objects(list) : new()).Select(e => (KeyOf(e), Prop(e, "replaces"))).ToList();
        if (add.Count + off.Count + on.Count == 0) throw new ModuleException("Change what? { add: [{ project, version }], off: [file], on: [file] }");
        RequireIdle(instance);
        Limit($"matching:{vm.Id}", 10, TimeSpan.FromMinutes(1), "That's more than 10 lists of mods in a minute.");

        var plan = await Match.PlanAsync(instance.Model, add, off, on);
        var byHand = plan.ByHand.Select(m => new { title = m.Title, url = m.WebUrl }).ToList();
        if (plan.Count == 0) return new { changed = false, byHand, unavailable = plan.Unavailable };

        var from = ModuleViewModel.Clip(Prop(o, "from") ?? "", 60);
        RequireIdle(instance);
        // (A game that's being got ready waits for the answer, and for the change itself)
        using var going = _services.ModChanges.Begin(instance);
        if (!await ConsentAsync(vm, ConsentFor(vm, instance, plan, from), overIts: true))
        {
            vm.AddLog($"You said no to {Counted(plan.Count, "change")} in {instance.Name}");
            return new { changed = false, refused = true, byHand, unavailable = plan.Unavailable };
        }
        var made = await _services.ModChanges.ApplyAsync(instance, plan, from.Length > 0 ? $"Before matching {from}" : $"Before {vm.Name} changed the mods");
        if (made.Stopped)
        {
            vm.AddLog($"You stopped the changes to {instance.Name}'s mods: nothing changed");
            return new { changed = false, stopped = true, byHand, unavailable = plan.Unavailable };
        }
        vm.AddLog($"Changed {Counted(plan.Count, "mod")} in {instance.Name}");
        return new
        {
            changed = true,
            added = plan.Add.Count(a => a.Replaces.Count == 0),
            replaced = plan.Add.Count(a => a.Replaces.Count > 0),
            off = plan.TurnOff.Count,
            on = plan.TurnOn.Count,
            alsoOff = made.AlsoOff,
            byHand,
            unavailable = plan.Unavailable,
            snapshot = made.Snapshot,
        };
    }

    private static string Counted(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    /// <summary>Every change by name, from the platforms and the instance's own files: the module has no say in these words.</summary>
    private static ModuleConsentViewModel ConsentFor(ModuleViewModel vm, InstanceViewModel instance, MatchPlan plan, string from)
    {
        var game = instance.Model.Config.GameVersion;
        ModuleConsentLine Of(MatchAdd a)
        {
            var (was, now) = ModVersionText.Pair(a.Replaces.FirstOrDefault()?.Version, a.File.VersionName, game);
            return new(a.Project.Title, was.Length > 0 && was != now ? $"{was} → {now}" : now);
        }
        ModuleConsentLine Is(InstalledMod m) => new(m.DisplayName, ModVersionText.Short(m.Version, game));
        ModuleConsentGroup Group(string title, IEnumerable<ModuleConsentLine> lines) =>
            new(title, lines.OrderBy(l => l.Title, StringComparer.CurrentCultureIgnoreCase).ToList());
        var fresh = plan.Add.Where(a => a.Replaces.Count == 0).ToList();
        var other = plan.Add.Where(a => a.Replaces.Count > 0).ToList();
        var details = new List<ModuleConsentDetail> { new("Instance", $"{instance.Name} · {instance.Subtitle}") };
        if (from.Length > 0) details.Add(new("List from", $"“{from}”"));
        if (plan.Add.Count > 0)
        {
            var places = plan.Add.Select(a => a.File.Source).Distinct().Order().Select(s => s == ModSource.CurseForge ? "CurseForge" : "Modrinth");
            details.Add(new("Download", $"{Size(plan.DownloadSize)} from {string.Join(" and ", places)}"));
        }
        return new ModuleConsentViewModel(vm, new(LucideIconKind.Puzzle, BlockArt.For(instance)), $"Change {Counted(plan.Count, "mod")} in {instance.Name}?",
            "The mods as they are now are kept, so you can put them back.", details, plan.Count == 1 ? "Change it" : $"Change all {plan.Count}",
            warning: plan.Add.Count > 0 ? "Mods run as programs on your PC whenever the game starts. Only go on if you trust whoever made this list." : null)
        {
            DenyText = "Not now",
            Groups = new[]
            {
                Group($"Add {Counted(fresh.Count, "mod")}", fresh.Select(Of)),
                Group($"Change the version of {Counted(other.Count, "mod")}", other.Select(Of)),
                Group($"Turn on {Counted(plan.TurnOn.Count, "mod")}", plan.TurnOn.Select(Is)),
                Group($"Turn off {Counted(plan.TurnOff.Count, "mod")}", plan.TurnOff.Select(Is)),
            }.Where(g => g.Lines.Count > 0).ToList(),
        };
    }
}
