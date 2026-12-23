using System.Text.Json;
using Modal.Core.Modules;
using Modal.UI.Icons;
using Modal.ViewModels;

namespace Modal.Services;

/// <summary>How one of Modal's parts is to look now, with everything running modules say about it (never null: nothing is null inside).</summary>
/// <param name="By">The modules it comes from, for its tip.</param>
public sealed record PartLook(bool Hidden, string? Text, LucideIconKind? Icon, string? Color, string? Background, string? Tip, string By);

/// <summary>
/// "components": what modules change and remove of Modal's own pages. Only the parts in <see cref="ModuleParts"/>, only
/// the ones a module named before it was added, and only while it runs: nothing of Modal's is ever taken apart, so
/// stopping the module (or putting Modal's back, in Settings › Modules) shows it as it was at once.
/// </summary>
public sealed partial class ModuleHost
{
    private sealed record Worn(ModuleViewModel Module, string Part, ModulePartChange Change);

    private readonly List<Worn> _worn = new(); // in the order they were asked for

    private void ChangePart(ModuleViewModel vm, string id, JsonElement o)
    {
        var part = NamedPart(vm, id);
        Limit($"components:{vm.Id}", 60, TimeSpan.FromMinutes(1), "That's more than 60 changes to Modal's parts in a minute.");
        var change = ModulePartChange.Parse(part, o);
        if (change.Icon is { } icon && ModuleViewModel.IconFor(icon) == LucideIconKind.Package && !icon.Equals("package", StringComparison.OrdinalIgnoreCase))
            throw new ModuleException($"Modal has no icon called \"{ModuleViewModel.Clip(icon, 30)}\".");
        var worn = new Worn(vm, id, change);
        var at = _worn.FindIndex(w => ReferenceEquals(w.Module, vm) && w.Part == id);
        if (at >= 0 && _worn[at].Change == change) return;
        if (at < 0) vm.AddLog($"{(change.Hidden ? "Removed" : "Changed")} {part.Name} ({part.Page})");
        else _worn.RemoveAt(at);
        _worn.Add(worn);
        PartsChanged(vm, id);
    }

    private void RestoreParts(ModuleViewModel vm, string id)
    {
        if (id.Length > 0) NamedPart(vm, id);
        var back = _worn.Where(w => ReferenceEquals(w.Module, vm) && (id.Length == 0 || w.Part == id)).ToList();
        foreach (var worn in back) _worn.Remove(worn);
        PartsChanged(vm, back.Select(w => w.Part).ToArray());
    }

    private static ModulePart NamedPart(ModuleViewModel vm, string id) =>
        ModuleParts.Find(id) is not { } part ? throw new ModuleException($"\"{ModuleViewModel.Clip(id, 40)}\" isn't a part of Modal a module can change.")
        : vm.Manifest.Components.Contains(id) ? part
        : throw new ModuleException($"\"{id}\" isn't one of the \"components\" in its module.json.");

    /// <summary>A module stopped: everything it changed is Modal's again.</summary>
    private void ClearParts(ModuleViewModel vm)
    {
        var mine = _worn.Where(w => ReferenceEquals(w.Module, vm)).Select(w => w.Part).ToArray();
        if (mine.Length == 0) return;
        _worn.RemoveAll(w => ReferenceEquals(w.Module, vm));
        PartsChanged(vm, mine);
    }

    private static void PartsChanged(ModuleViewModel vm, params string[] parts)
    {
        foreach (var part in parts) Controls.Part.Refresh(part);
        vm.PartsChanged();
    }

    /// <summary>What modules make of a part (null: nothing). Gone, if one of them removed it; otherwise the last one to say each thing.</summary>
    public PartLook? LookOf(string part)
    {
        if (_worn.Count == 0) return null;
        PartLook? look = null;
        foreach (var worn in _worn)
        {
            if (worn.Part != part || ArePartsKept(worn.Module)) continue;
            var c = worn.Change;
            LucideIconKind? icon = c.Icon is null ? null : ModuleViewModel.IconFor(c.Icon);
            look = look is null
                ? new PartLook(c.Hidden, c.Text, icon, c.Color, c.Background, c.Tip, worn.Module.Name)
                : new PartLook(look.Hidden || c.Hidden, c.Text ?? look.Text, icon ?? look.Icon, c.Color ?? look.Color, c.Background ?? look.Background, c.Tip ?? look.Tip, $"{look.By}, {worn.Module.Name}");
        }
        return look;
    }

    /// <summary>The parts it changes (or removes) now.</summary>
    internal IEnumerable<string> PartsOf(ModuleViewModel vm, bool removed) => _worn.Where(w => ReferenceEquals(w.Module, vm) && w.Change.Hidden == removed).Select(w => w.Part);

    /// <summary>The player had Modal's own parts put back: what this module says about them doesn't count.</summary>
    internal bool ArePartsKept(ModuleViewModel vm) => Settings.ModuleComponentsOff.Contains(vm.Id);

    internal void KeepParts(ModuleViewModel vm, bool keep)
    {
        if (ArePartsKept(vm) == keep) return;
        if (keep) Settings.ModuleComponentsOff.Add(vm.Id);
        else Settings.ModuleComponentsOff.Remove(vm.Id);
        _services.Settings.Save();
        vm.AddLog(keep ? "You put Modal's own parts back" : "You let it change Modal's parts again");
        PartsChanged(vm, _worn.Where(w => ReferenceEquals(w.Module, vm)).Select(w => w.Part).ToArray());
    }
}
