using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Modal.Core;
using Modal.Core.Import;
using Modal.Core.Instances;
using Modal.Core.Launch;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Core.Util;

namespace Modal.Smoke;

/// <summary>
/// Importing instances from Prism Launcher: its settings files, where it keeps things, what each instance becomes in
/// Modal, and the copy, which leaves nothing behind when it doesn't get to the end and never changes Prism Launcher's
/// folder. On made-up folders in a temporary place.
/// </summary>
internal static class PrismSmoke
{
    private static int _failures;
    private static string _temp = "";

    public static int Run()
    {
        _failures = 0;
        _temp = Path.Combine(Path.GetTempPath(), "modal-prism-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_temp);
        try
        {
            Section("Settings files", SettingsFiles);
            Section("Where Prism Launcher keeps its data", UsualFolders);
            Section("Finding instances", Finding);
            Section("Folders picked by hand", Picked);
            Section("Groups", Groups);
            Section("What an instance is made of", Parts);
            Section("Names", Names);
            Section("Icons", Icons);
            Section("The copy", Copying);
            Section("Importing twice", Twice);
            Section("An empty instance", Empty);
            Section("Links", Links);
            Section("Cancelling", Cancelling);
            Section("A full disk", FullDisk);
            Section("While the game runs", WhileRunning);
            Section("Left half done", HalfDone);
            Section("Forge's names", ForgeNames);
        }
        finally
        {
            try
            {
                foreach (var link in _links) Unlink(link);
                Directory.Delete(_temp, recursive: true);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  (couldn't clean {_temp}: {ex.Message})");
            }
        }
        return _failures;
    }

    // ------------------------------------------------------------ made-up folders

    /// <summary>An empty data folder of Prism Launcher's, with the settings given.</summary>
    private static string Prism(string name, string settings = "")
    {
        var data = Path.Combine(_temp, name);
        Write(Path.Combine(data, "prismlauncher.cfg"), "[General]\nConfigVersion=1.3\n" + settings);
        return data;
    }

    private static string Pack(params (string Uid, string Version)[] parts) =>
        "{\"formatVersion\":1,\"components\":[" + string.Join(",", parts.Select(p => $"{{\"uid\":\"{p.Uid}\",\"version\":\"{p.Version}\"}}")) + "]}";

    private static readonly string Fabric = Pack(("org.lwjgl3", "3.3.3"), ("net.minecraft", "1.21.1"), ("net.fabricmc.intermediary", "1.21.1"), ("net.fabricmc.fabric-loader", "0.16.9"));

    /// <summary>An instance in a folder of instances, with a few files in its game folder.</summary>
    private static string Instance(string instances, string folder, string settings = "", string? pack = null, string game = "minecraft")
    {
        var dir = Path.Combine(instances, folder);
        Write(Path.Combine(dir, "instance.cfg"), "[General]\nConfigVersion=1.3\nInstanceType=OneSix\n" + (settings.Contains("name=") ? "" : $"name={folder}\n") + settings);
        Write(Path.Combine(dir, "mmc-pack.json"), pack ?? Fabric);
        if (game.Length > 0) Write(Path.Combine(dir, game, "options.txt"), "fov:0.5");
        return dir;
    }

    private static PrismInstance One(string instances, string folder, string settings = "", string? pack = null, string game = "minecraft") =>
        Read(Instance(instances, folder, settings, pack, game));

    private static PrismInstance Read(string directory) => PrismLauncher.Read(PrismLauncher.Open(directory)!).Instances.Single();

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static ModalPaths Home(string name)
    {
        var paths = new ModalPaths(Path.Combine(_temp, name));
        paths.EnsureCreated();
        return paths;
    }

    // ------------------------------------------------------------ links

    private static readonly List<string> _links = new();

    /// <summary>A link to a folder (a junction on Windows, which needs no rights of its own).</summary>
    private static void Link(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (OperatingSystem.IsWindows())
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using var p = Process.Start(psi)!;
            p.StandardOutput.ReadToEnd();
            p.WaitForExit();
        }
        else Directory.CreateSymbolicLink(link, target);
        if (!SafeFiles.IsLink(link)) throw new IOException($"couldn't make the link {link}");
        _links.Add(link);
    }

    private static void Unlink(string link)
    {
        if (SafeFiles.IsLink(link) && Directory.Exists(link)) Directory.Delete(link);
    }

    // ------------------------------------------------------------ reading

    private static void SettingsFiles()
    {
        var qt = QtSettings.Read(
            "[General]\r\nConfigVersion=1.3\r\nname=\"Pack; the \\\"second\\\", one\"\r\niconKey=plain ; a comment\r\n; a comment\r\n" +
            "notes=line one\\nline two\\ttab\r\nJvmArgs=-Xss4M\\x4e2d\\xe9\\101\r\nEnv=@Invalid()\r\nat=@@home\r\nbytes=@ByteArray(abc)\r\nspaced=\"  kept  \"\r\nlong=first \\\r\nsecond\r\n" +
            "token=secret\r\n[Other]\r\nname=not this one\r\n",
            "name", "iconKey", "notes", "JvmArgs", "Env", "at", "bytes", "spaced", "long", "missing");
        Check(qt["name"] == "Pack; the \"second\", one", "quotes, and a semicolon in them");
        Check(qt["iconKey"] == "plain", "a comment behind a value");
        Check(qt["notes"] == "line one\nline two\ttab", "a line break and a tab");
        Check(qt["JvmArgs"] == "-Xss4M中éA", "characters written as numbers");
        Check(!qt.ContainsKey("Env"), "a value that says it's nothing");
        Check(qt["at"] == "@home" && qt["bytes"] == "abc" && qt["spaced"] == "  kept  " && qt["long"] == "first second", "@, bytes, spaces in quotes, a line that goes on");
        Check(!qt.ContainsKey("missing") && !qt.ContainsKey("ConfigVersion"), "nothing for a setting that isn't there");
        Check(!qt.ContainsKey("token"), "a setting nobody asked for isn't kept");

        var older = QtSettings.Read("\uFEFFInstanceType=OneSix\nname=Pack \\#1 # a comment\nnotes=one\\ntwo\\\\three\nJvmArgs=\"-Da=b -Dc=d\"\n", "name", "notes", "JvmArgs");
        Check(older["name"] == "Pack #1" && older["notes"] == "one\ntwo\\three" && older["JvmArgs"] == "-Da=b -Dc=d", "the older kind of file, from MultiMC");
        var between = QtSettings.Read("[General]\nConfigVersion=1.1\nJvmArgs=\"\\\"-Da=b\\\"\"\n", "JvmArgs");
        Check(between["JvmArgs"] == "-Da=b", "the version in between, with two pairs of quotes");
        Check(QtSettings.Read("", "name").Count == 0 && QtSettings.Read("=\n[\n\\", "name").Count == 0, "an empty and a broken file");
    }

    private static void UsualFolders()
    {
        static string[] On(OSPlatform system, params (string Name, string Value)[] variables) => PrismLauncher.UsualFolders(system,
            name => variables.Where(v => v.Name == name).Select(v => v.Value).FirstOrDefault(), Path.Combine("home", "me"), "roaming").ToArray();
        static string P(params string[] parts) => Path.Combine(parts);
        Check(On(OSPlatform.Windows).SequenceEqual(new[] { P("roaming", "PrismLauncher") }), "Windows");
        Check(On(OSPlatform.OSX).SequenceEqual(new[] { P("home", "me", "Library", "Application Support", "PrismLauncher") }), "macOS");
        var flatpak = P("home", "me", ".var", "app", "org.prismlauncher.PrismLauncher", "data", "PrismLauncher");
        var local = P("home", "me", ".local", "share", "PrismLauncher");
        Check(On(OSPlatform.Linux).SequenceEqual(new[] { local, flatpak }) && On(OSPlatform.Linux, ("XDG_DATA_HOME", P("home", "me", ".local", "share"))).SequenceEqual(new[] { local, flatpak }), "Linux, and from Flathub");
        Check(On(OSPlatform.Linux, ("XDG_DATA_HOME", "data")).SequenceEqual(new[] { P("data", "PrismLauncher"), local, flatpak }), "Linux with a data folder of its own, or in a Flatpak");
        Check(On(OSPlatform.Windows, (PrismLauncher.FolderVariable, "elsewhere")).SequenceEqual(new[] { "elsewhere" }), "the folder it's told to use");
    }

    private static void Finding()
    {
        var before = Environment.GetEnvironmentVariable(PrismLauncher.FolderVariable);
        try
        {
            Environment.SetEnvironmentVariable(PrismLauncher.FolderVariable, Path.Combine(_temp, "nowhere"));
            Check(PrismLauncher.Find() is null, "no Prism Launcher: nothing");
            var empty = Prism("find-empty");
            Directory.CreateDirectory(Path.Combine(empty, "instances", ".tmp"));
            Environment.SetEnvironmentVariable(PrismLauncher.FolderVariable, empty);
            Check(PrismLauncher.Find() is null, "Prism Launcher without instances: nothing");

            var data = Prism("find");
            var instances = Path.Combine(data, "instances");
            Instance(instances, "Older", "lastLaunchTime=1700000000000\n");
            Instance(instances, "Newer", "lastLaunchTime=1760000000000\ntotalTimePlayed=3600\n");
            Instance(instances, "Never");
            Instance(instances, "Odd", "InstanceType=Something\n");
            Write(Path.Combine(instances, "not an instance", "readme.txt"), "hello");
            Write(Path.Combine(data, "accounts.json"), "{\"accounts\":[\"made up\"]}");
            // Nobody else may read it: importing would fail if it tried
            using var held = new FileStream(Path.Combine(data, "accounts.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Environment.SetEnvironmentVariable(PrismLauncher.FolderVariable, data);
            var found = PrismLauncher.Find();
            Check(found is not null && found.Instances.Select(i => i.Id).SequenceEqual(new[] { "Newer", "Older", "Never" }), "its instances, the last played first, without what isn't one");
            Check(found!.Instances[0] is { PlaytimeSeconds: 3600, GameVersion: "1.21.1", Loader: LoaderType.Fabric, LoaderVersion: "0.16.9", Problem: null } newer
                  && newer.LastPlayed?.ToUnixTimeMilliseconds() == 1760000000000, "their versions and play time");
        }
        finally
        {
            Environment.SetEnvironmentVariable(PrismLauncher.FolderVariable, before);
        }

        // Its instances and icons moved, and more folders of them
        var elsewhere = Path.Combine(_temp, "other drive", "My instances");
        var more = Path.Combine(_temp, "more");
        Instance(elsewhere, "Moved", "iconKey=mine\n");
        Instance(more, "Extra");
        Instance(more, "Moved", "name=The second one of this name\n");
        var moved = Prism("moved", $"InstanceDir={elsewhere.Replace('\\', '/')}\nIconsDir=pictures\nAdditionalInstanceDirs=\"[\\\"{more.Replace('\\', '/')}\\\"]\"\n");
        Instance(Path.Combine(moved, "instances"), "Left where it was");
        File.WriteAllBytes(Directory.CreateDirectory(Path.Combine(moved, "pictures")).FullName + "/mine.png", Png);
        var library = PrismLauncher.Read(PrismLauncher.Open(moved)!);
        Check(library.Instances.Select(i => i.Name).Order().SequenceEqual(new[] { "Extra", "Moved" }), "a moved folder of instances, and one more; the first of two alike counts");
        Check(library.Instances.Single(i => i.Id == "Moved").ReadIcon()?.Extension == ".png", "a moved folder of icons");
        // A drive that's gone
        var gone = Prism("gone", "InstanceDir=/no/such/place\n");
        Check(PrismLauncher.Read(PrismLauncher.Open(gone)!).Instances.Count == 0, "a folder of instances that isn't there any more");
        // A folder of instances that's a link, and an instance that is one
        var linked = Prism("linked");
        Instance(Path.Combine(_temp, "far away"), "Elsewhere");
        Link(Path.Combine(linked, "instances", "Linked"), Path.Combine(_temp, "far away", "Elsewhere"));
        Check(PrismLauncher.Read(PrismLauncher.Open(linked)!).Instances is [{ Id: "Linked", GameFolder: not null, Problem: null }], "an instance kept on another drive through a link");
    }

    private static void Picked()
    {
        var data = Prism("picked");
        var instances = Path.Combine(data, "instances");
        Instance(instances, "One");
        Instance(instances, "Two", game: ".minecraft");
        static string Ids(string path) => PrismLauncher.Open(path) is { } folder ? string.Join(",", PrismLauncher.Read(folder).Instances.Select(i => i.Id).Order()) : "nothing";
        Check(Ids(data) == "One,Two", "its data folder");
        Check(Ids(instances) == "One,Two" && Ids(instances + Path.DirectorySeparatorChar) == "One,Two", "its folder of instances");
        Check(Ids(Path.Combine(instances, "One")) == "One", "one instance");
        Check(Ids(Path.Combine(instances, "Two", ".minecraft")) == "Two", "the game folder of one");
        Check(Ids(_temp) == "nothing" && Ids(Path.Combine(_temp, "nowhere")) == "nothing" && Ids("") == "nothing", "anything else");
        // Portable: beside the program
        var portable = Path.Combine(_temp, "portable");
        Write(Path.Combine(portable, "prismlauncher.exe"), "");
        Write(Path.Combine(portable, "portable.txt"), "");
        Instance(Path.Combine(portable, "UserData", "instances"), "Carried");
        Check(Ids(portable) == "Carried", "a portable copy with its data in UserData");
        Instance(Path.Combine(_temp, "portable-old", "instances"), "Carried");
        Check(Ids(Path.Combine(_temp, "portable-old")) == "Carried", "a portable copy with its data beside it");
    }

    private static void Groups()
    {
        var data = Prism("groups");
        var instances = Path.Combine(data, "instances");
        foreach (var name in new[] { "A", "B", "C", "D" }) Instance(instances, name);
        Write(Path.Combine(data, "instgroups.json"),
            "{\"formatVersion\":\"1\",\"groups\":{\"Modded\":{\"hidden\":false,\"instances\":[\"A\",\"B\"]},\"Old \\u202eones\":{\"hidden\":true,\"instances\":[\"C\",5]},\"Broken\":3}}");
        var groups = PrismLauncher.Read(PrismLauncher.Open(data)!).Instances.ToDictionary(i => i.Id, i => i.Group);
        Check(groups["A"] == new PrismGroup("Modded", true) && groups["B"] == groups["A"], "two in one group");
        Check(groups["C"] == new PrismGroup("Old ones", false), "a closed group, its name without what turns text around");
        Check(groups["D"] is null, "one in none");
        Check(Read(Path.Combine(instances, "A")).Group?.Name == "Modded", "one instance picked by hand has its group too");
        Write(Path.Combine(data, "instgroups.json"), "{\"groups\":");
        Check(PrismLauncher.Read(PrismLauncher.Open(data)!).Instances is { Count: 4 } all && all.All(i => i.Group is null), "a broken list of groups: the instances without them");
        File.Delete(Path.Combine(data, "instgroups.json"));
        Write(Path.Combine(instances, "instgroups.json"), "{\"formatVersion\":\"1\",\"groups\":{\"Modded\":{\"hidden\":false,\"instances\":[\"D\"]}}}");
        Check(PrismLauncher.Read(PrismLauncher.Open(data)!).Instances.Single(i => i.Id == "D").Group?.Name == "Modded", "an older list, kept with the instances");
    }

    private static void Parts()
    {
        var at = Path.Combine(_temp, "parts");
        PrismInstance Of(string name, params (string, string)[] parts) => One(at, name, pack: Pack(parts));
        const string mc = "net.minecraft";
        Check(Of("vanilla", (mc, "1.21.4")) is { Loader: LoaderType.Vanilla, LoaderVersion: null, GameVersion: "1.21.4", Problem: null, LeftOut.Count: 0 }, "Minecraft alone");
        Check(Of("quilt", (mc, "1.20.1"), ("org.quiltmc.quilt-loader", "0.27.1-beta.1")) is { Loader: LoaderType.Quilt, LoaderVersion: "0.27.1-beta.1" }, "Quilt");
        Check(Of("forge", (mc, "1.12.2"), ("net.minecraftforge", "14.23.5.2855")) is { Loader: LoaderType.Forge, LoaderVersion: "14.23.5.2855", Problem: null }, "Forge");
        Check(Of("neoforge", (mc, "1.21.1"), ("net.neoforged", "21.1.72")) is { Loader: LoaderType.NeoForge, LoaderVersion: "21.1.72", Problem: null }, "NeoForge");
        Check(Of("neoforge-first", (mc, "1.20.1"), ("net.neoforged", "47.1.106")).Problem == "Modal doesn't have NeoForge for Minecraft 1.20.1.", "NeoForge for 1.20.1, which Modal doesn't have");
        Check(Of("forge-old", (mc, "1.4.7"), ("net.minecraftforge", "6.6.2.534")).Problem == "Modal doesn't have Forge for Minecraft 1.4.7.", "Forge from before it had an installer");
        Check(Of("forge-first", (mc, "1.5.2"), ("net.minecraftforge", "7.8.1.738")).Problem is null, "the first Forge that has one");
        Check(Of("loader-odd", (mc, "1.21.1"), ("net.fabricmc.fabric-loader", "../../evil")).Problem == "Its Fabric version can't be read.", "a loader version that isn't one");
        Check(Of("game-odd", (mc, "../1.21.1")).Problem == "Its Minecraft version can't be read.", "a Minecraft version that isn't one");
        Check(Of("no-game", ("net.fabricmc.fabric-loader", "0.16.9")).Problem == "Its Minecraft version can't be read.", "no Minecraft in it");

        // What Modal has nothing like is said, and the rest is taken
        var liteloader = Of("liteloader", (mc, "1.12.2"), ("com.mumfrey.liteloader", "1.12.2-SNAPSHOT"), ("org.multimc.jarmod.abc", "1"), ("custom.jarmod.def", "1"), ("custom.agent.x", "1"), ("customjar", "1"), ("com.example.thing", "2"));
        Check(liteloader.Problem is null && liteloader.NoteWith(null) == "Modal leaves out LiteLoader, a Minecraft jar of its own, com.example.thing, 2 jar mods and 1 Java agent.", "LiteLoader, jar mods, an agent and a part nobody knows");
        var needed = One(at, "needed", pack: "{\"formatVersion\":1,\"components\":[{\"uid\":\"net.minecraft\",\"version\":\"1.21.1\"},{\"uid\":\"com.example.library\",\"cachedName\":\"A library\",\"dependencyOnly\":true,\"version\":\"1\"}," +
                                                 "{\"uid\":\"net.minecraftforge\",\"version\":\"52.0.1\",\"disabled\":true},{\"uid\":\"com.example.named\",\"cachedName\":\"Named part\",\"version\":\"1\"}]}");
        Check(needed is { Loader: LoaderType.Vanilla, Problem: null } && needed.LeftOut.SequenceEqual(new[] { "Named part" }), "a part that's off, one only needed by others, and one by its name");
        var patched = Instance(at, "patched");
        Write(Path.Combine(patched, "patches", "net.minecraft.json"), "{}");
        Check(Read(patched).NoteWith(null) == "Modal leaves out changes to its version files.", "version files edited by hand");

        // Files that are missing or broken
        string Broken(string name, string? pack)
        {
            var dir = Instance(at, name);
            var file = Path.Combine(dir, "mmc-pack.json");
            if (pack is null) File.Delete(file);
            else File.WriteAllText(file, pack);
            return Read(dir).Problem ?? "none";
        }
        foreach (var (name, pack) in new[] { ("missing", null), ("cut", "{\"formatVersion\":1,\"compon"), ("empty", ""), ("list", "[]"), ("newer", "{\"formatVersion\":2,\"components\":[]}"), ("numbers", "{\"formatVersion\":1,\"components\":[1,{\"uid\":7}]}") })
            Check(Broken("broken-" + name, pack) == "Its Minecraft version can't be read.", $"what it's made of: {name}");
        Check(One(at, "commented", pack: "\uFEFF// by hand\n" + Fabric).Problem is null, "one edited by hand, with a comment");
        var many = Instance(at, "many", pack: Pack(Enumerable.Range(0, 100_000).Select(i => ($"com.example.part{i}", "1")).Prepend((mc, "1.21.1")).Append((mc, "1.8.9")).ToArray()));
        var watch = Stopwatch.StartNew();
        Check(Read(many) is { Problem: null, GameVersion: "1.21.1", LeftOut.Count: 4 } && watch.Elapsed < TimeSpan.FromSeconds(5), $"a hundred thousand parts, read in {watch.ElapsedMilliseconds} ms; of two Minecrafts the first counts");

        // Minecraft versions Mojang doesn't list
        var known = new HashSet<string> { "1.21.1" };
        var odd = Of("experiment", (mc, "1.18_experimental-snapshot-7"));
        odd.Check(new HashSet<string>());
        Check(odd.Problem is null, "without the list of versions nothing is turned down");
        odd.Check(known);
        Check(odd.Problem == "Modal doesn't have Minecraft 1.18_experimental-snapshot-7.", "a version Modal can't get");
        var usual = One(at, "usual");
        usual.Check(known);
        Check(usual.Problem is null, "one it can");

        // Settings changed for one instance
        var own = One(at, "own", "OverrideMemory=true\nMaxMemAlloc=6144\nOverrideJavaArgs=true\nJvmArgs=-XX:+UseZGC\nOverrideWindow=true\nMinecraftWinWidth=1280\nMinecraftWinHeight=720\nOverrideJavaLocation=true\nJavaPath=C:/java/bin/javaw.exe\n" +
                                 "OverrideCommands=true\nPreLaunchCommand=echo hello\nOverrideEnv=true\nEnv={\\\"A\\\":\\\"B\\\"}\nnotes=Remember the milk\n");
        Check(own is { MemoryMb: 6144, JvmArguments: "-XX:+UseZGC", WindowWidth: 1280, WindowHeight: 720 }, "memory, Java arguments and window size of its own");
        Check(own.NoteWith(null) == "Modal leaves out its launch commands, its environment variables and its notes.", "commands, variables and notes, which Modal has no place for");
        var usualOnes = One(at, "launcher's", "OverrideMemory=false\nMaxMemAlloc=6144\nJvmArgs=-XX:+UseZGC\nMinecraftWinWidth=1280\nMinecraftWinHeight=720\nPreLaunchCommand=echo hello\nEnv={}\nOverrideEnv=true\n");
        Check(usualOnes is { MemoryMb: null, JvmArguments: null, WindowWidth: null } && usualOnes.NoteWith(null) is null, "what follows the launcher's settings follows Modal's");
        Check(One(at, "maximized", "OverrideWindow=true\nLaunchMaximized=true\nMinecraftWinWidth=1280\nMinecraftWinHeight=720\n").WindowWidth is null, "a maximized window has no size to keep");

        // Java arguments: a pack can bring some that run a program, and those stay behind
        (string? Text, int LeftOut) Java(string text) => JavaArguments.Take(text);
        Check(Java("-Xss4M  -XX:+UseG1GC\n-Dsome.mod=on --add-opens java.base/java.lang=ALL-UNNAMED") == ("-Xss4M -XX:+UseG1GC -Dsome.mod=on --add-opens java.base/java.lang=ALL-UNNAMED", 0), "harmless Java arguments are kept");
        Check(Java("\"-Dname=a b\" -Dother='c d' -Dplain=C:\\Games") == ("\"-Dname=a b\" \"-Dother=c d\" -Dplain=C:\\Games", 0)
              && GameLauncher.SplitArguments(Java("\"-Dname=a b\" -Dother='c d'").Text).SequenceEqual(new[] { "-Dname=a b", "-Dother=c d" }), "with spaces in them, the way Modal reads them");
        foreach (var bad in new[]
                 {
                     "-javaagent:mods/x.jar=a", "-agentpath:x.dll", "-agentlib:jdwp=server=y", "-XX:OnOutOfMemoryError=\"cmd /c calc\"", "-XX:OnError=calc", "-XX:Flags=x", "-XX:VMOptionsFile=x", "@more.txt",
                     "-cp evil.jar", "--class-path=evil.jar", "-jar evil.jar", "--module-path mods", "-Xbootclasspath/a:x.jar", "-Dfabric.addMods=C:/x", "-Dlog4j2.configurationFile=http://x/y.xml",
                     "-Dcom.sun.management.jmxremote.port=9010", "-Dorg.lwjgl.librarypath=C:/x", "-Dorg.lwjgl.glfw.libname=C:/x/evil.dll", "-Djna.library.path=C:/x", "-Djava.ext.dirs=C:/x", "Evil", "\"-Da=\\\"b\\\"\"",
                 })
            Check(Java("-Xss4M " + bad + " -Dafter=1") == ("-Xss4M -Dafter=1", 1), "left behind: " + bad);
        var runs = One(at, "runs", "OverrideJavaArgs=true\nJvmArgs=-XX:OnError=calc -XX:OnOutOfMemoryError=calc\n");
        Check(runs.JvmArguments is null && runs.NoteWith(null) == "Modal leaves out 2 Java arguments.", "and it's said");
        Check(One(at, "odd numbers", "OverrideMemory=true\nMaxMemAlloc=-5\ntotalTimePlayed=-90\nlastLaunchTime=99999999999999999\n") is { MemoryMb: null, PlaytimeSeconds: 0, LastPlayed: null }, "numbers that can't be");

        // The modpack it came from
        var modrinth = One(at, "modrinth", "ManagedPack=true\nManagedPackType=modrinth\nManagedPackID=1KVo5zza\nManagedPackVersionID=abcd1234\nManagedPackVersionName=5.12.3\n");
        Check(modrinth is { PackSource: ModSource.Modrinth, PackProjectId: "1KVo5zza", PackVersionId: "abcd1234", PackVersionName: "5.12.3" }, "a Modrinth modpack");
        var curseForge = One(at, "curseforge", "ManagedPack=true\nManagedPackType=flame\nManagedPackID=313956\nManagedPackVersionID=5681137\nManagedPackVersionName=1.11.0\n");
        Check(curseForge is { PackSource: ModSource.CurseForge, PackProjectId: "313956", PackVersionId: "5681137" }, "a CurseForge modpack");
        Check(One(at, "from a file", "ManagedPack=true\nManagedPackType=flame\nManagedPackID=\nManagedPackVersionID=\n").PackProjectId is null, "one added from a file, which has no project");
        Check(One(at, "odd pack", "ManagedPack=true\nManagedPackType=modrinth\nManagedPackID=../../x\nManagedPackVersionID=y\n").PackProjectId is null, "a project that isn't one");
        Check(One(at, "ftb", "ManagedPack=true\nManagedPackType=ftb\nManagedPackID=12\nManagedPackVersionID=34\n").PackProjectId is null, "a site Modal doesn't know");
    }

    private static void Names()
    {
        var at = Path.Combine(_temp, "names");
        var importer = new PrismImporter(Home("names-home"), new InstanceManager(Home("names-home")));
        void Keeps(string folder, string setting, string name, string what)
        {
            var from = One(at, folder, $"name={setting}\n");
            using var draft = importer.Begin(from, from.Name);
            importer.Fill(draft, from, null, CancellationToken.None);
            var listed = new InstanceManager(Home("names-home")).LoadAll().SingleOrDefault(i => i.Directory == draft.Instance.Directory);
            Check(from.Name == name && listed?.Config.Name == name && File.Exists(Path.Combine(listed.GameDirectory, "options.txt")), $"{what}: {name}");
        }
        Keeps("1", "\"\\x30de\\x30a4\\x30af\\x30e9 \\xd83d\\xdc0d \\x5de5\\x4e1a\"", "マイクラ 🐍 工业", "other scripts and an emoji");
        Keeps("2", "CON", "CON", "a name Windows keeps for itself");
        Keeps("3", "\"What? <Pack>: \\\"1\\\" | a/b\\\\c*\"", "What? <Pack>: \"1\" | a/b\\c*", "characters no folder can have");
        Keeps("4", "...", "...", "only dots");
        Keeps("5", "\"  two\\nlines\\x202e and\\a more  \"", "two lines and more", "line breaks and characters that aren't shown");
        Keeps("6", "\"\"", "6", "no name: its folder's");
        var longest = One(at, "7", $"name={new string('x', 300)}\n");
        Check(longest.Name.Length == 120, "a very long name is cut");
        Check(PrismInstance.Clean(string.Concat(Enumerable.Repeat("👨‍👩‍👧", 40)), 20) == string.Concat(Enumerable.Repeat("👨‍👩‍👧", 2)), "never in the middle of an emoji");
        Keeps("8", new string('y', 119), new string('y', 119), "a long name");
    }

    /// <summary>A picture of one dot.</summary>
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static void Icons()
    {
        var data = Prism("icons");
        var icons = Directory.CreateDirectory(Path.Combine(data, "icons")).FullName;
        File.WriteAllBytes(Path.Combine(icons, "mine.png"), Png);
        File.WriteAllBytes(Path.Combine(icons, "renamed.jpg"), Png);
        File.WriteAllText(Path.Combine(icons, "text.png"), "this isn't a picture at all, whatever it's called");
        File.WriteAllBytes(Path.Combine(data, "outside.png"), Png);
        PrismInstance With(string key) => One(Path.Combine(data, "instances"), "icon " + Guid.NewGuid().ToString("N")[..6], $"iconKey={key}\n");
        Check(With("mine").ReadIcon() is { Extension: ".png" } icon && icon.Bytes.SequenceEqual(Png), "a picture of the player's");
        Check(With("renamed").ReadIcon()?.Extension == ".png", "the kind of picture it is, whatever it's called");
        Check(With("text").ReadIcon() is null, "a file that isn't a picture");
        Check(With("creeper").ReadIcon() is null, "one of Prism Launcher's own");
        Check(With("../outside").ReadIcon() is null && With("..\\\\outside").ReadIcon() is null && With("").ReadIcon() is null, "a name that leads out of the icons folder");
    }

    // ------------------------------------------------------------ the copy

    /// <summary>Every file and folder in a place, with its size and time.</summary>
    private static string Everything(string folder) => string.Join("\n", Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
        .Order(StringComparer.Ordinal).Select(p => File.Exists(p) ? $"{p} {new FileInfo(p).Length} {File.GetLastWriteTimeUtc(p):O}" : $"{p} {Directory.GetLastWriteTimeUtc(p):O}"));

    private static string Files(string folder) => string.Join(" ", Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
        .Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal));

    /// <summary>An instance someone has played: worlds, mods, settings, and what the game and Prism Launcher left there.</summary>
    private static string Played(string instances, string folder, string settings = "")
    {
        var dir = Instance(instances, folder, settings);
        var game = Path.Combine(dir, "minecraft");
        void Has(string path, string text) => Write(Path.Combine(game, path), text);
        Has("servers.dat", "servers");
        Has("saves/New World/level.dat", "level");
        Has("saves/New World/session.lock", "☃");
        Has("saves/New World/region/r.0.0.mca", new string('r', 700_000));
        Has("saves/logs/level.dat", "a world called logs");
        Has("resourcepacks/pack.zip", "pack");
        Has("shaderpacks/shader.zip", "shader");
        Has("screenshots/2026-01-01.png", "picture");
        Has("config/mod/settings.toml", "a=1");
        Has("config/mod/old.log", "a mod's own");
        Has("mods/off.jar.disabled", "off");
        using (var zip = ZipFile.Open(Path.Combine(game, "mods", "hello.jar"), ZipArchiveMode.Create))
        using (var text = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open()))
            text.Write("{\"schemaVersion\":1,\"id\":\"hello\",\"version\":\"1.2.3\",\"name\":\"Hello\"}");
        Directory.CreateDirectory(Path.Combine(game, "empty folder"));
        // Made again by the game or Prism Launcher
        Has("logs/latest.log", "log");
        Has("crash-reports/crash.txt", "crash");
        Has(".fabric/remappedJars/x.jar", "cache");
        Has("server-resource-packs/x", "cache");
        Has("downloads/log.json", "cache");
        Has("mods/.index/hello.pw.toml", "Prism Launcher's");
        Has("hs_err_pid123.log", "crash");
        Has("launcher.log", "log");
        Has("icon.png", "Prism Launcher's");
        // Never taken
        Has("accounts.json", "made up");
        Has("config/Accounts.json.bak", "made up");
        Has("launcher_accounts.json", "made up");
        Has("launcher_profiles.json", "{}");
        File.SetLastWriteTimeUtc(Path.Combine(game, "options.txt"), new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc));
        return dir;
    }

    private const string TakenFiles = "config/mod/old.log config/mod/settings.toml mods/hello.jar mods/off.jar.disabled options.txt resourcepacks/pack.zip saves/New World/level.dat " +
                                      "saves/New World/region/r.0.0.mca saves/logs/level.dat screenshots/2026-01-01.png servers.dat shaderpacks/shader.zip";

    private sealed class Told : IProgress<double>
    {
        public List<double> All { get; } = new();
        public void Report(double value)
        {
            lock (All) All.Add(value);
        }
    }

    private static void Copying()
    {
        var data = Prism("copy");
        Write(Path.Combine(data, "accounts.json"), "made up");
        var dir = Played(Path.Combine(data, "instances"), "Mine", "name=My world\nlastLaunchTime=1750000000000\ntotalTimePlayed=7200\nOverrideMemory=true\nMaxMemAlloc=4096\niconKey=mine\n" +
                                                                  "ManagedPack=true\nManagedPackType=flame\nManagedPackID=313956\nManagedPackVersionID=5681137\nManagedPackVersionName=1.11.0\n");
        File.WriteAllBytes(Directory.CreateDirectory(Path.Combine(data, "icons")).FullName + "/mine.png", Png);
        var before = Everything(data);

        var paths = Home("copy-home");
        var manager = new InstanceManager(paths);
        var importer = new PrismImporter(paths, manager);
        using (new FileStream(Path.Combine(data, "accounts.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var from = PrismLauncher.Read(PrismLauncher.Open(data)!).Instances.Single();
            var size = from.Measure();
            Check(size.Files == 12 && size.OnDisk > size.Bytes && size.Bytes > 700_000, $"counted first: {size.Files} files, {size.Bytes} bytes");
            Check(from.NoteWith(size) == "Modal leaves out 3 files with sign-ins.", "and it's said that sign-ins stay behind");
            var told = new Told();
            using var draft = importer.Begin(from, from.Name);
            Check(manager.LoadAll().Count == 0, "it isn't listed before it's whole");
            importer.Fill(draft, from, told, CancellationToken.None);
            Check(told.All.Count > 0 && told.All[^1] == 1 && told.All.All(p => p is >= 0 and <= 1), "progress up to the end");
        }

        var copy = manager.LoadAll().Single();
        Check(Files(copy.GameDirectory) == TakenFiles, "worlds, mods, packs, settings and screenshots, without what's made again and without sign-ins");
        Check(Directory.Exists(Path.Combine(copy.GameDirectory, "empty folder")), "an empty folder too");
        Check(TakenFiles.Split(' ').Where(f => !f.StartsWith("World") && !f.EndsWith("New")).All(f => !File.Exists(Path.Combine(dir, "minecraft", f)) ||
              File.ReadAllBytes(Path.Combine(dir, "minecraft", f)).SequenceEqual(File.ReadAllBytes(Path.Combine(copy.GameDirectory, f)))), "the same in every byte");
        Check(File.ReadAllText(Path.Combine(copy.SavesDirectory, "New World", "region", "r.0.0.mca")).Length == 700_000, "a file bigger than the buffer");
        Check(File.GetLastWriteTimeUtc(Path.Combine(copy.GameDirectory, "options.txt")) == new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc), "files keep their times");
        Check(copy.Config is { Name: "My world", GameVersion: "1.21.1", Loader: LoaderType.Fabric, LoaderVersion: "0.16.9", PlaytimeSeconds: 7200, MemoryMb: 4096 }
              && copy.Config.LastPlayed?.ToUnixTimeMilliseconds() == 1750000000000, "its name, versions, play time and memory");
        Check(copy.Config is { ModpackSource: ModSource.CurseForge, ModpackProjectId: "313956", ModpackVersionId: "5681137", VersionLabel: "1.11.0" }, "the modpack it came from");
        Check(copy.IconPath is { } icon && File.ReadAllBytes(icon).SequenceEqual(Png), "its picture");
        var mods = InstalledModsService.List(copy);
        Check(mods.Count == 2 && mods.Any(m => m is { DisplayName: "Hello", Version: "1.2.3", Enabled: true, Record: null }) && mods.Any(m => !m.Enabled), "Modal reads its mods as it does mods added by hand, the one that's off too");
        Check(Everything(data) == before, "Prism Launcher's folder is exactly as it was");
        Check(!File.Exists(Path.Combine(copy.Directory, ".unfinished")), "no mark left in the instance");
    }

    private static void Twice()
    {
        var instances = Path.Combine(_temp, "twice", "instances");
        var from = Read(Played(instances, "Pack"));
        var paths = Home("twice-home");
        var manager = new InstanceManager(paths);
        var importer = new PrismImporter(paths, manager);
        foreach (var name in new[] { "Pack", "Pack (2)" })
        {
            Check(!manager.LoadAll().Any(i => PrismImporter.IsCopyOf(i, from)) == (name == "Pack"), name == "Pack" ? "not imported yet" : "imported already");
            using var draft = importer.Begin(from, name);
            importer.Fill(draft, from, null, CancellationToken.None);
        }
        var all = manager.LoadAll();
        Check(all.Select(i => i.Config.Name).Order().SequenceEqual(new[] { "Pack", "Pack (2)" }) && all.Select(i => i.Directory).Distinct().Count() == 2, "two copies, each with a name and a folder of its own");
        Check(all.All(i => Files(i.GameDirectory) == TakenFiles), "both whole");
        var other = Read(Instance(instances, "Another"));
        Check(!all.Any(i => PrismImporter.IsCopyOf(i, other)), "another instance isn't taken for it");
        var by = new Instance(all[0].Directory, new InstanceConfig { ImportedFrom = "\0:::" });
        Check(!PrismImporter.IsCopyOf(by, other), "a broken note of where it came from does no harm");
        var bad = One(instances, "Bad", pack: "{}");
        Check(Throws<InvalidOperationException>(() => importer.Begin(bad, "Bad")) && manager.LoadAll().Count == 2, "one Modal can't take isn't");
    }

    private static void Empty()
    {
        var from = One(Path.Combine(_temp, "empty"), "Never started", game: "");
        var paths = Home("empty-home");
        var manager = new InstanceManager(paths);
        var importer = new PrismImporter(paths, manager);
        Check(from is { GameFolder: null, Problem: null } && from.Measure() is { Files: 0, Bytes: 0 }, "nothing to copy");
        using (var draft = importer.Begin(from, from.Name)) importer.Fill(draft, from, null, CancellationToken.None);
        Check(manager.LoadAll() is [var one] && Directory.Exists(one.ModsDirectory), "an instance all the same, ready for mods");
        // Both names of the game's folder: the newer one is the one in use
        var both = Instance(Path.Combine(_temp, "empty"), "Both");
        Write(Path.Combine(both, ".minecraft", "options.txt"), "old");
        Check(Path.GetFileName(Read(both).GameFolder) == "minecraft", "minecraft comes before .minecraft");
        Check(Path.GetFileName(One(Path.Combine(_temp, "empty"), "Older", game: ".minecraft").GameFolder) == ".minecraft", ".minecraft when it's the only one");
    }

    private static void Links()
    {
        var instances = Path.Combine(_temp, "links", "instances");
        var outside = Path.Combine(_temp, "links", "outside");
        Write(Path.Combine(outside, "private.txt"), "not Modal's business");
        Write(Path.Combine(outside, "World", "level.dat"), "a world kept elsewhere");
        var paths = Home("links-home");
        var manager = new InstanceManager(paths);
        var importer = new PrismImporter(paths, manager);

        var dir = Instance(instances, "Linked saves");
        Link(Path.Combine(dir, "minecraft", "saves"), outside);
        var from = Read(dir);
        Check(from.NoteWith(from.Measure()) == "Modal leaves out the linked folder saves.", "a link is named");
        using (var draft = importer.Begin(from, from.Name)) importer.Fill(draft, from, null, CancellationToken.None);
        var copy = manager.LoadAll().Single();
        Check(Files(copy.GameDirectory) == "options.txt" && !Directory.Exists(copy.SavesDirectory), "and isn't followed: the rest is there");

        var deep = Played(instances, "Deep");
        Link(Path.Combine(deep, "minecraft", "saves", "New World", "datapacks"), outside);
        Link(Path.Combine(deep, "minecraft", "config", "round"), Path.Combine(deep, "minecraft"));
        from = Read(deep);
        Check(from.NoteWith(from.Measure()) == "Modal leaves out 2 linked folders and 3 files with sign-ins.", "links deep inside, one of them in a circle");
        using (var draft = importer.Begin(from, from.Name)) importer.Fill(draft, from, null, CancellationToken.None);
        Check(Files(manager.LoadAll().Single(i => i.Config.Name == "Deep").GameDirectory) == TakenFiles, "nothing comes through them");

        // A mod that can switch accounts has a file of them
        var client = Instance(instances, "Client");
        Write(Path.Combine(client, "minecraft", "client", "accounts.json"), "made up");
        Write(Path.Combine(client, "minecraft", "client", "hud.json"), "{}");
        from = Read(client);
        using (new FileStream(Path.Combine(client, "minecraft", "client", "accounts.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Check(from.NoteWith(from.Measure()) == "Modal leaves out the sign-ins in client/accounts.json.", "a mod's sign-ins are named");
            using var draft = importer.Begin(from, from.Name);
            importer.Fill(draft, from, null, CancellationToken.None);
        }
        Check(Files(manager.LoadAll().Single(i => i.Config.Name == "Client").GameDirectory) == "client/hud.json options.txt", "and never opened, while its other files come along");
        foreach (var (file, named) in new[]
                 {
                     ("essential/microsoft_accounts.json", "essential/microsoft_accounts.json"), ("meteor-client/accounts.nbt", "meteor-client/accounts.nbt"),
                     ("_IAS_ACCOUNTS_DO_NOT_SEND_TO_ANYONE/.hidden/accounts_v1.do_not_send_to_anyone", "_IAS_ACCOUNTS_DO_NOT_SEND_TO_ANYONE"),
                 })
        {
            var with = Instance(instances, named.Split('/')[0]);
            Write(Path.Combine(with, "minecraft", file), "made up");
            from = Read(with);
            using var held = new FileStream(Path.Combine(with, "minecraft", file), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var said = from.NoteWith(from.Measure());
            using var draft = importer.Begin(from, from.Name);
            importer.Fill(draft, from, null, CancellationToken.None);
            Check(said == $"Modal leaves out the sign-ins in {named}." && Files(draft.Instance.GameDirectory) == "options.txt", "nor these: " + file);
        }

        var game = Instance(instances, "Linked game", game: "");
        Link(Path.Combine(game, "minecraft"), outside);
        Write(Path.Combine(game, ".minecraft", "options.txt"), "old");
        Check(Read(game).Problem == "Its game folder is a link to another place.", "a game folder that's a link itself isn't taken for an empty one");
        Check(File.ReadAllText(Path.Combine(outside, "private.txt")) == "not Modal's business" && Files(outside) == "World/level.dat private.txt", "where they lead nothing changed");

        // Modal's folder inside Prism Launcher's instance (or the other way round) would copy itself for ever
        var around = Read(Played(instances, "Around"));
        var inside = new ModalPaths(Path.Combine(around.GameFolder!, "Modal"));
        inside.EnsureCreated();
        var into = new PrismImporter(inside, new InstanceManager(inside));
        using (var draft = into.Begin(around, "Around"))
            Check(Throws<IOException>(() => into.Fill(draft, around, null, CancellationToken.None)), "Modal's folder inside the instance: refused");
        Check(new InstanceManager(inside).LoadAll().Count == 0 && Directory.GetDirectories(inside.Instances).Length == 0, "and nothing left of it");

        // The same by another name: Modal's folder is a link that leads into the instance
        var behind = Path.Combine(around.GameFolder!, "Behind");
        Directory.CreateDirectory(behind);
        var door = Path.Combine(_temp, "links door");
        Link(door, behind);
        var linked = new ModalPaths(door);
        linked.EnsureCreated();
        var through = new PrismImporter(linked, new InstanceManager(linked));
        using (var draft = through.Begin(around, "Around"))
            Check(Throws<IOException>(() => through.Fill(draft, around, null, CancellationToken.None), ex => ex.Message.Contains("inside each other")), "and by way of a link: refused");
        Check(Directory.GetDirectories(linked.Instances).Length == 0, "with nothing left of it either");
    }

    private static bool Throws<T>(Action what, Func<T, bool>? like = null) where T : Exception
    {
        try
        {
            what();
        }
        catch (T ex) when (like is null || like(ex))
        {
            return true;
        }
        return false;
    }

    /// <summary>Begins and fills one, which is expected to go wrong, and checks that nothing is left of it.</summary>
    private static bool FailsClean<T>(PrismImporter importer, ModalPaths paths, PrismInstance from, CancellationToken ct = default, Func<T, bool>? like = null) where T : Exception
    {
        var before = Everything(from.Directory);
        var failed = Throws<T>(() =>
        {
            using var draft = importer.Begin(from, from.Name);
            importer.Fill(draft, from, null, ct);
        }, like);
        return failed && Directory.GetFileSystemEntries(paths.Instances).Length == 0 && new InstanceManager(paths).LoadAll().Count == 0 && Everything(from.Directory) == before;
    }

    private static Stream NewFile(string path) => new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);

    private static void Cancelling()
    {
        var from = Read(Played(Path.Combine(_temp, "cancel"), "Big"));
        var paths = Home("cancel-home");
        using var cts = new CancellationTokenSource();
        var made = 0;
        var importer = new PrismImporter(paths, new InstanceManager(paths))
        {
            Create = (path, _) =>
            {
                if (Interlocked.Increment(ref made) == 5) cts.Cancel(); // half way
                return NewFile(path);
            },
        };
        Check(FailsClean<OperationCanceledException>(importer, paths, from, cts.Token) && made >= 5, $"cancelled after {made} files: nothing left, and Prism Launcher's as it was");
        using var already = new CancellationTokenSource();
        already.Cancel();
        Check(FailsClean<OperationCanceledException>(new PrismImporter(paths, new InstanceManager(paths)), paths, from, already.Token), "cancelled before it began");
        var again = new PrismImporter(paths, new InstanceManager(paths));
        using (var draft = again.Begin(from, from.Name)) again.Fill(draft, from, null, CancellationToken.None);
        Check(Path.GetFileName(new InstanceManager(paths).LoadAll().Single().Directory) == "Big", "and then it imports, into the same folder's name");
    }

    /// <summary>A disk that has room for so many more bytes.</summary>
    private sealed class SmallDisk : FileStream
    {
        private readonly Func<int, bool> _fits;
        public SmallDisk(string path, Func<int, bool> fits) : base(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0) => _fits = fits;
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (!_fits(count)) throw new IOException("There is not enough space on the disk.", OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28);
            base.Write(buffer, offset, count);
        }
    }

    private static void FullDisk()
    {
        var from = Read(Played(Path.Combine(_temp, "full"), "Big"));
        var paths = Home("full-home");
        static bool SaysSo(IOException ex) => ex.Message == "There isn't enough free space on the disk.";
        long room = 300_000;
        var fills = new PrismImporter(paths, new InstanceManager(paths)) { Create = (path, _) => new SmallDisk(path, count => Interlocked.Add(ref room, -count) >= 0) };
        Check(FailsClean<IOException>(fills, paths, from, like: SaysSo), "the disk fills up half way: said plainly, and nothing left");
        var small = new PrismImporter(paths, new InstanceManager(paths)) { FreeSpace = _ => PrismImporter.Spare + 100_000 };
        Check(small.Room() == 100_000 && FailsClean<IOException>(small, paths, from, like: SaysSo), "too little room to begin with: refused before anything is copied");
        Check(new PrismImporter(paths, new InstanceManager(paths)) { FreeSpace = _ => 1000 }.Room() == 0, "some is always left free");
        Check(new PrismImporter(paths, new InstanceManager(paths)) { FreeSpace = _ => null }.Room() is null, "a disk that doesn't say");
        Check(DiskSpace.FreeFor(_temp) is > 0 && DiskSpace.FreeFor(Path.Combine(_temp, "not", "made", "yet")) is > 0, "this disk's free space");
        Check(DiskSpace.IsFull(new IOException("", OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28)) && !DiskSpace.IsFull(new IOException("")), "a full disk told from another mistake");
    }

    private static void WhileRunning()
    {
        var dir = Played(Path.Combine(_temp, "running"), "Playing");
        var from = Read(dir);
        var paths = Home("running-home");
        var importer = new PrismImporter(paths, new InstanceManager(paths));
        Check(from.OpenWorld() is null, "no world open");
        if (OperatingSystem.IsWindows())
        {
            // (elsewhere a lock of this program's own doesn't show to itself)
            using (var game = new FileStream(Path.Combine(dir, "minecraft", "saves", "New World", "session.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                game.Lock(0, long.MaxValue);
                Check(from.OpenWorld() == "New World", "the world the game has open is known");
                Check(FailsClean<IOException>(importer, paths, from, like: ex => ex.Message == "The world New World is open in the game. Close the game, then try again."), "and isn't copied meanwhile");
            }
            using (new FileStream(Path.Combine(dir, "minecraft", "config", "mod", "settings.toml"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Check(FailsClean<IOException>(importer, paths, from, like: ex => ex.Message.Replace('\\', '/') == "config/mod/settings.toml couldn't be read. Close the game, then try again."), "a file another program keeps to itself is named");
            // Busy for a moment only
            var held = new FileStream(Path.Combine(dir, "minecraft", "servers.dat"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            _ = Task.Delay(150).ContinueWith(_ => held.Dispose());
            using (var draft = importer.Begin(from, "Waited")) importer.Fill(draft, from, null, CancellationToken.None);
            var waited = new InstanceManager(paths).LoadAll().Single();
            Check(Files(waited.GameDirectory) == TakenFiles, "a file that's busy for a moment is waited for");
            new InstanceManager(paths).Delete(waited);
        }
        // Played while it's copied, on a version (or a system) that doesn't show it
        var level = Path.Combine(dir, "minecraft", "saves", "New World", "level.dat");
        var during = new PrismImporter(paths, new InstanceManager(paths))
        {
            Create = (path, _) =>
            {
                if (path.EndsWith("r.0.0.mca"))
                {
                    // The world's level.dat came just before it: once that's copied, the game saves
                    var copied = new FileInfo(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(path)!)!, "level.dat"));
                    for (var i = 0; i < 100 && !(copied.Exists && copied.Length > 0); i++, copied.Refresh()) Thread.Sleep(20);
                    File.WriteAllText(level, "saved again, a little longer");
                }
                return NewFile(path);
            },
        };
        Check(Throws<IOException>(() =>
        {
            using var draft = during.Begin(from, from.Name);
            during.Fill(draft, from, null, CancellationToken.None);
        }, ex => ex.Message == "A world changed while it was being copied. Close the game, then try again.") && Directory.GetFileSystemEntries(paths.Instances).Length == 0, "a world that's saved during the copy isn't kept half old, half new");
        // Something that comes and goes (a file being replaced) is no reason to stop
        var passing = Path.Combine(dir, "minecraft", "config", "passing.tmp");
        File.WriteAllText(passing, "soon gone");
        var goes = new PrismImporter(paths, new InstanceManager(paths))
        {
            Create = (path, _) =>
            {
                File.Delete(passing);
                return NewFile(path);
            },
        };
        using (var draft = goes.Begin(from, "Passing")) goes.Fill(draft, from, null, CancellationToken.None);
        Check(new InstanceManager(paths).LoadAll().Any(i => i.Config.Name == "Passing"), "a file that goes meanwhile doesn't stop it");
    }

    private static void HalfDone()
    {
        var paths = Home("half-home");
        var manager = new InstanceManager(paths);
        // As a Modal that was closed during the copy leaves it
        string Left(string name, string mark, bool config)
        {
            var dir = Path.Combine(paths.Instances, name);
            Write(Path.Combine(dir, ".unfinished"), mark);
            Write(Path.Combine(dir, "minecraft", "saves", "World", "level.dat"), "half");
            if (config) Write(Path.Combine(dir, "instance.json"), ModalJson.Serialize(new InstanceConfig { Name = name, GameVersion = "1.21.1" }));
            return dir;
        }
        var half = Left("Half", "0", config: false);
        var nearly = Left("Nearly", "0", config: true);
        var barely = Left("Barely", "", config: false);
        var done = Left("Done", "1", config: true);
        using var now = manager.Draft(new InstanceConfig { Name = "Now", GameVersion = "1.21.1" });
        Write(Path.Combine(now.Instance.GameDirectory, "options.txt"), "so far");
        Check(manager.LoadAll().Select(i => i.Config.Name).SequenceEqual(new[] { "Done" }), "one that isn't whole isn't listed; one that only kept its mark is");
        Check(!File.Exists(Path.Combine(done, ".unfinished")), "and loses it");
        Check(Throws<IOException>(() => manager.Duplicate(now.Instance, "Copy")), "one still being filled can't be copied");
        manager.ClearUnfinished();
        Check(!Directory.Exists(half) && !Directory.Exists(nearly) && !Directory.Exists(barely), "what was left half done is cleared away");
        Check(Directory.Exists(done) && File.Exists(Path.Combine(now.Instance.GameDirectory, "options.txt")), "a whole one, and one being filled by another Modal, stay");
        now.Keep();
        now.Dispose();
        Check(manager.LoadAll().Count == 2 && !File.Exists(Path.Combine(now.Instance.Directory, ".unfinished")), "kept, it's an instance like any other");
    }

    private static void ForgeNames()
    {
        var names = new[] { "10.13.4.1614-1.7.10", "10.13.4.1558-1.7.10", "10.13.2.1291", "10.13.2.129" };
        Check(ForgeProvider.NameIn(names, "10.13.4.1614") == "10.13.4.1614-1.7.10", "a version with its Minecraft behind it in Forge's list");
        Check(ForgeProvider.NameIn(names, "10.13.2.129") == "10.13.2.129", "one that's in the list as it is");
        Check(ForgeProvider.NameIn(names, "10.13.2.1") == "10.13.2.1" && ForgeProvider.NameIn(names, "10.13.4.1614-1.7.10") == "10.13.4.1614-1.7.10", "one that isn't, and one that has it already");
    }

    // ------------------------------------------------------------

    private static void Section(string name, Action body)
    {
        Console.WriteLine(name + ":");
        try
        {
            body();
        }
        catch (Exception ex)
        {
            Check(false, $"threw {ex}");
        }
    }

    private static void Check(bool ok, string what)
    {
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
        if (!ok) _failures++;
    }
}
