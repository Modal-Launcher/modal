using System.Text.Json.Nodes;
using Modal.Core.Crashes;
using Modal.Core.Mods;
using Modal.ViewModels;

namespace Modal.Services;

/// <summary>A mod found on Modrinth or CurseForge for an id a crash named, with the name players know it by.</summary>
public sealed record ResolvedMod(ModSource Source, string ProjectId, string Title);

/// <summary>
/// Makes the fix a crash diagnosis offers. Each returns what was done, for the popup to say. Fixes that change mods
/// tell the instance which files changed, so its Content tab shows them straight away.
/// </summary>
public static class CrashFixer
{
    /// <summary>Whether a fix changes the instance's mods (the popup then offers to show them).</summary>
    public static bool ChangesMods(CrashFix fix) =>
        fix.Kind is CrashFixKind.DisableMods or CrashFixKind.EnableMods or CrashFixKind.InstallMods or CrashFixKind.UpdateMods;

    /// <param name="resolved">Mods already looked up for the ids an install fix names (see <see cref="ResolveModsAsync"/>).</param>
    public static async Task<string> ApplyAsync(AppServices services, InstanceViewModel vm, CrashFix fix, IProgress<string>? status,
        CancellationToken ct, IReadOnlyDictionary<string, ResolvedMod>? resolved = null)
    {
        var instance = vm.Model;
        var config = instance.Config;
        var game = instance.GameDirectory;

        switch (fix.Kind)
        {
            case CrashFixKind.RaiseMemory:
            case CrashFixKind.LowerMemory:
                config.MemoryMb = fix.Value;
                Save();
                return $"This instance now uses {fix.Value / 1024.0:0.#} GB of memory.";

            case CrashFixKind.ResetJvmArguments:
                // Empty (not unset) also overrides arguments set as the default for every instance.
                config.JvmArguments = string.IsNullOrWhiteSpace(services.Settings.Current.JvmArguments) ? null : "";
                Save();
                return "Custom Java arguments are off for this instance.";

            case CrashFixKind.TurnOffSandbox:
                // This instance only: a failure in one instance (which another instance's mod might have caused) never
                // takes the sandbox away from the others.
                config.Sandbox = false;
                Save();
                return "The sandbox is off for this instance; its game starts without it.";

            case CrashFixKind.ResetSandboxHome:
                return Core.Launch.GameSandbox.DeleteHome(services.Paths, instance)
                    ? "This instance's sandbox files were reset; mods make them again."
                    : throw new IOException("Its sandbox files couldn't all be deleted. Close anything using them and try again.");

            case CrashFixKind.UseBundledJava:
                config.JavaPath = string.IsNullOrWhiteSpace(services.Settings.Current.JavaPath) ? null : "";
                Save();
                return "This instance now uses the Java Modal downloads for it.";

            case CrashFixKind.RepairJava:
                // Without its marker, a runtime's files are checked (and fetched again) on the next launch.
                foreach (var marker in SafeFiles(services.Paths.Runtimes, ".modal-runtime.json", SearchOption.AllDirectories))
                    TryDelete(marker);
                RepairGameFiles();
                return "Java and the game files will be checked and repaired on the next launch.";

            case CrashFixKind.RepairGameFiles:
                RepairGameFiles();
                return "The game files and the mod loader will be checked and repaired on the next launch.";

            case CrashFixKind.DeleteAndRepair:
                foreach (var target in fix.Targets)
                {
                    if (target == "<natives>") TryDeleteDirectory(services.Paths.Natives);
                    // The path comes from a crash log (which mods write to): only a damaged library is ever deleted.
                    else if (target.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) && IsInside(target, services.Paths.Libraries)) TryDelete(target);
                }
                RepairGameFiles();
                return "The damaged files were removed; they'll be downloaded again on the next launch.";

            case CrashFixKind.DisableMods:
            {
                var turnedOff = new List<string>();
                var changes = new List<(string, string)>();
                var mods = ModLocator.Load(instance);
                foreach (var path in fix.Targets.Where(File.Exists))
                {
                    // The paths come from the crash log: only files in the game folder, not reached through a link.
                    Core.Util.SafeFiles.EnsureNoLink(game, path);
                    InstalledModsService.TurnOff(path);
                    turnedOff.Add(NameOf(mods, path));
                    changes.Add((path, "Turned off"));
                }
                Changed(changes);
                return turnedOff.Count == 0 ? "Those mods were already off." : $"Turned off {Names(turnedOff)}.";
            }

            case CrashFixKind.EnableMods:
            {
                var turnedOn = new List<string>();
                var changes = new List<(string, string)>();
                var mods = ModLocator.Load(instance);
                foreach (var path in fix.Targets)
                {
                    if (TurnOn(game, path) is not { } on) continue;
                    turnedOn.Add(NameOf(mods, path));
                    changes.Add((on, "Turned on"));
                }
                Changed(changes);
                return turnedOn.Count == 0 ? "Those mods were already on." : $"Turned {Names(turnedOn)} back on.";
            }

            case CrashFixKind.InstallMods:
            {
                var done = new List<string>();
                var failed = new List<string>();
                var changes = new List<(string, string)>();
                foreach (var id in fix.Targets)
                {
                    ct.ThrowIfCancellationRequested();
                    var known = resolved?.GetValueOrDefault(id);
                    // Already there but turned off: it only needs turning on.
                    var mods = ModLocator.Load(instance);
                    if (mods.TurnedOff(id) is { } off && TurnOn(game, off.FilePath) is { } on)
                    {
                        done.Add($"turned {off.DisplayName} back on");
                        changes.Add((on, "Turned on"));
                        continue;
                    }
                    status?.Report($"Installing {known?.Title ?? id}");
                    if (await InstallMissingAsync(services, instance, id, known, status, ct) is { } installed)
                    {
                        done.Add("installed " + installed.Title + (installed.Extras.Count == 0 ? ""
                            : $" (and {Names(installed.Extras)}, which it needs)"));
                        changes.AddRange(installed.Files.Select(f => (f, "Just installed")));
                    }
                    else failed.Add(known?.Title ?? id);
                }
                Changed(changes);
                if (done.Count == 0)
                    throw new InvalidOperationException($"Couldn't find {Names(failed)} for Minecraft {config.GameVersion} on Modrinth or CurseForge. Look for it in Discover.");
                var text = Capitalized(Names(done));
                return failed.Count == 0 ? text + "." : $"{text}; couldn't find {Names(failed)} (look for it in Discover).";
            }

            case CrashFixKind.UpdateMods:
            {
                var updated = new List<string>();
                var changes = new List<(string, string)>();
                var mods = ModLocator.Load(instance);
                foreach (var path in fix.Targets)
                {
                    ct.ThrowIfCancellationRequested();
                    var jar = mods.Jars.FirstOrDefault(j => string.Equals(j.FilePath, path, StringComparison.OrdinalIgnoreCase));
                    if (jar is null) continue;
                    status?.Report($"Updating {jar.DisplayName}");
                    if (jar.Record is { } record && record.ProjectId.Length > 0)
                    {
                        var result = await services.ModInstaller.InstallAsync(record.Source, record.ProjectId, instance, status, ct);
                        updated.Add(jar.DisplayName);
                        changes.AddRange(FilesOf(instance, result.Installed).Select(f => (f, "Updated")));
                    }
                    else if (jar.MainId is { } id)
                    {
                        // Installed from somewhere else: the Modrinth copy goes in, and the old file comes out
                        // (unless the new one landed under the same name, replacing it).
                        var before = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
                        if (await InstallMissingAsync(services, instance, id, null, status, ct) is not { } installed) continue;
                        if (File.Exists(path) && File.GetLastWriteTimeUtc(path) == before)
                        {
                            // Found by its name only: when it turns out to be another mod, the player's own file stays.
                            if (!installed.Files.Any(f => id.Equals(InstalledModsService.ModIdOf(File.Exists(f) ? f : f + InstalledModsService.DisabledSuffix), StringComparison.OrdinalIgnoreCase)))
                            {
                                changes.AddRange(installed.Files.Select(f => (f, "Just installed")));
                                continue;
                            }
                            TryDelete(path);
                        }
                        updated.Add(installed.Title);
                        changes.AddRange(installed.Files.Select(f => (f, "Updated")));
                    }
                }
                Changed(changes);
                if (updated.Count == 0) throw new InvalidOperationException("No newer version was found. Try turning the mod off instead.");
                return $"Updated {Names(updated)}.";
            }

            case CrashFixKind.UpdateLoader:
            {
                status?.Report("Finding the newest loader");
                var versions = await services.Loader(config.Loader).GetVersionsAsync(config.GameVersion, ct);
                var newest = versions.FirstOrDefault(v => v.Stable) ?? versions.FirstOrDefault()
                             ?? throw new InvalidOperationException("No loader version was found for this Minecraft version.");
                var old = config.LoaderVersion;
                config.LoaderVersion = newest.Version;
                config.InstalledVersionId = null;
                Save();
                return old == newest.Version
                    ? $"Already on the newest loader ({newest.Version}); it will be reinstalled on the next launch."
                    : $"Switched from {old} to {newest.Version}; it installs on the next launch.";
            }

            case CrashFixKind.ResetConfigFiles:
                foreach (var path in fix.Targets.Where(p => File.Exists(p) && IsInside(p, game)))
                    SetAside(game, path);
                return "Set the broken settings file aside; the mod makes a fresh one.";

            case CrashFixKind.ResetOptions:
                SetAside(game, Path.Combine(game, "options.txt"));
                return "Game settings were reset (the old file is kept as options.txt.broken).";

            case CrashFixKind.DisableShaders:
                DisableShaders(game);
                return "Shaders are off.";

            case CrashFixKind.LowerGraphics:
                DisableShaders(game);
                EditOptions(game, lines => lines.Select(l =>
                    l.StartsWith("renderDistance:", StringComparison.Ordinal) && int.TryParse(l["renderDistance:".Length..], out var r) && r > 8 ? "renderDistance:8"
                    : l.StartsWith("simulationDistance:", StringComparison.Ordinal) && int.TryParse(l["simulationDistance:".Length..], out var s) && s > 8 ? "simulationDistance:8"
                    : l));
                return "Render distance is 8 chunks and shaders are off.";

            case CrashFixKind.ResetResourcePacks:
                EditOptions(game, lines => lines.Select(l =>
                    l.StartsWith("resourcePacks:", StringComparison.Ordinal) ? "resourcePacks:" + KeepBuiltIn(l["resourcePacks:".Length..])
                    : l.StartsWith("incompatibleResourcePacks:", StringComparison.Ordinal) ? "incompatibleResourcePacks:[]"
                    : l));
                return "Your resource packs are switched off (still installed).";

            case CrashFixKind.DisableEarlyWindow:
            {
                var path = Path.Combine(game, "config", "fml.toml");
                var lines = File.Exists(path) ? ReadLines(game, path) : new List<string>();
                var index = lines.FindIndex(l => l.TrimStart().StartsWith("earlyWindowControl", StringComparison.Ordinal));
                if (index >= 0) lines[index] = "earlyWindowControl = false";
                else lines.Add("earlyWindowControl = false");
                await Task.Run(() => Core.Util.SafeFiles.WriteAllLines(game, path, lines), ct);
                return "The early loading screen is off.";
            }

            case CrashFixKind.OpenUri:
                if (fix.Targets.FirstOrDefault() is { } uri)
                {
                    // Windows' own pages ("Free up space") are Modal's; anything else has to be a web page.
                    if (uri.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)) Platform.OpenSystemSettings(uri);
                    else Platform.OpenUrl(uri);
                }
                return "";

            case CrashFixKind.OpenFolder:
                if (fix.Targets.FirstOrDefault() is { } folder)
                {
                    Directory.CreateDirectory(folder);
                    Platform.OpenFolder(folder);
                }
                return "";

            default:
                return "";
        }

        void Save() => services.Instances.Save(instance);

        // The Content tab reads the mods again and shows these first, with a badge.
        void Changed(List<(string Path, string Label)> changes)
        {
            services.InstanceStore.NotifyChanged();
            vm.NotifyContentChanged(changes);
        }

        void RepairGameFiles()
        {
            config.InstalledVersionId = null;
            Save();
        }
    }

    // ------------------------------------------------------------ finding and installing mods by id

    /// <summary>
    /// Looks up the mods behind ids a crash named ("fabric-api", "cloth_config"), for the popup to call them by
    /// their real names and for the fix to install. Ids nothing was found for are left out.
    /// </summary>
    public static async Task<Dictionary<string, ResolvedMod>> ResolveModsAsync(AppServices services, IEnumerable<string> ids,
        CancellationToken ct)
    {
        var found = new Dictionary<string, ResolvedMod>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            await foreach (var mod in FindModsAsync(services, id, ct))
            {
                found[id] = mod;
                break;
            }
        }
        return found;
    }

    /// <summary>Where a mod id might be: its likely Modrinth slugs first, then CurseForge (with an API key).</summary>
    private static async IAsyncEnumerable<ResolvedMod> FindModsAsync(AppServices services, string id,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var slugs = CrashAnalyzer.ModrinthSlugs(id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var slug in slugs)
        {
            ResolvedMod? mod = null;
            try
            {
                var project = await services.Modrinth.GetProjectAsync(slug, ct);
                mod = new ResolvedMod(ModSource.Modrinth, project.ProjectId, project.Title);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // not that slug
            }
            if (mod is not null) yield return mod;
        }

        if (string.IsNullOrWhiteSpace(services.Settings.CurseForgeApiKey)) yield break;
        ResolvedMod? curse = null;
        try
        {
            // CurseForge has no lookup by slug: its search, narrowed to a result with one of the slugs.
            var page = await services.CurseForge.SearchAsync(new ModSearchQuery(id, null, null, ModSort.Relevance, 0, 20), ct);
            var hit = page.Hits.FirstOrDefault(h => slugs.Contains(h.Slug, StringComparer.OrdinalIgnoreCase));
            if (hit is not null) curse = new ResolvedMod(ModSource.CurseForge, hit.ProjectId, hit.Title);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // CurseForge unavailable: Modrinth was the main hope anyway
        }
        if (curse is not null) yield return curse;
    }

    /// <summary>
    /// Installs a mod (and what it needs) by its id: the mod found for it already, then every other place it may be.
    /// Its name and files on success.
    /// </summary>
    private static async Task<(string Title, List<string> Files, List<string> Extras)?> InstallMissingAsync(AppServices services, Core.Instances.Instance instance,
        string id, ResolvedMod? known, IProgress<string>? status, CancellationToken ct)
    {
        var tried = new HashSet<(ModSource, string)>();
        var candidates = FindModsAsync(services, id, ct);
        if (known is not null) candidates = Prepend(known, candidates);
        await foreach (var mod in candidates.WithCancellation(ct))
        {
            if (!tried.Add((mod.Source, mod.ProjectId))) continue;
            try
            {
                var result = await services.ModInstaller.InstallAsync(mod.Source, mod.ProjectId, instance, status, ct);
                var files = FilesOf(instance, result.Installed);
                if (files.Count == 0 && ModInstaller.InstalledProjects(instance).Contains((mod.Source, mod.ProjectId)))
                    files = FilesOf(instance, new[] { new ModRecord { Source = mod.Source, ProjectId = mod.ProjectId } });
                // What came with it (its own dependencies), by name.
                var extras = result.Installed.Select(r => r.Title).Where(t => t.Length > 0 && t != mod.Title).Distinct().ToList();
                if (files.Count > 0) return (mod.Title, files, extras);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // No version for this game version and loader there: try the next place.
            }
        }
        return null;

        static async IAsyncEnumerable<ResolvedMod> Prepend(ResolvedMod first, IAsyncEnumerable<ResolvedMod> rest)
        {
            yield return first;
            await foreach (var mod in rest) yield return mod;
        }
    }

    /// <summary>The files in the mods folder that came from these projects.</summary>
    private static List<string> FilesOf(Core.Instances.Instance instance, IEnumerable<ModRecord> records)
    {
        var wanted = records.Select(r => (r.Source, r.ProjectId)).ToHashSet();
        return ModInstaller.LoadIndex(instance)
            .Where(e => wanted.Contains((e.Value.Source, e.Value.ProjectId)))
            .Select(e => Path.Combine(instance.ModsDirectory, e.Key))
            .Where(p => File.Exists(p) || File.Exists(p + InstalledModsService.DisabledSuffix))
            .ToList();
    }

    /// <summary>Turns a mod back on (drops ".disabled"). Its path when on, or null when there was nothing to do.</summary>
    private static string? TurnOn(string game, string path)
    {
        if (!path.EndsWith(InstalledModsService.DisabledSuffix, StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return null;
        Core.Util.SafeFiles.EnsureNoLink(game, path);
        var on = path[..^InstalledModsService.DisabledSuffix.Length];
        if (File.Exists(on)) return null; // (a jar of that name is on already: it isn't written over)
        File.Move(path, on);
        return on;
    }

    private static string NameOf(ModLocator mods, string path) =>
        mods.Jars.FirstOrDefault(j => string.Equals(j.FilePath, path, StringComparison.OrdinalIgnoreCase))?.DisplayName
        ?? Path.GetFileNameWithoutExtension(path);

    private static string Names(IReadOnlyList<string> names) => names.Count switch
    {
        0 => "",
        1 => names[0],
        _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
    };

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static void DisableShaders(string game)
    {
        foreach (var file in new[] { "config/iris.properties", "config/oculus.properties" })
        {
            var path = Path.Combine(game, file);
            if (!File.Exists(path)) continue;
            EditLines(game, path, lines => lines.Select(l => l.TrimStart().StartsWith("enableShaders", StringComparison.Ordinal) ? "enableShaders=false" : l));
        }
        var optifine = Path.Combine(game, "optionsshaders.txt");
        if (File.Exists(optifine))
            EditLines(game, optifine, lines => lines.Select(l => l.StartsWith("shaderPack=", StringComparison.Ordinal) ? "shaderPack=OFF" : l));
    }

    /// <summary>
    /// A settings file's lines. The game (and its mods) wrote it, so it's read only when it's a plain file in the game
    /// folder, not through a link (which would have Modal copy another file into it) and not over 4 MB.
    /// </summary>
    private static List<string> ReadLines(string game, string path)
    {
        var text = Core.Util.SafeFiles.ReadAllText(game, path, 4 * 1024 * 1024)
                   ?? throw new IOException($"{Path.GetFileName(path)} is reached through a link or isn't a plain file, so Modal leaves it alone.");
        var lines = new List<string>();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line) lines.Add(line);
        return lines;
    }

    private static void EditOptions(string game, Func<IEnumerable<string>, IEnumerable<string>> change)
    {
        var path = Path.Combine(game, "options.txt");
        if (!File.Exists(path)) return;
        EditLines(game, path, change);
    }

    /// <summary>
    /// Changes a game config file line by line, written back whole or not at all and in its own encoding and line
    /// ends (an "ANSI" file read as UTF-8 would have every accented letter replaced for good). Read only as a plain file
    /// in the game folder and written as a new file over it (TextFile), never through a link the game left there.
    /// </summary>
    private static void EditLines(string game, string path, Func<IEnumerable<string>, IEnumerable<string>> change)
    {
        var file = Modal.Core.Files.TextFile.Read(game, path);
        file.Write(string.Join("\n", change(file.Text.Replace("\r\n", "\n").Split('\n'))));
    }

    /// <summary>The built-in packs of a pack list (["vanilla","file/x.zip","fabric"] → ["vanilla","fabric"]).</summary>
    private static string KeepBuiltIn(string json)
    {
        try
        {
            var packs = JsonNode.Parse(json)?.AsArray().Select(p => p?.GetValue<string>()).OfType<string>()
                .Where(p => !p.StartsWith("file/", StringComparison.Ordinal)).ToList() ?? new List<string>();
            if (!packs.Contains("vanilla")) packs.Insert(0, "vanilla");
            return new JsonArray(packs.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()).ToJsonString();
        }
        catch
        {
            return "[\"vanilla\"]";
        }
    }

    private static void SetAside(string game, string path)
    {
        if (!File.Exists(path)) return;
        // Renamed in place: not a file somewhere else that a link in the game folder leads to.
        Core.Util.SafeFiles.EnsureNoLink(game, path);
        var target = path + ".broken";
        if (File.Exists(target)) target = path + $".broken-{DateTime.Now:yyyyMMdd-HHmmss}";
        File.Move(path, target);
    }

    private static bool IsInside(string path, string folder) => Core.Security.SafePaths.IsInside(path, folder);

    private static IEnumerable<string> SafeFiles(string folder, string pattern, SearchOption option)
    {
        try { return Directory.Exists(folder) ? Directory.GetFiles(folder, pattern, option) : Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* in use: left for the next try */ }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { /* in use */ }
    }
}
