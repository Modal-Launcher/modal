using System.Text.RegularExpressions;
using Modal.Core.Loaders;

namespace Modal.Core.Crashes;

/// <summary>
/// Reads why the game crashed from its log, crash report and the JVM's crash file, and says it in plain English with
/// a fix Modal can make. Rules run in order, the most specific first; the first that recognises the crash wins.
/// Null when nothing is recognised (the player then only hears that the game closed).
/// </summary>
public static partial class CrashAnalyzer
{
    public static CrashDiagnosis? Analyze(CrashInput input, ModLocator? mods = null)
    {
        var context = new Context(input, mods ?? ModLocator.Load(input.Instance));
        foreach (var rule in Rules)
        {
            try
            {
                if (rule(context) is { } diagnosis) return diagnosis;
            }
            catch
            {
                // A rule that trips over unusual output just doesn't match.
            }
        }
        return null;
    }

    /// <summary>How many kinds of crash Modal recognises.</summary>
    public static int RuleCount => Rules.Length;

    private sealed class Context
    {
        private readonly Dictionary<string, Regex> _regexes = new();

        public Context(CrashInput input, ModLocator mods)
        {
            Input = input;
            Mods = mods;
        }

        public CrashInput Input { get; }
        public ModLocator Mods { get; }
        public string Text => Input.Text;
        public LoaderType Loader => Input.Instance.Config.Loader;

        public Match Match(string pattern, string? text = null)
        {
            if (!_regexes.TryGetValue(pattern, out var regex))
                _regexes[pattern] = regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant,
                    TimeSpan.FromSeconds(2));
            return regex.Match(text ?? Text);
        }

        public IEnumerable<Match> Matches(string pattern, string? text = null)
        {
            Match(pattern, "");
            return _regexes[pattern].Matches(text ?? Text);
        }

        public bool Has(string pattern, string? text = null) => Match(pattern, text).Success;

        /// <summary>The whole line a match is on, trimmed (what the popup shows as what it went by).</summary>
        public string Line(Match match, string? text = null)
        {
            var source = text ?? Text;
            var start = source.LastIndexOf('\n', Math.Max(0, match.Index - 1)) + 1;
            var end = source.IndexOf('\n', match.Index + Math.Max(0, match.Length - 1));
            var line = source[start..(end < 0 ? source.Length : end)].Trim();
            return line.Length > 300 ? line[..300] + "…" : line;
        }

        public bool HasShaderMod => Mods.Enabled.Any(j => j.Ids.Overlaps(ShaderModIds) || j.FileName.Contains("optifine", StringComparison.OrdinalIgnoreCase));

        public bool ShadersOn => HasShaderMod && ShaderPackActive(Input.Instance.GameDirectory);
    }

    private static readonly HashSet<string> ShaderModIds = new(StringComparer.OrdinalIgnoreCase) { "iris", "oculus", "optifabric" };

    /// <summary>Whether a shader pack is switched on (Iris / Oculus / OptiFine settings).</summary>
    public static bool ShaderPackActive(string gameDirectory)
    {
        foreach (var file in new[] { "config/iris.properties", "config/oculus.properties" })
        {
            var path = Path.Combine(gameDirectory, file);
            if (File.Exists(path) && File.ReadLines(path).Any(l => l.Trim().Equals("enableShaders=true", StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        var optifine = Path.Combine(gameDirectory, "optionsshaders.txt");
        return File.Exists(optifine) && File.ReadLines(optifine).Any(l => l.StartsWith("shaderPack=", StringComparison.Ordinal)
                                                                         && !l.Equals("shaderPack=OFF", StringComparison.Ordinal)
                                                                         && !l.Equals("shaderPack=", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------ fixes

    private static string Gb(int mb) => mb % 1024 == 0 ? $"{mb / 1024} GB" : $"{mb / 1024.0:0.#} GB";

    private static CrashFix RaiseMemory(Context c)
    {
        var current = Math.Max(512, c.Input.MemoryMb);
        var system = c.Input.SystemMemoryMb > 0 ? c.Input.SystemMemoryMb : 8192;
        var ceiling = Math.Max(2048, Math.Min(16384, (int)(system * 0.6) / 512 * 512));
        var target = Math.Min(ceiling, Math.Max(4096, (current + 2048 + 1023) / 1024 * 1024));
        if (target <= current)
            return new CrashFix(CrashFixKind.LowerGraphics, "Lower the graphics load",
                $"It already has {Gb(current)}, about as much as this computer can spare. Modal will lower the render distance and turn off shaders, which need less memory.",
                Array.Empty<string>());
        return new CrashFix(CrashFixKind.RaiseMemory, $"Give it {Gb(target)}",
            $"Modal will let this instance use {Gb(target)} of memory instead of {Gb(current)}.", Array.Empty<string>(), target);
    }

    private static CrashFix LowerMemory(Context c)
    {
        var current = Math.Max(1024, c.Input.MemoryMb);
        var system = c.Input.SystemMemoryMb > 0 ? c.Input.SystemMemoryMb : 8192;
        var target = Math.Max(1024, Math.Min(current - 1024, (int)(system * 0.4) / 512 * 512));
        if (target >= current) target = Math.Max(1024, current / 2 / 512 * 512);
        return new CrashFix(CrashFixKind.LowerMemory, $"Use {Gb(target)} instead",
            $"Modal will let this instance use {Gb(target)} of memory instead of {Gb(current)}, leaving room for the rest of the computer.",
            Array.Empty<string>(), target);
    }

    private static CrashFix ResetJvmArguments(Context c) => new(CrashFixKind.ResetJvmArguments, "Reset Java arguments",
        "Modal will stop passing the custom Java arguments to this instance (you can see and change them in its settings).",
        Array.Empty<string>());

    private static CrashFix UseBundledJava() => new(CrashFixKind.UseBundledJava, "Use the right Java",
        "Modal will stop using your custom Java for this instance and download the version this Minecraft needs.", Array.Empty<string>());

    private static CrashFix RepairJava(Context c) => c.Input.CustomJavaPath is { Length: > 0 }
        ? UseBundledJava()
        : new CrashFix(CrashFixKind.RepairJava, "Repair Java", "Modal will check Java's files and download them again where needed on the next launch.", Array.Empty<string>());

    private static CrashFix RepairGameFiles() => new(CrashFixKind.RepairGameFiles, "Repair game files",
        "Modal will check the game, its libraries and the mod loader, and download anything missing or damaged on the next launch.", Array.Empty<string>());

    private static CrashFix DisableMods(IEnumerable<ModJar?> jars)
    {
        var list = jars.OfType<ModJar>().Where(j => j.Enabled).DistinctBy(j => j.FilePath).ToList();
        if (list.Count == 0) return CrashFix.None;
        var names = Names(list.Select(j => j.DisplayName));
        return new CrashFix(CrashFixKind.DisableMods, list.Count == 1 ? $"Turn off {list[0].DisplayName}" : $"Turn off {list.Count} mods",
            $"Modal will turn off {names}. Nothing is deleted: you can turn {(list.Count == 1 ? "it" : "them")} back on in the instance's Content tab.",
            list.Select(j => j.FilePath).ToList());
    }

    /// <summary>
    /// Gets missing mods in: ones that are in the mods folder but turned off are turned back on; the rest are found
    /// on Modrinth (or CurseForge) and installed. Targets are the mod ids either way.
    /// </summary>
    private static CrashFix InstallMods(Context c, IEnumerable<(string Id, string? Name)> mods)
    {
        var list = mods.Where(m => !ModLocator.IsPlatformId(m.Id)).DistinctBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) return CrashFix.None;
        var off = list.Select(m => c.Mods.TurnedOff(m.Id)).ToList();
        if (off.All(j => j is not null)) return EnableMods(off!);

        // Named as the jar has it when it's there (turned off), as the log or Modal knows it otherwise.
        string Name((string Id, string? Name) m, ModJar? jar) => jar?.DisplayName ?? m.Name ?? m.Id;
        var toInstall = list.Where((_, i) => off[i] is null).ToList();
        var toEnable = list.Select((m, i) => (m, Jar: off[i])).Where(x => x.Jar is not null).ToList();
        var summary = $"Modal will find {Names(toInstall.Select(m => Name(m, null)))} on Modrinth or CurseForge and install the version made for this instance.";
        if (toEnable.Count > 0)
            summary = $"Modal will turn {Names(toEnable.Select(x => Name(x.m, x.Jar)))} back on (it's installed but off), then find {Names(toInstall.Select(m => Name(m, null)))} on Modrinth or CurseForge and install the version made for this instance.";
        return new CrashFix(CrashFixKind.InstallMods, list.Count == 1 ? $"Install {Name(list[0], null)}" : $"Get {list.Count} mods", summary,
            list.Select(m => m.Id).ToList());
    }

    /// <summary>What a mod needs is there but turned off: said that way, by the names in the jars.</summary>
    private static CrashDiagnosis TurnedOff(Context c, CrashFix fix, string? evidence)
    {
        var names = fix.Targets.Select(p => c.Mods.ByFile(p)?.DisplayName ?? Path.GetFileNameWithoutExtension(p)).ToList();
        var one = names.Count == 1;
        return new CrashDiagnosis("turned-off-dependency", CrashCategory.Mods, one ? $"{names[0]} is turned off" : "Some required mods are turned off",
            $"A mod in this instance needs {Names(names)} to work. {(one ? "It's" : "They're")} installed, but turned off.", fix, evidence);
    }

    private static CrashFix EnableMods(IReadOnlyList<ModJar> jars)
    {
        var list = jars.DistinctBy(j => j.FilePath).ToList();
        var names = Names(list.Select(j => j.DisplayName));
        return new CrashFix(CrashFixKind.EnableMods, list.Count == 1 ? $"Turn on {list[0].DisplayName}" : $"Turn on {list.Count} mods",
            $"{names} {(list.Count == 1 ? "is" : "are")} installed but turned off. Modal will turn {(list.Count == 1 ? "it" : "them")} back on; nothing is downloaded.",
            list.Select(j => j.FilePath).ToList());
    }

    private static CrashFix UpdateMods(IEnumerable<ModJar?> jars)
    {
        var list = jars.OfType<ModJar>().DistinctBy(j => j.FilePath).ToList();
        if (list.Count == 0) return CrashFix.None;
        var names = Names(list.Select(j => j.DisplayName));
        return new CrashFix(CrashFixKind.UpdateMods, list.Count == 1 ? $"Update {list[0].DisplayName}" : $"Update {list.Count} mods",
            $"Modal will replace {names} with the newest version made for this instance.", list.Select(j => j.FilePath).ToList());
    }

    private static CrashFix UpdateLoader(Context c)
    {
        var loader = LoaderInfo.DisplayName(c.Loader);
        return new CrashFix(CrashFixKind.UpdateLoader, $"Update {loader}",
            $"Modal will switch this instance to the newest {loader} for Minecraft {c.Input.Instance.Config.GameVersion} and install it on the next launch.",
            Array.Empty<string>());
    }

    private static CrashFix ResetConfigFiles(IEnumerable<string> paths)
    {
        var list = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) return CrashFix.None;
        return new CrashFix(CrashFixKind.ResetConfigFiles, list.Count == 1 ? "Reset that setting file" : "Reset those setting files",
            $"Modal will set {Names(list.Select(Path.GetFileName).OfType<string>())} aside (renamed to .broken, so nothing is lost); the mod makes a fresh one with its defaults.",
            list);
    }

    private static CrashFix DisableShaders() => new(CrashFixKind.DisableShaders, "Turn off shaders",
        "Modal will switch the shader pack off. The pack stays installed: turn it back on in the game's video settings.", Array.Empty<string>());

    private static CrashFix DriverUpdate() => new(CrashFixKind.OpenUri, "Check for driver updates",
        "Opens Windows Update, where optional updates include graphics drivers. Your graphics card maker's app (NVIDIA, AMD or Intel) has the newest ones.",
        new[] { "ms-settings:windowsupdate-optionalupdates" });

    private static string Names(IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count switch
        {
            0 => "",
            1 => list[0],
            2 => $"{list[0]} and {list[1]}",
            _ => string.Join(", ", list.Take(list.Count - 1)) + " and " + list[^1],
        };
    }

    private static string ModName(Context c, string id, string? fallback = null) =>
        c.Mods.ById(id)?.DisplayName ?? fallback ?? KnownNames.GetValueOrDefault(id) ?? id;

    /// <summary>Names of mods that are often missing, for when they aren't installed (so there's no jar to read).</summary>
    private static readonly Dictionary<string, string> KnownNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fabric-api"] = "Fabric API", ["fabric"] = "Fabric API", ["cloth-config"] = "Cloth Config", ["cloth-config2"] = "Cloth Config",
        ["architectury"] = "Architectury API", ["fabric-language-kotlin"] = "Fabric Language Kotlin", ["modmenu"] = "Mod Menu",
        ["yet_another_config_lib_v3"] = "YetAnotherConfigLib", ["yacl"] = "YetAnotherConfigLib", ["geckolib"] = "GeckoLib",
        ["owo"] = "oωo", ["forgeconfigapiport"] = "Forge Config API Port", ["puzzleslib"] = "Puzzles Lib", ["balm"] = "Balm",
        ["collective"] = "Collective", ["kotlinforforge"] = "Kotlin for Forge", ["curios"] = "Curios API", ["trinkets"] = "Trinkets",
        ["sodium"] = "Sodium", ["iris"] = "Iris Shaders", ["indium"] = "Indium", ["creativecore"] = "CreativeCore", ["moonlight"] = "Moonlight Lib",
        ["resourcefullib"] = "Resourceful Lib", ["bookshelf"] = "Bookshelf", ["libz"] = "LibZ", ["lithostitched"] = "Lithostitched",
        ["playeranimator"] = "playerAnimator", ["cardinal-components"] = "Cardinal Components API", ["placeholder-api"] = "Text Placeholder API",
        ["midnightlib"] = "MidnightLib", ["ferritecore"] = "FerriteCore", ["supermartijn642configlib"] = "SuperMartijn642's Config Library",
        ["supermartijn642corelib"] = "SuperMartijn642's Core Lib", ["fzzy_config"] = "Fzzy Config", ["terrablender"] = "TerraBlender",
    };

    /// <summary>The Modrinth projects to try for a mod id (its slug is usually the id, but not always).</summary>
    public static IEnumerable<string> ModrinthSlugs(string id)
    {
        id = id.Trim().ToLowerInvariant();
        if (SlugsById.TryGetValue(id, out var known)) yield return known;
        yield return id;
        if (id.Contains('_')) yield return id.Replace('_', '-');
    }

    private static readonly Dictionary<string, string> SlugsById = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fabric"] = "fabric-api", ["fabric-api-base"] = "fabric-api", ["cloth-config2"] = "cloth-config", ["cloth_config"] = "cloth-config",
        ["architectury"] = "architectury-api", ["yet_another_config_lib_v3"] = "yacl", ["yet-another-config-lib"] = "yacl",
        ["owo"] = "owo-lib", ["forgeconfigapiport"] = "forge-config-api-port", ["puzzleslib"] = "puzzles-lib",
        ["kotlinforforge"] = "kotlin-for-forge", ["bookshelf"] = "bookshelf-lib", ["cardinal-components"] = "cardinal-components-api",
        ["resourcefullib"] = "resourceful-lib", ["supermartijn642configlib"] = "supermartijn642s-config-library",
        ["supermartijn642corelib"] = "supermartijn642s-core-lib", ["fzzy_config"] = "fzzy-config", ["iris"] = "iris",
        ["porting_lib"] = "porting-lib", ["reach-entity-attributes"] = "reach-entity-attributes", ["lithostitched"] = "lithostitched",
        ["balm-fabric"] = "balm", ["balm-forge"] = "balm", ["balm-neoforge"] = "balm", ["collective"] = "collective",
        ["creativecore"] = "creativecore", ["moonlight"] = "moonlight", ["geckolib"] = "geckolib", ["geckolib3"] = "geckolib",
    };

    /// <summary>Library mods, by the package their code lives in, with the loaders that id is for (null: all).</summary>
    private static readonly (string Package, string Id, string Name, LoaderType[]? Loaders)[] LibraryPackages =
    {
        ("net/fabricmc/fabric/", "fabric-api", "Fabric API", new[] { LoaderType.Fabric, LoaderType.Quilt }),
        ("kotlin/", "fabric-language-kotlin", "Fabric Language Kotlin", new[] { LoaderType.Fabric, LoaderType.Quilt }),
        ("kotlin/", "kotlin-for-forge", "Kotlin for Forge", new[] { LoaderType.Forge, LoaderType.NeoForge }),
        ("dev/architectury/", "architectury-api", "Architectury API", null),
        ("me/shedaniel/clothconfig", "cloth-config", "Cloth Config", null),
        ("me/shedaniel/autoconfig", "cloth-config", "Cloth Config", null),
        ("software/bernie/geckolib", "geckolib", "GeckoLib", null),
        ("dev/isxander/yacl", "yacl", "YetAnotherConfigLib", null),
        ("com/terraformersmc/modmenu", "modmenu", "Mod Menu", new[] { LoaderType.Fabric, LoaderType.Quilt }),
        ("io/wispforest/owo", "owo-lib", "oωo", null),
        ("fuzs/forgeconfigapiport", "forge-config-api-port", "Forge Config API Port", null),
        ("fuzs/puzzleslib", "puzzles-lib", "Puzzles Lib", null),
        ("net/blay09/mods/balm", "balm", "Balm", null),
        ("com/natamus/collective", "collective", "Collective", null),
        ("top/theillusivec4/curios", "curios", "Curios API", null),
        ("dev/emi/trinkets", "trinkets", "Trinkets", null),
        ("team/creative/creativecore", "creativecore", "CreativeCore", null),
        ("net/mehvahdjukaar/moonlight", "moonlight", "Moonlight Lib", null),
        ("com/teamresourceful/resourcefullib", "resourceful-lib", "Resourceful Lib", null),
        ("net/darkhax/bookshelf", "bookshelf-lib", "Bookshelf", null),
        ("dev/kosmx/playerAnim", "playeranimator", "playerAnimator", null),
        ("eu/midnightdust/lib", "midnightlib", "MidnightLib", null),
        ("org/ladysnake/cca", "cardinal-components-api", "Cardinal Components API", null),
        ("dev/onyxstudios/cca", "cardinal-components-api", "Cardinal Components API", null),
        ("eu/pb4/placeholders", "placeholder-api", "Text Placeholder API", null),
        ("com/supermartijn642/configlib", "supermartijn642s-config-library", "SuperMartijn642's Config Library", null),
        ("com/supermartijn642/core", "supermartijn642s-core-lib", "SuperMartijn642's Core Lib", null),
        ("me/fzzyhmstrs/fzzy_config", "fzzy-config", "Fzzy Config", null),
        ("terrablender/", "terrablender", "TerraBlender", null),
        ("com/github/alexthe666/citadel", "citadel", "Citadel", null),
        ("io/github/fabricators_of_create/porting_lib", "porting-lib", "Porting Lib", null),
        ("com/jamieswhiteshirt/reachentityattributes", "reach-entity-attributes", "Reach Entity Attributes", null),
    };

    // ------------------------------------------------------------ the rules

    private static readonly Func<Context, CrashDiagnosis?>[] Rules =
    {
        // The sandbox couldn't start the game: only when its helper said so itself (a line with the launch's secret tag)
        // and exited with its own code. The game's output and files can't be trusted with this, as the fix turns the
        // sandbox off: a mod could otherwise fake the failure to get out. Only the helper's "can't run on this computer"
        // offers that; the game's own files (which a mod could break on purpose) are repaired by the helper, or reset.
        c => c.Input.SandboxError is { Length: > 0 } && c.Input.ExitCode == Launch.GameSandbox.SandboxBusyExitCode
            ? new CrashDiagnosis("sandbox-busy", CrashCategory.System, "Another game is in the sandbox",
                "Another game is still running in Modal's sandbox (perhaps one started before Modal was closed or updated), "
                + "and only one runs in it at a time. Close that game, then start this one again.",
                CrashFix.None, null)
            : null,
        // Every sandboxed game shares one sandbox on Windows: what the last one was allowed to reach has to be taken back
        // first. Turning the sandbox off isn't offered (it isn't broken), and the game didn't start.
        c => c.Input.SandboxError is { Length: > 0 } why && c.Input.ExitCode == Launch.GameSandbox.AccessNotRevokedExitCode
            ? new CrashDiagnosis("sandbox-access", CrashCategory.System, "The sandbox couldn't tidy up after the last game",
                "Before a sandboxed game starts, Modal takes back what the last one was allowed to reach, and this time Windows "
                + $"refused: {(why.Length > 300 ? why[..300] + "…" : why)}. So this game didn't start. Restart your computer, then try again.",
                CrashFix.None, null)
            : null,
        // Something on this computer the game could reach, or a game could have set up to look like that: the way out
        // isn't turning the sandbox off, so it isn't offered.
        c => c.Input.SandboxError is { Length: > 0 } why && c.Input.ExitCode == Launch.GameSandbox.SandboxRefusedExitCode
            ? new CrashDiagnosis("sandbox-refused", CrashCategory.System, "The sandbox didn't start the game",
                $"The sandbox declined to start the game because of something on this computer the game could have used to get out: {(why.Length > 400 ? why[..400] + "…" : why)}",
                CrashFix.None, null)
            : null,
        c => c.Input.SandboxError is { Length: > 0 } why && c.Input.ExitCode == Launch.GameSandbox.LaunchFilesFailedExitCode
            ? new CrashDiagnosis("sandbox-files", CrashCategory.System, "The sandbox couldn't prepare this instance",
                $"The files this instance's game keeps in the sandbox couldn't be prepared: {(why.Length > 300 ? why[..300] + "…" : why)}",
                new CrashFix(CrashFixKind.ResetSandboxHome, "Reset its sandbox files",
                    "Deletes the settings and caches mods keep outside the instance folder for this instance (its worlds, mods and configs stay).",
                    Array.Empty<string>()),
                null)
            : null,
        c => c.Input.SandboxError is { Length: > 0 } why && c.Input.ExitCode == Launch.GameSandbox.SandboxFailedExitCode
            ? new CrashDiagnosis("sandbox-failed", CrashCategory.System, "The sandbox couldn't start the game",
                $"Modal's sandbox couldn't be set up on this computer, so the game didn't start: {(why.Length > 300 ? why[..300] + "…" : why)}",
                new CrashFix(CrashFixKind.TurnOffSandbox, "Turn off the sandbox for this instance",
                    "This instance's game will start without the sandbox. Your other instances stay sandboxed, and you can turn it back on in this instance's settings.", Array.Empty<string>()),
                null)
            : null,

        // ---------------- Java and its arguments (the game didn't even start)

        // Java 8 told to use options it doesn't know (modern Minecraft with old Java).
        c => c.Match(@"Unrecognized option: --add-(?:opens|exports)") is { Success: true } m
            ? new CrashDiagnosis("java-too-old-options", CrashCategory.Java, "This Java is too old for this Minecraft",
                "Minecraft was started with Java 8 or older, which doesn't understand the options newer versions need, so Java stopped right away.",
                c.Input.CustomJavaPath is { Length: > 0 } ? UseBundledJava() : ResetJvmArguments(c), c.Line(m))
            : null,

        // A class built for newer Java: the game's own (wrong Java) or a mod's.
        c =>
        {
            var m = c.Match(@"UnsupportedClassVersionError: ([\w/$.]+) has been compiled by a more recent version of the Java Runtime \(class file version (\d+)(?:\.\d+)?\), this version of the Java Runtime only recognizes class file versions up to (\d+)");
            if (!m.Success) m = c.Match(@"UnsupportedClassVersionError: ([\w/$.]+) : Unsupported major\.minor version (\d+)");
            if (!m.Success) return null;
            var needed = int.Parse(m.Groups[2].Value) - 44;
            var className = m.Groups[1].Value.Replace('/', '.');
            var mod = c.Mods.ByClass(className);
            if (mod is not null && c.Input.CustomJavaPath is not { Length: > 0 })
                return new CrashDiagnosis("mod-needs-newer-java", CrashCategory.Mods, $"{mod.DisplayName} needs Java {needed}",
                    $"{mod.DisplayName} was built for Java {needed}, newer than the Java this Minecraft version runs on, so it can't load. It's most likely made for a newer Minecraft version.",
                    DisableMods(new[] { mod }), c.Line(m));
            return new CrashDiagnosis("java-too-old", CrashCategory.Java, $"Minecraft needs Java {needed}",
                $"The game was started with an older Java than it needs (Java {needed} or newer), so it couldn't load.",
                c.Input.CustomJavaPath is { Length: > 0 } ? UseBundledJava() : RepairJava(c), c.Line(m));
        },

        c => c.Match(@"Unrecognized VM option '([^']+)'") is { Success: true } m
            ? new CrashDiagnosis("bad-jvm-option", CrashCategory.Java, "Java didn't understand an argument",
                $"One of the Java arguments (\"{m.Groups[1].Value}\") isn't something this Java knows, so it refused to start the game. It's often a setting copied from a guide for a different Java.",
                ResetJvmArguments(c), c.Line(m))
            : null,

        c => c.Match(@"Invalid (?:maximum|initial) heap size|Initial heap size set to a larger value than the maximum heap size|Invalid thread stack size") is { Success: true } m
            ? new CrashDiagnosis("bad-memory-argument", CrashCategory.Java, "A Java memory argument is invalid",
                "The Java arguments set the game's memory in a way Java can't use (a typo, or a starting size bigger than the limit), so it didn't start.",
                ResetJvmArguments(c), c.Line(m))
            : null,

        c => c.Match(@"Unrecognized option: (\S+)") is { Success: true } m && !m.Groups[1].Value.StartsWith("--add-", StringComparison.Ordinal)
            ? new CrashDiagnosis("bad-jvm-argument", CrashCategory.Java, "Java didn't understand an argument",
                $"\"{m.Groups[1].Value}\" isn't an option Java knows, so it stopped before the game started.",
                ResetJvmArguments(c), c.Line(m))
            : null,

        c => c.Match(@"A JNI error has occurred, please check your installation") is { Success: true } m
            ? new CrashDiagnosis("jni-error", CrashCategory.Java, "Java couldn't load the game",
                "Java reported a JNI error, which almost always means the Java in use is a different version than this Minecraft needs.",
                c.Input.CustomJavaPath is { Length: > 0 } ? UseBundledJava() : RepairJava(c), c.Line(m))
            : null,

        // ---------------- memory

        c => c.Match(@"Could not reserve enough space for (?:\d+KB )?object heap|Could not allocate (?:the )?(?:metaspace|compressed class space)") is { Success: true } m
            ? new CrashDiagnosis("heap-too-big", CrashCategory.Memory, "Java couldn't get the memory it was given",
                $"The game is set to use {Gb(c.Input.MemoryMb)}, but Java couldn't set that much aside (the computer is short on free memory, or the Java in use is a 32-bit one).",
                c.Input.CustomJavaPath is { Length: > 0 } && c.Has(@"32-Bit") ? UseBundledJava() : LowerMemory(c), c.Line(m))
            : null,

        c => c.Match(@"There is insufficient memory for the Java Runtime Environment to continue|Native memory allocation \((?:malloc|mmap)\) failed|OutOfMemoryError: unable to create (?:new )?native thread") is { Success: true } m
            ? new CrashDiagnosis("native-memory", CrashCategory.Memory, "The computer ran out of memory",
                $"Java asked Windows for more memory and there was none left. That happens when the game is given more than the computer can spare ({Gb(c.Input.MemoryMb)} now) or other programs are using a lot.",
                LowerMemory(c), c.Line(m))
            : null,

        c => c.Match(@"Too small (?:maximum|initial) heap") is { Success: true } m
            ? new CrashDiagnosis("heap-too-small", CrashCategory.Memory, "The game was given too little memory",
                "The memory limit is so low Java can't even start Minecraft.", RaiseMemory(c), c.Line(m))
            : null,

        c => c.Match(@"OutOfMemoryError: Metaspace") is { Success: true } m
            ? new CrashDiagnosis("metaspace", CrashCategory.Memory, "Minecraft ran out of room for code",
                "Java ran out of the memory it keeps for loaded code. Big modpacks need a lot of it; a Java argument may be capping it.",
                c.Has(@"MaxMetaspaceSize", c.Input.JvmArguments ?? "") ? ResetJvmArguments(c) : RaiseMemory(c), c.Line(m))
            : null,

        c => c.Match(@"OutOfMemoryError: Direct buffer memory") is { Success: true } m
            ? new CrashDiagnosis("direct-memory", CrashCategory.Memory, "Minecraft ran out of graphics buffer memory",
                "The game ran out of the memory it uses to pass data to the graphics card. More memory overall gives it more room.",
                RaiseMemory(c), c.Line(m))
            : null,

        c => c.Match(@"OutOfMemoryError(?:: (?:Java heap space|GC overhead limit exceeded|Requested array size exceeds VM limit))?") is { Success: true } m
             && !c.Has(@"OutOfMemoryError: (?:Metaspace|Direct buffer|unable to create)")
            ? new CrashDiagnosis("out-of-memory", CrashCategory.Memory, "Minecraft ran out of memory",
                $"The game used all the memory it was allowed ({Gb(c.Input.MemoryMb)}) and couldn't go on. Mods, shaders and high render distances all need more.",
                RaiseMemory(c), c.Line(m))
            : null,

        // ---------------- the game's own files

        c => c.Match(@"(?:Could not find or load main class|ClassNotFoundException:) (net\.minecraft\.client\.main\.Main|net\.minecraft\.launchwrapper\.Launch|net\.fabricmc\.loader\.impl\.launch\.knot\.KnotClient|org\.quiltmc\.loader\.impl\.launch\.knot\.KnotClient|cpw\.mods\.bootstraplauncher\.BootstrapLauncher|net\.minecraftforge\.bootstrap\.ForgeBootstrap|net\.neoforged\.fml\.startup\.Client)") is { Success: true } m
            ? new CrashDiagnosis("main-class-missing", CrashCategory.GameFiles, "Minecraft's files are incomplete",
                "Java couldn't find the game's starting point. A game or loader file is missing or was only partly downloaded.",
                RepairGameFiles(), c.Line(m))
            : null,

        c => c.Match(@"Could not find or load main class (\S+)") is { Success: true } m
            ? new CrashDiagnosis("stray-argument", CrashCategory.Java, "Java got a broken argument",
                $"Java took \"{m.Groups[1].Value}\" for the program to run. That happens when a Java argument has a typo, like a missing dash or a space in the wrong place.",
                c.Input.JvmArguments is { Length: > 0 } ? ResetJvmArguments(c) : RepairGameFiles(), c.Line(m))
            : null,

        // A damaged jar: a library (download again) or a mod (turn it off).
        c =>
        {
            var m = c.Match(@"(?:ZipException|ZipError|zip END header not found|invalid LOC header|invalid CEN header|error in opening zip file|Not a valid zip|Truncated (?:ZIP|jar) file|java\.util\.zip\.DataFormatException)[^\n]*");
            if (!m.Success) return null;
            var near = c.Text.Substring(Math.Max(0, m.Index - 1500), Math.Min(c.Text.Length - Math.Max(0, m.Index - 1500), 3000));
            var lib = c.Match(@"((?:[A-Za-z]:)?[^\s""'<>|]*[\\/]libraries[\\/][^\s""'<>|:]+\.jar)", near);
            if (lib.Success)
                return new CrashDiagnosis("corrupt-library", CrashCategory.GameFiles, "A game library is damaged",
                    $"{Path.GetFileName(lib.Groups[1].Value)} is damaged (probably a download that was cut off), so Java couldn't read it.",
                    new CrashFix(CrashFixKind.DeleteAndRepair, "Download it again", "Modal will delete the damaged file and download it again on the next launch.",
                        new[] { lib.Groups[1].Value }), c.Line(m));
            var modFile = c.Match(@"([^\s""'<>|\\/()\[\]{}:]+\.jar)", near);
            if (modFile.Success && c.Mods.ByFile(modFile.Groups[1].Value) is { } jar)
                return new CrashDiagnosis("corrupt-mod", CrashCategory.Mods, $"{jar.DisplayName}'s file is damaged",
                    $"{jar.FileName} can't be opened: it's damaged or isn't a mod at all, so the loader stopped.",
                    DisableMods(new[] { jar }), c.Line(m));
            return null;
        },

        c => c.Match(@"UnsatisfiedLinkError[^\n]*|Failed to locate library: (?:lwjgl|glfw|openal|jemalloc)[^\n]*|no lwjgl\d* in java\.library\.path|Can't load (?:IA )?(?:32|64)-bit \.dll on a (?:AMD )?(?:64|32)-bit platform") is { Success: true } m
            ? new CrashDiagnosis("natives", CrashCategory.GameFiles, "The game's native files couldn't load",
                "Minecraft couldn't load its native files (the parts that talk to the graphics card, sound and input). They're missing, damaged or the wrong kind for this computer.",
                RepairGameFiles() with { Kind = CrashFixKind.DeleteAndRepair, Targets = new[] { "<natives>" } }, c.Line(m))
            : null,

        c => c.Match(@"NoClassDefFoundError: org/lwjgl|ClassNotFoundException: org\.lwjgl|ClassNotFoundException: net\.fabricmc\.loader|ClassNotFoundException: com\.mojang\.(?:authlib|blaze3d|logging)|NoClassDefFoundError: com/mojang/(?:authlib|blaze3d)") is { Success: true } m
            ? new CrashDiagnosis("library-missing", CrashCategory.GameFiles, "A game library is missing",
                "One of the libraries Minecraft is built on couldn't be found. It's missing or was only partly downloaded.",
                RepairGameFiles(), c.Line(m))
            : null,

        // ---------------- graphics

        c => c.Match(@"WGL: The driver does not appear to support OpenGL|GLFW error 6554[23]|Pixel format not accelerated|OpenGL (?:3\.2|4\.\d) (?:is )?(?:not supported|required)|No OpenGL context found in the current thread|Could not create (?:the )?(?:OpenGL )?context") is { Success: true } m
            ? new CrashDiagnosis("no-opengl", CrashCategory.Graphics, "The graphics driver can't run Minecraft",
                "Minecraft needs OpenGL from the graphics driver, and the driver didn't provide it. The driver is missing or out of date, or the game is running on the wrong graphics card.",
                DriverUpdate(), c.Line(m))
            : null,

        c => c.Match(@"(?:Sodium|Embeddium|Rubidium)[^\n]*(?:incompatible|unsupported|not compatible)[^\n]*driver|IncompatibleDriverException|graphics driver[^\n]*(?:is|are) (?:known to be )?(?:incompatible|unsupported|broken)") is { Success: true } m
            ? new CrashDiagnosis("driver-blocked", CrashCategory.Graphics, "Your graphics driver is too old for a mod",
                "A rendering mod found a graphics driver version known to crash or draw things wrong, and stopped the game to be safe. A driver update fixes it.",
                DriverUpdate(), c.Line(m))
            : null,

        c => c.Match(@"GL_OUT_OF_MEMORY|Out of video memory|not enough (?:GPU|video) memory|OpenGL error 1285") is { Success: true } m
            ? new CrashDiagnosis("vram", CrashCategory.Graphics, "The graphics card ran out of memory",
                "The graphics card's own memory filled up. High render distances, big resource packs and shaders all use it.",
                new CrashFix(CrashFixKind.LowerGraphics, "Lower the graphics load", "Modal will lower the render distance to 8 chunks and turn off shaders.", Array.Empty<string>()),
                c.Line(m))
            : null,

        c => c.Match(@"(?:Failed to (?:load|compile|link) (?:the )?shader ?pack|ShaderCompileException|Shader compilation failed|Error compiling (?:shader|program)|Iris[^\n]*(?:failed|error)[^\n]*shader|Oculus[^\n]*(?:failed|error)[^\n]*shader)[^\n]*") is { Success: true } m && c.HasShaderMod
            ? new CrashDiagnosis("shader-pack", CrashCategory.Graphics, "The shader pack crashed the game",
                "The shader pack in use couldn't be compiled by the graphics driver (or isn't made for this version of Iris / OptiFine).",
                DisableShaders(), c.Line(m))
            : null,

        // Native crash in the graphics driver.
        c =>
        {
            var source = (c.Input.JvmCrashLog ?? "") + "\n" + c.Text;
            var m = c.Match(@"(?:Problematic frame:|C\s+\[)[^\n]*?\b(atio6axx|atioglxx|amdxc64|nvoglv64|nvoglv32|ig\d+icd\d+|igxelpicd64|ig75icd64|ig9icd64|ig7icd64|ig8icd64|libGL|OPENGL32)\.dll", source);
            if (!m.Success) return null;
            var vendor = m.Groups[1].Value.ToLowerInvariant() switch
            {
                var d when d.StartsWith("ati", StringComparison.Ordinal) || d.StartsWith("amd", StringComparison.Ordinal) => "AMD",
                var d when d.StartsWith("nv", StringComparison.Ordinal) => "NVIDIA",
                var d when d.StartsWith("ig", StringComparison.Ordinal) => "Intel",
                _ => "graphics",
            };
            return new CrashDiagnosis("driver-crash", CrashCategory.Graphics, $"The {vendor} graphics driver crashed",
                c.ShadersOn
                    ? $"The game crashed inside the {vendor} graphics driver while shaders were on. Shader packs push drivers hardest; turning the pack off usually stops it."
                    : $"The game crashed inside the {vendor} graphics driver, not in Minecraft itself. Newer drivers fix most of these.",
                c.ShadersOn ? DisableShaders() : DriverUpdate(), c.Line(m, source));
        },

        // OptiFine next to Sodium / without OptiFabric.
        c =>
        {
            var optifine = c.Mods.Enabled.FirstOrDefault(j => j.FileName.Contains("optifine", StringComparison.OrdinalIgnoreCase) && !j.Ids.Contains("optifabric"));
            if (optifine is null) return null;
            var sodium = c.Mods.Enabled.FirstOrDefault(j => j.Ids.Overlaps(new[] { "sodium", "embeddium", "rubidium", "iris" }));
            if (sodium is not null)
                return new CrashDiagnosis("optifine-sodium", CrashCategory.Mods, $"OptiFine can't run with {sodium.DisplayName}",
                    $"OptiFine and {sodium.DisplayName} both rewrite how the game draws, so they can't be installed together. {sodium.DisplayName} (with Iris for shaders) does what OptiFine does.",
                    DisableMods(new[] { optifine }));
            if (c.Loader is LoaderType.Fabric or LoaderType.Quilt && !c.Mods.Enabled.Any(j => j.Ids.Contains("optifabric")))
                return new CrashDiagnosis("optifine-fabric", CrashCategory.Mods, "OptiFine isn't a Fabric mod",
                    "OptiFine can't load on Fabric by itself. Sodium and Iris are the Fabric way to get its speed and shaders.",
                    DisableMods(new[] { optifine }));
            return null;
        },

        // ---------------- mods: what the loader says before the game starts

        // Fabric / Quilt: a required mod is missing.
        c =>
        {
            var missing = new List<(string Id, string? Name)>();
            Match? first = null;
            foreach (Match m in c.Matches(@"requires (?:any version|version [^\n]*?|[^\n]*?) of (?:mod )?'?([^'\n(]+?)'? \(([a-z0-9_\-.]+)\), which is missing"))
            {
                first ??= m;
                missing.Add((m.Groups[2].Value, m.Groups[1].Value.Trim()));
            }
            foreach (Match m in c.Matches(@"^\s*-\s*Install (?:mod )?'?([a-z0-9_\-.]+)'?(?: \(([^)]+)\))?, (?:any version|version)"))
            {
                first ??= m;
                missing.Add((m.Groups[1].Value, null));
            }
            foreach (Match m in c.Matches(@"Mod '([^']+)' \(([^)]+)\) [^\n]*?requires [^\n]*?'([^']+)' \(([a-z0-9_\-.]+)\)[^\n]*?(?:is missing|which is missing|not installed)"))
            {
                first ??= m;
                missing.Add((m.Groups[4].Value, m.Groups[3].Value));
            }
            // Fabric Loader 0.17 and later name the missing mod by its id alone: "Mod 'Almanac' (almanac) 1.26.10.2 requires
            // any version of fabric-api, which is missing!" (and, in the resolver's lines, "{depends fabric-api @ [*]}").
            foreach (Match m in c.Matches(@"requires (?:any version|version [^\n]*?|[^\n]*?) of ([a-z0-9_\-.]+), which is missing"))
            {
                first ??= m;
                missing.Add((m.Groups[1].Value, null));
            }
            foreach (Match m in c.Matches(@"HARD_DEP(?:_NO_CANDIDATE)? \S+ \S+ \{depends ([a-z0-9_\-.]+) @"))
            {
                first ??= m;
                missing.Add((m.Groups[1].Value, null));
            }
            if (first is null) return null;
            // The game, Java and the loader are "requirements" too, but never missing mods to install.
            missing = missing.Where(x => x.Id is not ("minecraft" or "java" or "fabricloader" or "quilt_loader" or "fabric-loader")).ToList();
            if (missing.Count == 0) return null;
            missing = missing.Select(x => (x.Id, (string?)(x.Name ?? ModName(c, x.Id)))).DistinctBy(x => x.Id, StringComparer.OrdinalIgnoreCase).ToList();
            var fix = InstallMods(c, missing);
            if (fix.Kind == CrashFixKind.None) return null;
            if (fix.Kind == CrashFixKind.EnableMods) return TurnedOff(c, fix, c.Line(first));
            var names = Names(missing.Select(x => x.Name ?? x.Id));
            return new CrashDiagnosis("missing-dependency", CrashCategory.Mods, missing.Count == 1 ? $"{names} is missing" : "Some required mods are missing",
                $"A mod in this instance needs {names} to work, and it isn't installed.", fix, c.Line(first));
        },

        // Fabric / Quilt: made for a different Minecraft version.
        c =>
        {
            var hits = c.Matches(@"Mod '([^']+)' \(([^)]+)\) [^\n]*?requires [^\n]*?of '?(?:Minecraft|minecraft)'? \(minecraft\)[^\n]*?(?:wrong version|but)").ToList();
            if (hits.Count == 0) hits = c.Matches(@"Remove mod '([^']+)' \(([^)]+)\)[^\n]*\n?[^\n]*minecraft").ToList();
            if (hits.Count == 0) return null;
            var jars = hits.Select(h => c.Mods.ById(h.Groups[2].Value)).ToList();
            var names = Names(hits.Select(h => h.Groups[1].Value).Distinct());
            return new CrashDiagnosis("wrong-minecraft-version", CrashCategory.Mods, hits.Count == 1 ? $"{names} is for another Minecraft version" : "Some mods are for another Minecraft version",
                $"{names} {(hits.Count == 1 ? "is" : "are")} made for a different Minecraft version than {c.Input.Instance.Config.GameVersion}, so the loader won't start the game with {(hits.Count == 1 ? "it" : "them")}.",
                DisableMods(jars), c.Line(hits[0]));
        },

        // Fabric / Quilt: needs a newer loader.
        c => c.Match(@"requires [^\n]*?of '?(?:Fabric Loader|Quilt Loader|fabricloader|quilt_loader)'? \((?:fabricloader|quilt_loader)\)[^\n]*?(?:wrong version|but)|requires (?:version )?[^\n]*?(?:fabricloader|quilt_loader) [^\n]*?(?:or later|>=)") is { Success: true } m
            ? new CrashDiagnosis("loader-too-old", CrashCategory.Mods, $"A mod needs a newer {LoaderInfo.DisplayName(c.Loader)}",
                $"A mod in this instance was made for a newer version of the {LoaderInfo.DisplayName(c.Loader)} loader than the one installed.",
                UpdateLoader(c), c.Line(m))
            : null,

        // Fabric / Quilt: a dependency is there but the wrong version.
        c =>
        {
            var m = c.Match(@"Mod '([^']+)' \(([^)]+)\) [^\n]*?requires (?:version )?([^\n]*?) of (?:mod )?'([^']+)' \(([a-z0-9_\-.]+)\), but only the wrong version is present");
            if (!m.Success) return null;
            var dependency = c.Mods.ById(m.Groups[5].Value);
            var requirer = c.Mods.ById(m.Groups[2].Value);
            var fix = dependency is not null ? UpdateMods(new[] { dependency }) : DisableMods(new[] { requirer });
            return new CrashDiagnosis("dependency-wrong-version", CrashCategory.Mods, $"{m.Groups[1].Value} needs a different {m.Groups[4].Value}",
                $"{m.Groups[1].Value} needs {m.Groups[4].Value} {m.Groups[3].Value.Trim()}, but a different version is installed.",
                fix, c.Line(m));
        },

        // Fabric / Quilt: two mods that can't be together.
        c =>
        {
            var remove = c.Matches(@"-\s*Remove mod '([^']+)' \(([^)]+)\)").Where(h => !ModLocator.IsPlatformId(h.Groups[2].Value)).ToList();
            var breaks = c.Match(@"Mod '([^']+)' \(([^)]+)\) [^\n]*?is incompatible with [^\n]*?'([^']+)' \(([^)]+)\)");
            if (remove.Count == 0 && !breaks.Success) return null;
            var jars = remove.Count > 0 ? remove.Select(r => c.Mods.ById(r.Groups[2].Value)).ToList() : new List<ModJar?> { c.Mods.ById(breaks.Groups[4].Value) };
            var a = breaks.Success ? breaks.Groups[1].Value : remove[0].Groups[1].Value;
            var b = breaks.Success ? breaks.Groups[3].Value : "another mod";
            return new CrashDiagnosis("incompatible-mods", CrashCategory.Mods, $"{a} can't run with {b}",
                $"{a} and {b} are known not to work together, so the loader stopped. One of them has to go.",
                DisableMods(jars), c.Line(breaks.Success ? breaks : remove[0]));
        },

        // The same mod twice.
        c =>
        {
            var m = c.Match(@"(?:Found (?:\d+ )?duplicate mods?|Duplicate mods? found|Mod ID '?([a-z0-9_\-.]+)'? (?:is )?(?:provided|present) (?:by|in) multiple|Found duplicate mods:\s*\n?\s*Mod ID: '([^']+)')[^\n]*");
            var duplicates = c.Mods.Enabled.Where(j => j.MainId is not null).GroupBy(j => j.MainId!, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1).ToList();
            if (duplicates.Count == 0 || (!m.Success && !c.Has(@"duplicate", c.Input.CrashReport ?? ""))) return null;
            // Keep the newest file of each, turn off the rest.
            var extra = duplicates.SelectMany(g => g.OrderByDescending(j => File.GetLastWriteTimeUtc(j.FilePath)).Skip(1)).ToList();
            var names = Names(duplicates.Select(g => g.First().DisplayName));
            return new CrashDiagnosis("duplicate-mods", CrashCategory.Mods, $"{names} {(duplicates.Count == 1 ? "is" : "are")} installed twice",
                "The same mod is in the mods folder more than once (usually an old version left next to a new one), and the loader won't pick one itself.",
                DisableMods(extra) with { Summary = $"Modal will keep the newest copy and turn off the older {(extra.Count == 1 ? "one" : "ones")} ({Names(extra.Select(e => e.FileName))})." },
                m.Success ? c.Line(m) : null);
        },

        // Forge / NeoForge: missing or mismatched dependencies.
        c =>
        {
            var missing = new List<(string Id, string? Name)>();
            var wrong = new List<(string Id, string Requester)>();
            Match? first = null;
            foreach (Match m in c.Matches(@"Mod ID: '([^']+)', Requested by: '([^']+)', Expected range: '([^']*)', Actual version: '([^']*)'"))
            {
                first ??= m;
                if (m.Groups[4].Value.Contains("MISSING", StringComparison.OrdinalIgnoreCase)) missing.Add((m.Groups[1].Value, null));
                else wrong.Add((m.Groups[1].Value, m.Groups[2].Value));
            }
            foreach (Match m in c.Matches(@"Mod (\S+) requires (\S+) [^\n]*?\n?[^\n]*?(?:Currently, \2 is not installed|is not installed)"))
            {
                first ??= m;
                missing.Add((m.Groups[2].Value, null));
            }
            if (first is null) return null;
            missing = missing.DistinctBy(x => x.Id, StringComparer.OrdinalIgnoreCase).ToList();
            if (missing.Count > 0)
            {
                var install = InstallMods(c, missing.Select(x => (x.Id, (string?)ModName(c, x.Id))));
                if (install.Kind == CrashFixKind.EnableMods) return TurnedOff(c, install, c.Line(first));
                var names = Names(missing.Select(x => ModName(c, x.Id)));
                return new CrashDiagnosis("missing-dependency", CrashCategory.Mods, missing.Count == 1 ? $"{names} is missing" : "Some required mods are missing",
                    $"A mod in this instance needs {names} to work, and it isn't installed.",
                    install, c.Line(first));
            }
            var (id, requester) = wrong[0];
            if (id is "minecraft" or "forge" or "neoforge")
            {
                return id == "minecraft"
                    ? new CrashDiagnosis("wrong-minecraft-version", CrashCategory.Mods, $"{ModName(c, requester)} is for another Minecraft version",
                        $"{ModName(c, requester)} is made for a different Minecraft version than {c.Input.Instance.Config.GameVersion}.",
                        DisableMods(new[] { c.Mods.ById(requester) }), c.Line(first))
                    : new CrashDiagnosis("loader-too-old", CrashCategory.Mods, $"{ModName(c, requester)} needs a newer {LoaderInfo.DisplayName(c.Loader)}",
                        $"{ModName(c, requester)} was made for a newer {LoaderInfo.DisplayName(c.Loader)} than the one installed.", UpdateLoader(c), c.Line(first));
            }
            return new CrashDiagnosis("dependency-wrong-version", CrashCategory.Mods, $"{ModName(c, requester)} needs a different {ModName(c, id)}",
                $"{ModName(c, requester)} needs another version of {ModName(c, id)} than the one installed.",
                c.Mods.ById(id) is { } dep ? UpdateMods(new[] { dep }) : DisableMods(new[] { c.Mods.ById(requester) }), c.Line(first));
        },

        // A library mod that isn't installed, known by its code ("kotlin/...", "dev/architectury/...").
        c =>
        {
            var m = c.Match(@"(?:NoClassDefFoundError|ClassNotFoundException):? ([\w/.$]+)");
            if (!m.Success) return null;
            var cls = m.Groups[1].Value.Replace('.', '/');
            var library = LibraryPackages.FirstOrDefault(p => cls.StartsWith(p.Package, StringComparison.Ordinal)
                                                               && (p.Loaders is null || p.Loaders.Contains(c.Loader)));
            // Installed and on means the class is missing for another reason; installed but off is this.
            if (library.Package is null || c.Mods.Enabled.Any(j => j.Ids.Contains(library.Id))) return null;
            var fix = InstallMods(c, new[] { (library.Id, (string?)library.Name) });
            if (fix.Kind == CrashFixKind.EnableMods) return TurnedOff(c, fix, c.Line(m));
            return new CrashDiagnosis("missing-library", CrashCategory.Mods, $"{library.Name} is missing",
                $"A mod in this instance is built on {library.Name}, which isn't installed, so it couldn't find the code it needs.",
                fix, c.Line(m));
        },

        // Forge / NeoForge's early loading window, which some graphics drivers can't open.
        c => c.Loader is LoaderType.Forge or LoaderType.NeoForge
             && c.Match(@"(?:earlydisplay|EarlyDisplay|earlywindow|DisplayWindow|early loading (?:screen|window))[^\n]*(?:Exception|Error|failed|crash)|(?:Exception|Error)[^\n]*(?:earlydisplay|EarlyDisplay|DisplayWindow)") is { Success: true } m
            ? new CrashDiagnosis("early-window", CrashCategory.Graphics, $"{LoaderInfo.DisplayName(c.Loader)}'s loading screen crashed",
                $"{LoaderInfo.DisplayName(c.Loader)} opens its own loading window before the game, and this graphics driver couldn't draw it. The game runs fine without it.",
                new CrashFix(CrashFixKind.DisableEarlyWindow, "Turn off the early loading screen",
                    $"Modal will set earlyWindowControl to false in config/fml.toml, so {LoaderInfo.DisplayName(c.Loader)} shows its progress in the game window instead.",
                    Array.Empty<string>()), c.Line(m))
            : null,

        // A mod for the other loader.
        c =>
        {
            var wrongLoader = c.Mods.Enabled.Where(j => j.Loaders.Count > 0 && !j.Loaders.Contains(c.Loader)
                                                        && !(c.Loader == LoaderType.Quilt && j.Loaders.Contains(LoaderType.Fabric))).ToList();
            if (wrongLoader.Count == 0) return null;
            // Sinytra Connector loads Fabric mods on NeoForge / Forge.
            if (c.Loader is LoaderType.Forge or LoaderType.NeoForge && c.Mods.ById("connector") is not null
                && wrongLoader.All(j => j.Loaders.Contains(LoaderType.Fabric))) return null;
            var other = wrongLoader[0].Loaders.Select(LoaderInfo.DisplayName).First();
            var names = Names(wrongLoader.Select(j => j.DisplayName));
            return new CrashDiagnosis("wrong-loader", CrashCategory.Mods, wrongLoader.Count == 1 ? $"{names} is a {other} mod" : $"Some mods are for another loader",
                $"This instance runs {LoaderInfo.DisplayName(c.Loader)}, but {names} {(wrongLoader.Count == 1 ? "is" : "are")} made for {other}, which {LoaderInfo.DisplayName(c.Loader)} can't load.",
                DisableMods(wrongLoader));
        },

        // Fabric: a mod's startup code threw.
        c =>
        {
            var m = c.Match(@"Could not execute entrypoint stage '(\w+)' due to errors, provided by '([^']+)'");
            if (!m.Success || c.Mods.ById(m.Groups[2].Value) is not { } jar) return null;
            return new CrashDiagnosis("mod-startup", CrashCategory.Mods, $"{jar.DisplayName} crashed while starting",
                $"{jar.DisplayName} hit an error while setting itself up, which stopped the game. It may be outdated, or clash with another mod.",
                DisableMods(new[] { jar }), c.Line(m));
        },

        // Mixins: a mod couldn't patch the game.
        c =>
        {
            var m = c.Match(@"Mixin apply (?:for mod|failed for) ([a-z0-9_\-.]+)[^\n]*|Mixin \[([\w.\-]+\.json):[^\]]+\] from mod ([a-z0-9_\-.]+)[^\n]*|MixinApplyError[^\n]*?from mod ([a-z0-9_\-.]+)[^\n]*");
            ModJar? jar = null;
            if (m.Success) jar = c.Mods.ById(m.Groups[1].Value is { Length: > 0 } a ? a : m.Groups[3].Value is { Length: > 0 } b ? b : m.Groups[4].Value);
            if (jar is null)
            {
                m = c.Match(@"(?:Mixin(?:Apply|Transformer|Prepare)?Error|InvalidMixinException|InvalidInjectionException|Critical injection failure|Mixin transformation of [\w.$]+ failed|@Mixin target [\w.$/]+ was not found|Error loading (?:class|mixin config))[^\n]*?([\w.\-]+\.mixins?\.json|[\w.\-]+mixins[\w.\-]*\.json)[^\n]*");
                if (m.Success) jar = c.Mods.ByMixinConfig(m.Groups[1].Value);
            }
            if (jar is null || !m.Success) return null;
            return new CrashDiagnosis("mixin", CrashCategory.Mods, $"{jar.DisplayName} couldn't patch the game",
                $"{jar.DisplayName} changes Minecraft's code as it loads, and the code wasn't what it expected. It's usually made for a different version of the game, or another mod changed the same code first.",
                DisableMods(new[] { jar }), c.Line(m));
        },

        // Forge / NeoForge: a mod failed to load.
        c =>
        {
            var m = c.Match(@"(?:Mod (?:File|file): (?:[^\n]*[\\/])?([^\\/\n]+\.jar)[\s\S]{0,400}?Failure message:|File ([^\s\\/]+\.jar) is not a valid mod file|([^\s\\/]+\.jar) is missing (?:mods\.toml|neoforge\.mods\.toml)|Mod ([a-z0-9_\-]+) has failed to load correctly|\(([a-z0-9_\-]+)\) has failed to load correctly)");
            if (!m.Success) return null;
            var jar = c.Mods.ByFile(m.Groups[1].Value) ?? c.Mods.ByFile(m.Groups[2].Value) ?? c.Mods.ByFile(m.Groups[3].Value)
                      ?? c.Mods.ById(m.Groups[4].Value) ?? c.Mods.ById(m.Groups[5].Value);
            if (jar is null) return null;
            var invalid = m.Groups[2].Success || m.Groups[3].Success;
            return new CrashDiagnosis(invalid ? "invalid-mod-file" : "mod-failed", CrashCategory.Mods,
                invalid ? $"{jar.FileName} isn't a mod for {LoaderInfo.DisplayName(c.Loader)}" : $"{jar.DisplayName} failed to load",
                invalid
                    ? $"{jar.FileName} doesn't have what {LoaderInfo.DisplayName(c.Loader)} needs to load it: it's for another loader or isn't a mod."
                    : $"{LoaderInfo.DisplayName(c.Loader)} reported that {jar.DisplayName} broke while loading. It may be outdated or clash with another mod.",
                DisableMods(new[] { jar }), c.Line(m));
        },

        // ---------------- settings files

        c =>
        {
            var hits = c.Matches(@"(?:Failed to (?:load|read|parse)|Could not (?:load|read|parse)|Error (?:loading|reading|parsing)|ParsingException|JsonSyntaxException|MalformedJsonException|Invalid (?:config|configuration))[^\n]*?((?:config|defaultconfigs)[\\/][^\s:'""\]\)]+?\.(?:toml|json5?|properties|cfg|ya?ml|txt|snbt))")
                .Select(h => (Hit: h, Path: Path.Combine(c.Input.Instance.GameDirectory, h.Groups[1].Value.Replace('\\', '/'))))
                .Where(x => File.Exists(x.Path)).ToList();
            if (hits.Count == 0) return null;
            var names = Names(hits.Select(h => Path.GetFileName(h.Path)).Distinct());
            return new CrashDiagnosis("broken-config", CrashCategory.Settings, $"A mod's settings file is broken",
                $"{names} couldn't be read (it's damaged, or was edited into a shape the mod doesn't accept), and the mod stopped the game.",
                ResetConfigFiles(hits.Select(h => h.Path)), c.Line(hits[0].Hit));
        },

        c => c.Match(@"Failed to (?:load|read|parse) options|Exception (?:loading|reading) options|options\.txt[^\n]*(?:Exception|error)") is { Success: true } m
            ? new CrashDiagnosis("broken-options", CrashCategory.Settings, "Minecraft's settings file is broken",
                "options.txt, where Minecraft keeps its settings, couldn't be read.",
                new CrashFix(CrashFixKind.ResetOptions, "Reset game settings", "Modal will set options.txt aside (renamed to .broken) so the game starts with fresh settings. Worlds, mods and keybinds in mods' own files aren't touched.", Array.Empty<string>()),
                c.Line(m))
            : null,

        c => c.Match(@"Unable to fit: [^\n]*|Maybe try a lower? resolution resourcepack|Failed to (?:load|reload) (?:resource|texture) ?packs?|Couldn't load (?:resource|texture) ?pack|ResourcePackLoadingFailure|Failed to create (?:texture )?atlas") is { Success: true } m
            ? new CrashDiagnosis("resource-pack", CrashCategory.Settings, "A resource pack broke loading",
                c.Has(@"Unable to fit|lower resolution")
                    ? "The resource packs in use have textures too big for this graphics card to hold all at once."
                    : "A resource pack in use couldn't be loaded (it's damaged or made for another version).",
                new CrashFix(CrashFixKind.ResetResourcePacks, "Turn off resource packs", "Modal will switch off the resource packs you added (they stay installed: turn them back on in the game).", Array.Empty<string>()),
                c.Line(m))
            : null,

        // ---------------- worlds and the system

        c => c.Match(@"session\.lock[^\n]*|DirectoryLock\$LockException[^\n]*|The directory is already locked[^\n]*|already being used by another process[^\n]*session") is { Success: true } m
            ? new CrashDiagnosis("world-locked", CrashCategory.World, "The world is open somewhere else",
                "The world is already open in another copy of Minecraft (or one that hasn't fully closed). Close the other game and try again.",
                CrashFix.None, c.Line(m))
            : null,

        c => c.Match(@"There is not enough space on the disk|No space left on device|disk is full") is { Success: true } m
            ? new CrashDiagnosis("disk-full", CrashCategory.System, "The disk is full",
                "Minecraft couldn't write a file because the drive is out of space.",
                new CrashFix(CrashFixKind.OpenUri, "Free up space", "Opens Windows' storage settings, where Storage Sense can clear temporary files.", new[] { "ms-settings:storagesense" }),
                c.Line(m))
            : null,

        c => c.Match(@"AccessDeniedException: ([^\n]+)|(?:Access is denied|being used by another process)[^\n]*") is { Success: true } m && !c.Has(@"session\.lock")
            ? new CrashDiagnosis("access-denied", CrashCategory.System, "Minecraft wasn't allowed to use a file",
                "A file the game needs was locked by another program (often antivirus or a sync app like OneDrive) or is read-only.",
                new CrashFix(CrashFixKind.OpenFolder, "Open the game folder", "Opens the instance's folder to check the file.", new[] { c.Input.Instance.GameDirectory }),
                c.Line(m))
            : null,

        c => c.Match(@"(?:Exception (?:reading|loading|saving) (?:level|chunk|region)|Failed to (?:load|read) (?:level|chunk|region)|Couldn't load (?:level|chunk)|Chunk file at \[[^\]]+\] is (?:in the wrong location|corrupt)|Corrupted chunk|Description: (?:Exception in server tick loop|Loading NBT data))[^\n]*") is { Success: true } m
            ? new CrashDiagnosis("world-damaged", CrashCategory.World, "A world couldn't be loaded",
                "Part of the world couldn't be read, which can happen after a crash while saving or after removing a mod the world used. Backups (if you have one) are the safest way back.",
                new CrashFix(CrashFixKind.OpenFolder, "Open worlds folder", "Opens the saves folder, to back up or restore the world.", new[] { c.Input.Instance.SavesDirectory }),
                c.Line(m))
            : null,

        // ---------------- clues from the crash report and the stack trace

        // Java's own crash, inside Java.
        c => (c.Input.JvmCrashLog ?? "") is { Length: > 0 } jvm && c.Match(@"Problematic frame:\s*\n#\s*V\s+\[jvm\.dll", jvm) is { Success: true } m
            ? new CrashDiagnosis("jvm-crash", CrashCategory.Java, "Java itself crashed",
                "The crash happened inside Java, not the game or a mod. Java's files may be damaged.",
                RepairJava(c), c.Line(m, jvm))
            : null,

        c => c.Match(@"java\.lang\.StackOverflowError") is { Success: true } m
            ? c.Mods.FirstInStackTrace(c.Text[m.Index..Math.Min(c.Text.Length, m.Index + 20000)]) is { } jar
                ? new CrashDiagnosis("stack-overflow", CrashCategory.Mods, $"{jar.DisplayName} got stuck in a loop",
                    $"{jar.DisplayName} kept calling itself until Java ran out of room, often when two mods keep triggering each other.",
                    DisableMods(new[] { jar }), c.Line(m))
                : null
            : null,

        // The crash report names suspects.
        c =>
        {
            var report = c.Input.CrashReport ?? c.Text;
            var m = c.Match(@"Suspected Mods?:\s*([^\n]+)", report);
            if (!m.Success || m.Groups[1].Value.Trim().StartsWith("None", StringComparison.OrdinalIgnoreCase)) return null;
            // "Sodium (sodium), Iris (iris)" or "sodium, iris".
            var ids = Regex.Matches(m.Groups[1].Value, @"\(([a-z0-9_\-.]+)\)").Select(x => x.Groups[1].Value).ToList();
            if (ids.Count == 0) ids = m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries).ToList();
            var jar = ids.Where(id => !ModLocator.IsPlatformId(id)).Select(id => c.Mods.ById(id)).FirstOrDefault(j => j is not null);
            if (jar is null) return null;
            var description = c.Match(@"^Description: (.+)$", report);
            return new CrashDiagnosis("suspected-mod", CrashCategory.Mods, $"{jar.DisplayName} crashed the game",
                $"The crash report points to {jar.DisplayName}{(description.Success ? $" (while \"{description.Groups[1].Value.Trim()}\")" : "")}. It may be outdated, or clash with another mod.",
                DisableMods(new[] { jar }), c.Line(m, report));
        },

        // A mod calling something that isn't there: made for another version.
        c =>
        {
            var m = c.Match(@"(NoSuchMethodError|NoSuchFieldError|AbstractMethodError|IncompatibleClassChangeError|NoClassDefFoundError|ClassNotFoundException|ClassCastException)[^\n]*");
            if (!m.Success) return null;
            var trace = c.Text[m.Index..Math.Min(c.Text.Length, m.Index + 20000)];
            if (c.Mods.FirstInStackTrace(trace) is not { } jar) return null;
            return new CrashDiagnosis("outdated-mod", CrashCategory.Mods, $"{jar.DisplayName} doesn't fit this setup",
                $"{jar.DisplayName} tried to use part of the game or another mod that isn't there or has changed. It's most likely made for a different Minecraft version or needs an update.",
                jar.Record is not null ? UpdateMods(new[] { jar }) : DisableMods(new[] { jar }), c.Line(m));
        },

        c => c.Match(@"Description: Ticking (?:block )?entity|Description: Ticking player|Description: (?:Rendering|Ticking) (?:entity|screen|overlay|item|block entity)[^\n]*|Description: Unexpected error[^\n]*|Description: Exception (?:in|while)[^\n]*") is { Success: true } m
            ? c.Mods.FirstInStackTrace((c.Input.CrashReport ?? c.Text)) is { } jar
                ? new CrashDiagnosis("crash-in-mod", CrashCategory.Mods, $"{jar.DisplayName} crashed the game",
                    $"The game crashed ({m.Value["Description: ".Length..].Trim().ToLowerInvariant()}) inside {jar.DisplayName}'s code. It may be outdated, or clash with another mod.",
                    DisableMods(new[] { jar }), c.Line(m))
                : null
            : null,

        // Any other stack trace through a mod.
        c => c.Input.CrashReport is { Length: > 0 } report && c.Mods.FirstInStackTrace(report) is { } jar
            ? new CrashDiagnosis("crash-in-mod", CrashCategory.Mods, $"{jar.DisplayName} crashed the game",
                $"The crash happened inside {jar.DisplayName}'s code. It may be outdated, or clash with another mod.",
                DisableMods(new[] { jar }), c.Match(@"^Description: .+$", report) is { Success: true } d ? d.Value : null)
            : null,

        // ---------------- by exit code alone

        // Windows closed it for not responding.
        c => c.Input.ExitCode is -805306369 or 1073807364 && !c.Has(@"Exception|Error")
            ? new CrashDiagnosis("not-responding", CrashCategory.System, "Minecraft stopped responding",
                "Windows closed the game after it froze for a while. That often comes from running out of memory while loading big modpacks.",
                RaiseMemory(c))
            : null,

        c => c.Input.ExitCode is -1073741819 or -1073740791 or -1073740940 && !c.Has(@"Exception in thread")
            ? new CrashDiagnosis("native-crash", CrashCategory.Graphics, "The game crashed outside Minecraft's code",
                c.ShadersOn
                    ? "The game crashed in native code, most often the graphics driver, while shaders were on. Turning the shader pack off usually stops it."
                    : "The game crashed in native code: most often the graphics driver, sometimes a mod's native library. Updating the graphics driver fixes most of these.",
                c.ShadersOn ? DisableShaders() : DriverUpdate())
            : null,
    };
}
