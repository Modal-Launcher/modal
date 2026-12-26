using Modal.Core.Instances;
using Modal.Core.Launch;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Core.Util;
using Modal.ViewModels;

namespace Modal.Services;

/// <summary>One of the versions in an instance's version picker.</summary>
/// <param name="PackVersion">A modpack's version (to download), or null.</param>
/// <param name="GameVersion">A Minecraft version (to migrate to), or null.</param>
public sealed record VersionChoice(string Key, string Label, string Detail, bool IsInstalled, bool IsActive,
    ProjectVersion? PackVersion, string? GameVersion);

/// <summary>
/// The version picker beside Play: one instance, several versions of it (<see cref="InstanceVersions"/>). A modpack's
/// instance lists the pack's versions, and one not installed yet downloads beside the others. Any other instance
/// lists Minecraft's versions, and moving to one brings every project that's available for it (migration).
/// </summary>
public sealed class InstanceVersionService(AppServices services)
{
    /// <summary>The version in use, as the picker's button says it: its Minecraft version.</summary>
    public static string LabelOf(InstanceConfig config) => "Minecraft " + config.GameVersion;

    /// <summary>What the version in use is kept as: a modpack's version ("14.1.1 for 26.2"), else its Minecraft version.</summary>
    private static string NameOf(InstanceConfig config) =>
        config.ModpackVersionId is { Length: > 0 } && config.VersionLabel is { Length: > 0 } pack ? pack : LabelOf(config);

    /// <summary>A modpack version in short: its number ("5.11"), or its name where the platform has no numbers.</summary>
    internal static string VersionText(ProjectVersion v) => v.VersionNumber is { Length: > 0 } n ? n : v.Name;

    /// <summary>Whether a pack's version is for the Minecraft in use, so it replaces the one there.</summary>
    internal static bool FitsInPlace(InstanceConfig config, ProjectVersion version) =>
        version.GameVersions.Count == 0 || version.GameVersions.Contains(config.GameVersion);

    /// <summary>The version the instance keeps for a Minecraft this pack's version is made for, if it has one.</summary>
    internal static InstanceVersion? OtherFor(InstanceConfig config, ProjectVersion version) =>
        config.OtherVersions.FirstOrDefault(o => version.GameVersions.Contains(o.GameVersion));

    private static string Detail(string gameVersion, LoaderType loader, string? loaderVersion = null) =>
        loader == LoaderType.Vanilla ? $"Minecraft {gameVersion}" : $"Minecraft {gameVersion} · {LoaderInfo.DisplayName(loader)} {loaderVersion}".TrimEnd();

    public async Task<IReadOnlyList<VersionChoice>> ChoicesAsync(InstanceViewModel vm)
    {
        var instance = vm.Model;
        var config = instance.Config;
        var active = InstanceVersions.ActiveKey(config);
        var choices = new List<VersionChoice>();

        if (ModpackService.IsIsolated(vm))
        {
            // The Minecraft versions the pack is made for, newest first. One the instance has switches over (Isolated, its
            // own files); another downloads the pack's newest version for it (a release where there is one).
            var packVersions = await services.Modpacks.VersionsAsync(vm);
            var games = NewestFirst(packVersions.SelectMany(v => v.GameVersions));
            // (older ones were kept under the pack's whole name for them)
            string? Known(string? id) => packVersions.FirstOrDefault(v => v.Id == id) is { } known ? VersionText(known) : null;
            foreach (var game in games)
            {
                var made = packVersions.Where(v => v.GameVersions.Contains(game)).ToList();
                var newest = made.FirstOrDefault(v => v.Channel == "release") ?? made[0];
                var isActive = config.GameVersion == game;
                var other = isActive ? null : config.OtherVersions.FirstOrDefault(o => o.GameVersion == game);
                var key = isActive ? active : other?.Key ?? InstanceVersions.KeyForPack(newest.Id);
                var detail = isActive ? Known(config.ModpackVersionId) ?? NameOf(config) : other is not null ? Known(other.ModpackVersionId) ?? other.Label : "Gets " + VersionText(newest) + (newest.Channel == "release" ? "" : $" ({newest.Channel})");
                choices.Add(new VersionChoice(key, "Minecraft " + game, detail, isActive || other is not null, isActive, newest, null));
            }
        }
        else
        {
            // Minecraft's versions (releases; snapshots too when Settings shows them): those set up first, then the rest.
            var manifest = await services.Manifest.GetAsync();
            var snapshots = services.Settings.Current.ShowSnapshots;
            foreach (var v in manifest.Versions.Where(v => v.IsRelease || snapshots && v.Type == "snapshot"))
            {
                var key = InstanceVersions.KeyForGame(v.Id);
                choices.Add(new VersionChoice(key, "Minecraft " + v.Id, config.Loader == LoaderType.Vanilla ? "Vanilla" : LoaderInfo.DisplayName(config.Loader),
                    InstanceVersions.Has(instance, key), key == active, null, v.Id));
            }
        }

        // What the instance has that the list doesn't show (a pack version since taken down, or kept under another key).
        if (!choices.Any(c => c.IsActive))
            choices.Insert(0, new VersionChoice(active, LabelOf(config), NameOf(config) is var n && n != LabelOf(config) ? n : Detail(config.GameVersion, config.Loader, config.LoaderVersion), true, true, null, null));
        foreach (var other in config.OtherVersions.Where(o => choices.All(c => c.Key != o.Key)))
            choices.Insert(1, new VersionChoice(other.Key, "Minecraft " + other.GameVersion,
                other.ModpackVersionId is { Length: > 0 } ? other.Label : Detail(other.GameVersion, other.Loader, other.LoaderVersion), true, false, null, null));

        // The one in use, the others set up, then the rest (each in their order).
        return choices.OrderByDescending(c => c.IsActive).ThenByDescending(c => c.IsInstalled).ToList();
    }

    /// <summary>Minecraft versions, newest first; snapshots (whose names don't compare) after the releases, as they came.</summary>
    internal static IReadOnlyList<string> NewestFirst(IEnumerable<string> games)
    {
        var all = games.Distinct().ToList();
        var releases = all.Where(ModpackInstaller.IsMinecraftRelease).OrderByDescending(g => g, VersionComparer.Instance).ToList();
        return releases.Concat(all.Except(releases)).ToList();
    }

    /// <summary>
    /// Whether the instance's files can change now: not while the game runs, nor while something else changes them
    /// (a switch, an update, a game getting ready). The player is told why not.
    /// </summary>
    internal bool CanChange(InstanceViewModel vm)
    {
        if (vm.IsRunning)
        {
            services.Toasts.Warning("Close the game first", $"{vm.Name} is running.");
            return false;
        }
        if (!vm.IsIdle)
        {
            services.Toasts.Info($"Wait for {vm.Name}", $"{vm.StatusText}. Try again once it's done.");
            return false;
        }
        return true;
    }

    /// <summary>Puts another of the instance's versions in use. Returns whether it did (the player is told why not).</summary>
    public async Task<bool> SwitchAsync(InstanceViewModel vm, VersionChoice choice)
    {
        if (!CanChange(vm)) return false;
        var instance = vm.Model;
        // Busy while the files move: Play, Update and another switch wait for it
        vm.State = InstanceState.Preparing;
        vm.Report(new LaunchProgress($"Switching to {choice.Label}"));
        IReadOnlyList<InstalledMod> leftovers = Array.Empty<InstalledMod>();
        try
        {
            await Task.Run(() => InstanceVersions.Switch(instance, choice.Key, NameOf(instance.Config), services.Instances.Save));
            try
            {
                leftovers = await Task.Run(() => InstalledModsService.RemoveLeftoverCopies(instance));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // the switch is done; they're looked for again at the next one
            }
        }
        catch (Exception ex)
        {
            services.Toasts.Error($"Couldn't switch {vm.Name} to {choice.Label}", ex switch
            {
                VersionFilesInUseException { PutBack: true } inUse =>
                    $"Another program has “{inUse.Item}” open (Minecraft, a picture viewer or a File Explorer window, maybe). Close it and try again. Nothing was changed.",
                VersionFilesInUseException inUse =>
                    $"Another program has “{inUse.Item}” open (Minecraft, a picture viewer or a File Explorer window, maybe). Close it and try again: what already moved goes back first.",
                IOException or UnauthorizedAccessException => "A file of the instance is open in another program. Close it and try again.",
                _ => ex.Message,
            });
            return false;
        }
        finally
        {
            vm.State = InstanceState.Idle;
            vm.Refresh();
            services.InstanceStore.NotifyChanged();
        }
        services.Toasts.Success($"{vm.Name} is on {choice.Label}", "Its content is that version's own. The other version is kept as it was.");
        if (leftovers.Count > 0)
        {
            var one = leftovers.Count == 1;
            var names = string.Join(", ", leftovers.Take(4).Select(m => $"{m.DisplayName} {m.Version}".Trim()));
            services.Toasts.Info(one ? "Removed a second copy of a mod" : $"Removed second copies of {leftovers.Count} mods",
                $"{names} {(one ? "was" : "were")} left over from an update that didn't finish, and the game would have loaded both."
                + (OperatingSystem.IsWindows() ? $" Find {(one ? "it" : "them")} in the Recycle Bin." : OperatingSystem.IsMacOS() ? $" Find {(one ? "it" : "them")} in the Trash." : ""));
        }
        return true;
    }

    /// <summary>
    /// A version of the instance's pack made for another Minecraft (picked in Update): the instance's version for that
    /// Minecraft takes it, so the one in use stays as it is. One the instance has is switched to and updated there; one
    /// it hasn't is downloaded beside the others. (Updating in place would leave two versions for one Minecraft.)
    /// </summary>
    public async Task<bool> UpdateOnOtherGameAsync(InstanceViewModel vm, ProjectVersion version)
    {
        var other = OtherFor(vm.Model.Config, version);
        if (other is null)
            return await DownloadAsync(vm, new VersionChoice(InstanceVersions.KeyForPack(version.Id), "Minecraft " + version.GameVersions[0], "",
                false, false, version, null));
        if (!await SwitchAsync(vm, new VersionChoice(other.Key, "Minecraft " + other.GameVersion, other.Label, true, false, null, null))) return false;
        return other.ModpackVersionId == version.Id || await services.Modpacks.UpdateAsync(vm, version);
    }

    /// <summary>Downloads a version of the instance's pack beside the others, then puts it in use.</summary>
    public Task<bool> DownloadAsync(InstanceViewModel vm, VersionChoice choice) =>
        RunAsync(vm, $"Getting {choice.Label}", choice.Key, async (progress, ct) =>
        {
            var (prepared, _) = await services.Modpacks.InstallVersionBesideAsync(vm, choice.PackVersion!, progress, ct);
            CopyPlayersFiles(vm.Model, prepared);
            return (prepared, VersionText(choice.PackVersion!), (string?)null);
        });

    /// <summary>
    /// A version of the instance for another Minecraft version: the same loader (its recommended version for that
    /// Minecraft), every project installed from Modrinth or CurseForge in a version for it where there is one, the
    /// player's configs, options, servers and hand-added resource and shader packs. Worlds stay with their version.
    /// </summary>
    public Task<bool> MigrateAsync(InstanceViewModel vm, VersionChoice choice) =>
        RunAsync(vm, $"Moving {vm.Name} to {choice.Label}", choice.Key, async (progress, ct) =>
        {
            var source = vm.Model;
            var game = choice.GameVersion!;
            var loader = source.Config.Loader;
            string? loaderVersion = null;
            if (loader != LoaderType.Vanilla)
            {
                progress.Report(($"Finding {LoaderInfo.DisplayName(loader)} for Minecraft {game}", null));
                var versions = await services.Loader(loader).GetVersionsAsync(game, ct);
                loaderVersion = (versions.FirstOrDefault(v => v.Recommended) ?? versions.FirstOrDefault())?.Version
                    ?? throw new ModPlatformException($"{LoaderInfo.DisplayName(loader)} isn't available for Minecraft {game}.");
            }
            var prepared = InstanceVersions.Prepare(source, choice.Key, game, loader, loaderVersion, null);
            CopyPlayersFiles(source, prepared);
            CopyFolder(source.GameDirectory, Path.Combine(source.GameDirectory, "config"), prepared.GameDirectory, Path.Combine(prepared.GameDirectory, "config"));

            // Hand-added packs (not from a platform) come as they are; Minecraft says if one is for another version.
            var contentIndex = ModInstaller.LoadContentIndex(source);
            foreach (var folder in new[] { "resourcepacks", "shaderpacks" })
            {
                var from = Path.Combine(source.GameDirectory, folder);
                if (!Directory.Exists(from)) continue;
                foreach (var entry in Directory.EnumerateFileSystemEntries(from))
                {
                // Never through a link the game made (Core.Util.SafeFiles); Sync puts its own back at the next start.
                if (Core.Util.SafeFiles.IsLink(entry)) continue;
                // Content records are keyed with the platform's own separator (ModInstaller: Path.Combine)
                if (contentIndex.ContainsKey(Path.Combine(folder, Path.GetFileName(entry))) || contentIndex.ContainsKey($"{folder}/{Path.GetFileName(entry)}")) continue;
                    var to = Path.Combine(prepared.GameDirectory, folder, Path.GetFileName(entry));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    if (Directory.Exists(entry)) CopyFolder(source.GameDirectory, entry, prepared.GameDirectory, to);
                    else Core.Util.SafeFiles.CopyBetween(source.GameDirectory, entry, prepared.GameDirectory, to);
                }
            }

            // Projects from Modrinth and CurseForge, each in a version for the new Minecraft (several at once).
            var mods = ModInstaller.LoadIndex(source).Values.Where(r => r.ProjectId.Length > 0).DistinctBy(r => (r.Source, r.ProjectId)).ToList();
            var packs = contentIndex.Values.Where(r => r.ProjectId.Length > 0 && r.Type is ContentType.ResourcePack or ContentType.Shader)
                .DistinctBy(r => (r.Source, r.ProjectId)).ToList();
            var all = mods.Concat(packs).ToList();
            var leftBehind = new List<string>();
            var failed = 0;
            var done = 0;
            using var gate = new SemaphoreSlim(4);
            await Task.WhenAll(all.Select(async record =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    if (record.Type is ContentType.ResourcePack or ContentType.Shader)
                        await services.ModInstaller.InstallAsync(record.Source, record.ProjectId, prepared, record.Type, null, null, ct);
                    else
                        await services.ModInstaller.InstallAsync(record.Source, record.ProjectId, prepared, null, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    lock (leftBehind) leftBehind.Add(ProjectNames.Show(record.Title));
                    Interlocked.Increment(ref failed);
                }
                finally
                {
                    gate.Release();
                    var n = Interlocked.Increment(ref done);
                    progress.Report(($"Moving projects to Minecraft {game}", 0.1 + 0.85 * n / Math.Max(1, all.Count)));
                }
            }));

            // Mods put in by hand: Modal can't know which project they are, so they stay behind.
            var known = ModInstaller.LoadIndex(source).Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(source.ModsDirectory))
                leftBehind.AddRange(Directory.GetFiles(source.ModsDirectory, "*.jar").Select(Path.GetFileName).Where(f => !known.Contains(f!)).Select(f => f!));

            var moved = all.Count - failed;
            var note = leftBehind.Count == 0
                ? $"All {all.Count} projects came along."
                : $"{moved} of {all.Count} projects came along. Not available for {game} (or added by hand): {string.Join(", ", leftBehind.Take(6))}{(leftBehind.Count > 6 ? $" and {leftBehind.Count - 6} more" : "")}.";
            return (prepared, choice.Label, note);
        });

    /// <summary>The work of making a new version, with the instance showing its progress; then that version in use.</summary>
    private async Task<bool> RunAsync(InstanceViewModel vm, string stage, string newKey,
        Func<IProgress<(string Stage, double? Fraction)>, CancellationToken, Task<(Instance Prepared, string Label, string? Note)>> work)
    {
        if (!CanChange(vm)) return false;
        using var cts = new CancellationTokenSource();
        vm.PrepareCancellation = cts;
        vm.State = InstanceState.Preparing;
        vm.Report(new LaunchProgress(stage));
        // A version the instance already has is never given up below as if it were the half-made new one
        var added = InstanceVersions.Has(vm.Model, newKey);
        try
        {
            var progress = new Progress<(string Stage, double? Fraction)>(p => vm.Report(new LaunchProgress(p.Stage, p.Fraction)));
            // (An update cut short is put back first: the new version is made from what the instance has)
            if (!await Task.Run(() => ModpackInstaller.RecoverInterruptedUpdate(vm.Model)))
                throw new IOException("A file of the instance is open in another program. Close it and try again.");
            var (prepared, label, note) = await work(progress, cts.Token);
            added = true;
            InstanceVersions.Add(vm.Model, prepared, newKey, label);
            services.Instances.Save(vm.Model);
            vm.State = InstanceState.Idle;
            if (!await SwitchAsync(vm, new VersionChoice(newKey, "Minecraft " + prepared.Config.GameVersion, "", true, false, null, null))) return false;
            if (note is not null) services.Toasts.Show(ToastKind.Success, $"{vm.Name} is on Minecraft {prepared.Config.GameVersion}", note, "Play", () => _ = vm.PlayCommand.ExecuteAsync(null));
            return true;
        }
        catch (Exception ex)
        {
            vm.State = InstanceState.Idle;
            if (!added) InstanceVersions.Discard(vm.Model, newKey); // its half-made place goes
            if (ex is OperationCanceledException) services.Toasts.Info($"Stopped: {stage}");
            else if (!ViewModels.Dialogs.MalwareBlockedViewModel.ShowFor(ex, services, ViewModels.Dialogs.BlockedWork.UpdatePack, vm.Name, Controls.Scenes.BlockArt.For(vm)))
                services.Toasts.Error($"Couldn't finish: {stage}", ex is HttpRequestException ? "Check your internet connection and try again." : ex.Message);
            return false;
        }
        finally
        {
            vm.PrepareCancellation = null;
            vm.Refresh();
            services.InstanceStore.NotifyChanged();
        }
    }

    /// <summary>The player's own settings carried to a new version: options (keys, video) and the server list.</summary>
    private static void CopyPlayersFiles(Instance from, Instance to)
    {
        foreach (var name in new[] { "options.txt", "servers.dat" })
        {
            var file = Path.Combine(from.GameDirectory, name);
            // Read only as a plain file of the old version's folder, written only into the new one's (never through a
            // link either game left).
            try { if (File.Exists(file)) Core.Util.SafeFiles.CopyBetween(from.GameDirectory, file, to.GameDirectory, Path.Combine(to.GameDirectory, name)); }
            catch (IOException) { /* not essential */ }
        }
    }

    private static void CopyFolder(string fromRoot, string from, string toRoot, string to)
    {
        if (!Directory.Exists(from) || Core.Util.SafeFiles.IsLink(from)) return;
        Core.Util.SafeFiles.EnsureNoLink(toRoot, to);
        foreach (var dir in Core.Util.SafeFiles.FoldersIn(from, recursive: true))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        Directory.CreateDirectory(to);
        foreach (var file in Core.Util.SafeFiles.FilesIn(from, recursive: true))
            Core.Util.SafeFiles.CopyBetween(fromRoot, file, toRoot, Path.Combine(to, Path.GetRelativePath(from, file)));
    }
}
