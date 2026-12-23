using Modal.Controls.Scenes;
﻿using Modal.Core.Auth;
using Modal.Core.Skins;
using Modal.ViewModels;

namespace Modal.Services;

/// <summary>
/// Puts on what the "Wear if" rules say as the game starts (skin and cape decided separately), and, for rules that
/// ask, puts back what was worn before once it closes. A failure never stops the game: it says so and plays on.
/// </summary>
public sealed class WearSwitcher
{
    private readonly AppServices _services;

    /// <summary>What to put back when an instance's game closes.</summary>
    private readonly Dictionary<string, Restore> _restores = new();

    private sealed record Restore(MinecraftAccount Account, ProfileSkin? Skin, bool PutSkinBack, string? CapeId, bool PutCapeBack);

    public WearSwitcher(AppServices services)
    {
        _services = services;
    }

    /// <summary>Before the game starts: changes the skin and cape if a rule says to. Returns what it did, for the log.</summary>
    public async Task<IReadOnlyList<string>> ApplyAsync(MinecraftAccount account, InstanceViewModel instance, string? server, string? world,
        CancellationToken ct)
    {
        var done = new List<string>();
        var rules = _services.WearRules;
        if (rules.Rules.Count == 0) return done;

        var context = new WearContext(account.Uuid, instance.Id, instance.GameVersion, instance.Loader, server, world is not null, DateTime.Now);
        var skinRule = rules.Pick(WearTarget.Skin, context, r => _services.Skins.Entries.Any(e => e.Id == r.ItemId));
        var capeRule = rules.Pick(WearTarget.Cape, context);
        if (skinRule is null && capeRule is null) return done;

        var before = await _services.SkinService.GetProfileAsync(account, ct);
        var activeCape = before.Capes.FirstOrDefault(c => c.IsActive)?.Id;
        var skinChanged = false;
        var capeChanged = false;

        // Another game on this account already changed what's worn and will put it back: what's worn now is that
        // game's rule's, not the player's own. The player's own (what that game will put back) is what this one puts
        // back too, never the other rule's skin in its place.
        var earlier = _restores.Where(r => r.Key != instance.Id && r.Value.Account.Uuid == account.Uuid).Select(r => r.Value).ToList();
        var ownSkin = earlier.FirstOrDefault(r => r.PutSkinBack) is { } skinOwner ? skinOwner.Skin : before.Skin;
        var ownCape = earlier.FirstOrDefault(r => r.PutCapeBack) is { } capeOwner ? capeOwner.CapeId : activeCape;

        // Noted after each change, not at the end: if the cape fails (or the launch stops) after the skin changed, the
        // skin is still put back.
        void Record()
        {
            var putSkinBack = skinChanged && skinRule!.SwitchBack;
            var putCapeBack = capeChanged && capeRule!.SwitchBack;
            if (putSkinBack || putCapeBack)
                _restores[instance.Id] = new Restore(account, ownSkin, putSkinBack, ownCape, putCapeBack);
            if (skinChanged || capeChanged)
                _applied[instance.Id] = new Applied(account.Uuid, instance.Name, skinChanged ? skinRule : null, capeChanged ? capeRule : null);
        }

        if (skinRule is not null && _services.Skins.Entries.FirstOrDefault(e => e.Id == skinRule.ItemId) is { } entry)
        {
            var png = await File.ReadAllBytesAsync(_services.Skins.PathOf(entry), ct);
            await _services.SkinService.UploadSkinAsync(account, png, entry.Model, ct);
            skinChanged = true;
            Record();
            done.Add($"Wearing {entry.Name} ({Describe(skinRule)})");
        }

        if (capeRule is not null)
        {
            var wanted = capeRule.ItemId.Length == 0 ? null : capeRule.ItemId;
            if (wanted != activeCape && (wanted is null || before.Capes.Any(c => c.Id == wanted)))
            {
                await _services.SkinService.SetCapeAsync(account, wanted, ct);
                capeChanged = true;
                Record();
                done.Add(wanted is null ? $"Cape hidden ({Describe(capeRule)})" : $"Wearing the {capeRule.ItemName} cape ({Describe(capeRule)})");
            }
        }
        return done;
    }

    /// <summary>The rules that changed what's worn for a game that's still running.</summary>
    private readonly Dictionary<string, Applied> _applied = new();

    private sealed record Applied(string AccountUuid, string InstanceName, WearRule? Skin, WearRule? Cape);

    private static readonly HashSet<WearConditionKind> TimeKinds = new() { WearConditionKind.Dates, WearConditionKind.Weekdays, WearConditionKind.TimeOfDay };

    /// <summary>
    /// Whether a "Wear if" rule is in effect for the skin (or cape) right now, and what that means for a change made
    /// by hand: a running game's rule puts the earlier one back when the game closes, and a date or time rule that
    /// holds now changes it again at the next Play. Null when nothing would undo the change.
    /// </summary>
    public (WearRule Rule, string Message)? InEffect(WearTarget target, MinecraftAccount account)
    {
        var what = target == WearTarget.Skin ? "skin" : "cape";
        foreach (var applied in _applied.Values.Where(a => a.AccountUuid == account.Uuid))
        {
            if ((target == WearTarget.Skin ? applied.Skin : applied.Cape) is not { } rule) continue;
            var item = ItemName(rule);
            return (rule, rule.SwitchBack
                ? $"{applied.InstanceName} is running with {item}, put on by a Wear if rule ({When(rule)}). When the game closes, Modal puts your earlier {what} back, which will undo this change."
                : $"{applied.InstanceName} is running with {item}, put on by a Wear if rule ({When(rule)}). The rule puts it on again the next time it applies.");
        }

        // Rules that hold right now whatever is played: only dates, days and times decide them.
        var now = DateTime.Now;
        var context = new WearContext(account.Uuid, "", "", default, null, false, now);
        var timed = _services.WearRules.Rules.Where(r => r.Target == target && r.Enabled && r.Conditions.Count > 0
                                                         && (r.AccountUuid is null || r.AccountUuid == account.Uuid)
                                                         && (target != WearTarget.Skin || _services.Skins.Entries.Any(e => e.Id == r.ItemId))
                                                         && (r.MatchAll
                                                             ? r.Conditions.All(c => TimeKinds.Contains(c.Kind) && c.Matches(context))
                                                             : r.Conditions.Any(c => TimeKinds.Contains(c.Kind) && c.Matches(context))))
            .OrderByDescending(r => r.MatchAll ? r.Conditions.Count : 1).ThenByDescending(r => r.Created).FirstOrDefault();
        if (timed is null) return null;
        return (timed, $"A Wear if rule says to wear {ItemName(timed)} right now ({When(timed)}). The next time you press Play, it will switch your {what} to that again.");
    }

    /// <summary>
    /// Before a change made by hand: if a rule is in effect, says so and asks. True to go ahead (also when no rule applies).
    /// </summary>
    /// <param name="from">What's worn now, for the picture (the account's own head if it's not said).</param>
    /// <param name="to">What it's changed to (none: the same one, changed).</param>
    public async Task<bool> ConfirmManualChangeAsync(WearTarget target, MinecraftAccount account, BlockArt? from = null, BlockArt? to = null)
    {
        if (InEffect(target, account) is not { } effect) return true;
        return await ViewModels.Dialogs.ConfirmViewModel.ShowAsync(_services, "A Wear if rule is in effect",
            effect.Message + " You can turn the rule off from the item's Wear if menu.", "Change anyway", danger: true,
            picture: new(ConfirmAct.Swap, from ?? BlockArt.Head(account.SkinUrl, account.Username), to ?? BlockArt.Head(account.SkinUrl, account.Username)));
    }

    private string ItemName(WearRule rule) => rule.Target == WearTarget.Skin
        ? _services.Skins.Entries.FirstOrDefault(e => e.Id == rule.ItemId)?.Name ?? rule.ItemName
        : rule.ItemId.Length == 0 ? "no cape" : $"the {rule.ItemName} cape";

    /// <summary>Just the conditions: "from Dec 1 to Dec 31", "playing Survival".</summary>
    private string When(WearRule rule) => string.Join(rule.MatchAll ? " and " : " or ", rule.Conditions.Select(Describe));

    /// <summary>After the game closed: puts back what was worn before, where a rule asked to.</summary>
    public async Task RestoreAsync(InstanceViewModel instance)
    {
        _applied.Remove(instance.Id);
        if (!_restores.Remove(instance.Id, out var restore)) return;
        // Another game on this account still running with a rule's skin (or cape) puts the player's own back when it
        // closes: putting it back now would only be undone in that game's place, so it's left to that one
        var others = _restores.Values.Where(r => r.Account.Uuid == restore.Account.Uuid).ToList();
        restore = restore with
        {
            PutSkinBack = restore.PutSkinBack && !others.Any(r => r.PutSkinBack),
            PutCapeBack = restore.PutCapeBack && !others.Any(r => r.PutCapeBack),
        };
        if (!restore.PutSkinBack && !restore.PutCapeBack) return;
        try
        {
            if (restore.PutSkinBack)
            {
                if (restore.Skin is { } skin)
                {
                    var png = await Core.Net.ModalHttp.Client.GetByteArrayAsync(skin.Url.Replace("http://", "https://"));
                    await _services.SkinService.UploadSkinAsync(restore.Account, png, skin.Model, CancellationToken.None);
                }
                else
                {
                    await _services.SkinService.ResetSkinAsync(restore.Account, CancellationToken.None);
                }
            }
            if (restore.PutCapeBack) await _services.SkinService.SetCapeAsync(restore.Account, restore.CapeId, CancellationToken.None);
            instance.AppendLog("[Modal] Put your usual skin and cape back");
        }
        catch (Exception ex)
        {
            _services.Toasts.Warning("Couldn't switch your skin back", ex is HttpRequestException ? "Check your internet connection." : ex.Message);
        }
    }

    /// <summary>"Christmas: Dec 1 – Dec 31"-style summary of what made a rule match.</summary>
    public string Describe(WearRule rule)
    {
        var parts = rule.Conditions.Select(Describe).ToList();
        return "Wear if: " + string.Join(rule.MatchAll ? " and " : " or ", parts);
    }

    public string Describe(WearCondition c) => c.Kind switch
    {
        WearConditionKind.Instance => "playing " + (_services.InstanceStore.All.FirstOrDefault(i => i.Id == c.InstanceId)?.Name ?? "a deleted instance"),
        WearConditionKind.Server => $"joining a server with \"{c.Text}\" in its address",
        WearConditionKind.Singleplayer => "playing singleplayer",
        WearConditionKind.GameVersion => $"playing Minecraft {c.Text}",
        WearConditionKind.Loader => "playing with " + Core.Loaders.LoaderInfo.DisplayName(c.Loader),
        WearConditionKind.Dates => $"from {MonthDay(c.FromMonth, c.FromDay)} to {MonthDay(c.ToMonth, c.ToDay)}",
        WearConditionKind.Weekdays => "on " + (c.Days.Count == 0 ? "no days" : string.Join(", ", c.Days.OrderBy(d => ((int)d + 6) % 7).Select(d => d.ToString()[..3]))),
        WearConditionKind.TimeOfDay => $"between {Clock(c.FromMinute)} and {Clock(c.ToMinute)}",
        _ => "",
    };

    private static string MonthDay(int month, int day) =>
        new DateTime(2000, Math.Clamp(month, 1, 12), Math.Clamp(day, 1, DateTime.DaysInMonth(2000, Math.Clamp(month, 1, 12)))).ToString("MMM d");

    public static string Clock(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";
}
