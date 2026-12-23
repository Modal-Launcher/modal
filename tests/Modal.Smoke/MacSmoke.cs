using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Modal.Core;
using Modal.Core.Instances;
using Modal.Core.Java;
using Modal.Core.Launch;
using Modal.Core.Loaders;
using Modal.Core.Mac;
using Modal.Core.Minecraft;
using Modal.Core.Net;
using Modal.Core.Util;

namespace Modal.Smoke;

/// <summary>
/// How games are started on a Mac, on made-up ones: Apple silicon and Intel, with and without Rosetta, with Mojang's real
/// version files, libraries and Java lists. Runs on any system (it starts no game). Needs a connection.
/// </summary>
internal static class MacSmoke
{
    private static int _failures;

    private static void Check(bool ok, string what)
    {
        lock (Console.Out) Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
        if (!ok) Interlocked.Increment(ref _failures);
    }

    public static async Task<int> RunAsync()
    {
        _failures = 0;
        var paths = new ModalPaths(Path.Combine(Path.GetTempPath(), "modal-mac-smoke"));
        paths.EnsureCreated();
        var (name, separator) = (OsInfo.MojangName, OsInfo.ClasspathSeparator);
        OsInfo.MojangName = "osx";
        try
        {
            var java = JsonNode.Parse(await ModalHttp.GetStringAsync(JavaRuntimeService.RuntimeIndexUrl, default))!;
            var manifest = new VersionManifestService(paths);
            var newest = (await manifest.GetAsync()).Latest.Release;
            foreach (var id in new[] { "1.7.10", "1.12.2", "1.16.5", "1.18.2", "1.21.1", newest }) await Version(paths, manifest, java, id);
        }
        finally
        {
            OsInfo.MojangName = name;
        }
        Check(OsInfo.ClasspathSeparator == separator, "this system's own answers are back");
        Settings();
        return _failures;
    }

    private static async Task Version(ModalPaths paths, VersionManifestService manifest, JsonNode javas, string id)
    {
        Console.WriteLine("Minecraft " + id);
        var versions = new VersionRepository(paths, manifest);
        await versions.EnsureVanillaAsync(id, default);
        var resolved = await versions.ResolveAsync(id, default);
        var version = resolved.Merged;
        var files = new GameFiles(paths);
        var libraries = files.ResolveLibraries(version);
        var old = id is "1.7.10" or "1.12.2";
        var intelOnly = old || id is "1.16.5" or "1.18.2";
        Check(MacLaunch.NeedsIntel(version) == intelOnly, intelOnly ? "its libraries are only for Intel" : "it has libraries for Apple silicon");

        // The libraries: Mojang's own for macOS, none for another system, all really there
        Check(libraries.All(l => !l.Name.Contains("natives-windows") && !l.Name.Contains("natives-linux") && l.Path.Contains("-natives-windows") == false && !l.Path.Contains("-natives-linux")), $"{libraries.Count} libraries, none for another system");
        var natives = libraries.Where(l => l.IsNatives || l.Name.Contains(":natives-macos") || l.Name.Contains(":osx-")).ToList();
        await Downloader.DownloadAsync(GameFiles.LibraryDownloads(natives), null, default);
        var made = new Dictionary<string, IReadOnlyList<Architecture>>();
        foreach (var library in natives)
        {
            using var zip = ZipFile.OpenRead(library.Path);
            foreach (var entry in zip.Entries.Where(e => e.Name.EndsWith(".dylib") || e.Name.EndsWith(".jnilib")))
            {
                using var stream = entry.Open();
                var bytes = new byte[Math.Min(4096, entry.Length)];
                stream.ReadExactly(bytes);
                made[library.Name + "!" + entry.FullName] = MacBinary.Read(bytes);
            }
        }
        var lwjgl = made.Where(m => m.Key.StartsWith("org.lwjgl")).ToList();
        Check(lwjgl.Count > 0 && lwjgl.Any(m => m.Value.Contains(Architecture.X64)) && lwjgl.Any(m => m.Value.Contains(Architecture.Arm64)) == !intelOnly,
            $"{natives.Count} with native code, {made.Count} Mac libraries in them: LWJGL's are for {string.Join(" and ", lwjgl.SelectMany(m => m.Value).Distinct())}");
        if (!intelOnly)
            Check(new[] { "", "-opengl", "-openal", "-stb" }.All(a => lwjgl.Any(m => m.Key.StartsWith($"org.lwjgl:lwjgl{a}:") && m.Value.Contains(Architecture.Arm64))), "each part of LWJGL is there for Apple silicon");

        foreach (var (mac, title) in new[] { (new MacHost(true, () => true), "Apple silicon"), (new MacHost(false, () => false), "Intel") })
        {
            // Java: which one, that it's there, and what it's made for
            var component = version.JavaVersion?.Component ?? JavaRuntimeService.LegacyComponent;
            var (platform, folder) = mac.JavaFor(javas, component, MacLaunch.NeedsIntel(version));
            var native = mac.IsAppleSilicon && !intelOnly;
            Check(platform == (native ? "mac-os-arm64" : "mac-os") && folder.EndsWith(MacHost.IntelSuffix) == (mac.IsAppleSilicon && intelOnly), $"{title}: {component} for {platform}, in {folder}");
            var list = JsonNode.Parse(await ModalHttp.GetStringAsync(javas[platform]![component]![0]!["manifest"]!["url"]!.GetValue<string>(), default))!["files"]!;
            var program = list["jre.bundle/Contents/Home/bin/java"]!;
            var bytes = await ModalHttp.GetBytesAsync(program["downloads"]!["raw"]!["url"]!.GetValue<string>(), default);
            Check(program["executable"]!.GetValue<bool>() && MacBinary.Read(bytes).SequenceEqual(new[] { native ? Architecture.Arm64 : Architecture.X64 }), $"{title}: its java is for {string.Join("+", MacBinary.Read(bytes))}");

            // The whole command line, as Play makes it
            var launcher = new GameLauncher(paths, versions, new JavaRuntimeService(paths), Array.Empty<ILoaderProvider>()) { MacHost = mac };
            var instance = new Instance(Path.Combine(paths.Instances, "smoke"), new InstanceConfig { GameVersion = id, JvmArguments = "-XstartOnFirstThread -Dmine=1" });
            var game = new PreparedGame
            {
                Instance = instance, Version = resolved, Java = new JavaRuntime("java", 8, "x"), NativesDirectory = "/n",
                Classpath = libraries.Where(l => !l.IsNatives).Select(l => l.Path).ToList(), LibraryNames = libraries.Select(l => l.Name).ToList(),
            };
            var line = launcher.BuildArguments(game, new LaunchAccount("Alex", "00000000000000000000000000000001", "token", "0"), new LaunchDefaults());
            var main = line.IndexOf(version.MainClass!);
            Check(line.Count(a => a == "-XstartOnFirstThread") == (old ? 0 : 1) && line.IndexOf("-XstartOnFirstThread") < main, $"{title}: -XstartOnFirstThread {(old ? "left out, which LWJGL 2 hangs with" : "once, though the player set it too")}");
            Check(line.Count(a => a == "-Xdock:name=Minecraft " + id) == 1 && line.IndexOf("-Xdock:name=Minecraft " + id) < main, $"{title}: its name in the Dock");
            var classpath = line[line.IndexOf("-cp") + 1].Split(':', StringSplitOptions.RemoveEmptyEntries);
            Check(line.Count(a => a == "-cp") == 1 && classpath.Count(c => c.EndsWith(".jar")) == game.Classpath.Count && !line.Any(a => a.Contains("${") || a.Contains("HeapDumpPath")), $"{title}: {line.Count} arguments, nothing left to fill in, nothing for Windows");
        }

        // Without Rosetta: said before anything is downloaded, or no matter
        var service = new JavaRuntimeService(new ModalPaths(Path.Combine(paths.Root, "none"))) { MacHost = new MacHost(true, () => false) };
        if (!intelOnly) return;
        string? told = null;
        try { await service.EnsureRuntimeAsync(version.JavaVersion?.Component ?? "jre-legacy", 8, null, default, intel: true); }
        catch (PlatformNotSupportedException ex) { told = ex.Message; }
        Check(told == MacHost.RosettaMissing && told.Contains("softwareupdate --install-rosetta"), "Apple silicon without Rosetta: how to install it");
    }

    private static void Settings()
    {
        Console.WriteLine("The player's own Java");
        var folder = Directory.CreateTempSubdirectory("modal-mac-").FullName;
        string Java(string name, params byte[] header)
        {
            var file = Path.Combine(folder, name);
            File.WriteAllBytes(file, header.Concat(new byte[64]).ToArray());
            return file;
        }
        var arm = Java("arm", 0xCF, 0xFA, 0xED, 0xFE, 0x0C, 0, 0, 1);
        var intel = Java("intel", 0xCF, 0xFA, 0xED, 0xFE, 7, 0, 0, 1);
        VersionInfo Game(string library) => JsonSerializer.Deserialize<VersionInfo>($$"""{"id":"x","libraries":[{"name":"{{library}}"}]}""", ModalJson.Options)!;
        var (old, current) = (Game("org.lwjgl:lwjgl:3.2.1"), Game("org.lwjgl:lwjgl:3.3.3:natives-macos-arm64"));
        MacHost silicon = new(true, () => true), bare = new(true, () => false), intelMac = new(false, () => false);
        OsInfo.MojangName = "osx";
        Check(MacLaunch.ProblemOfJava(silicon, arm, current) is null && MacLaunch.ProblemOfJava(silicon, intel, old) is null && MacLaunch.ProblemOfJava(intelMac, intel, old) is null, "ones that fit");
        Check(MacLaunch.ProblemOfJava(silicon, arm, old)?.Contains("Intel") == true && MacLaunch.ProblemOfJava(intelMac, arm, current) is not null && MacLaunch.ProblemOfJava(bare, intel, current) == MacHost.RosettaMissing, "ones that don't, and why");
        Directory.Delete(folder, true);
    }
}
