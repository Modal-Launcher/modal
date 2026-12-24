using System.Diagnostics;
using Modal.Core.Modules;
using Modal.Core.Security;

namespace Modal.Smoke;

/// <summary>
/// The holes found in the security audit before 2.0, each tried again: a module reaching past its permissions or its
/// instance, network paths passing for local ones, and updates put together from pieces that didn't wait their day.
/// </summary>
internal static class AuditSecuritySmoke
{
    private static int _failures;

    public static int Run()
    {
        _failures = 0;
        var temp = Path.Combine(Path.GetTempPath(), "modal-audit-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            ModuleLinks(temp);
            ModuleShortNames(temp);
            ModulePermissions();
            NetworkPaths();
            Updates();
        }
        finally
        {
            Unlink(temp);
            Directory.Delete(temp, recursive: true);
        }
        return _failures;
    }

    // ------------------------------------------------------------ "instances.files" and links the game made

    private static void ModuleLinks(string temp)
    {
        Console.WriteLine("module files and links:");
        var root = Path.Combine(temp, "links");
        var game = Path.Combine(root, "instances", "one", "minecraft");
        var other = Path.Combine(root, "instances", "two", "minecraft");
        var outside = Path.Combine(temp, "outside");
        foreach (var folder in new[]
        {
            Path.Combine(game, "config"), Path.Combine(game, "mods"), Path.Combine(other, "saves"), Path.Combine(other, "kubejs"),
            Path.Combine(root, "shared", "saves"), outside,
        })
            Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(outside, "secret.json"), "secret");
        File.WriteAllText(Path.Combine(root, "instances", "two", "instance.json"), "settings");
        File.WriteAllText(Path.Combine(root, "accounts.json"), "tokens");

        // One link leads to another inside the instance, and that one leads out
        Link(Path.Combine(game, "config", "last"), outside);
        Link(Path.Combine(game, "config", "first"), Path.Combine(game, "config", "last"));
        Check(Refused(() => ModuleFiles.Read(game, "config/first/secret.json")), "reading through two links that lead outside: refused");
        Check(Refused(() => ModuleFiles.Write(game, "config/first/new.json", "x")) && !File.Exists(Path.Combine(outside, "new.json")),
            "writing through two links that lead outside: refused");
        Check(Refused(() => ModuleFiles.List(game, "config/first")), "listing through them: refused");

        // An instance's own settings (its Java, its arguments, its sandbox) aren't in its game folder
        Link(Path.Combine(game, "config", "instance"), Path.Combine(root, "instances", "two"));
        Check(Refused(() => ModuleFiles.Read(game, "config/instance/instance.json")), "reading another instance's instance.json through a link: refused");
        Check(Refused(() => ModuleFiles.Write(game, "config/instance/instance.json", "changed"))
              && File.ReadAllText(Path.Combine(root, "instances", "two", "instance.json")) == "settings", "writing it: refused");

        // Folders that hold code stay closed by another name
        Link(Path.Combine(game, "config", "code"), Path.Combine(game, "mods"));
        Link(Path.Combine(game, "config", "scripts"), Path.Combine(other, "kubejs"));
        Check(Refused(() => ModuleFiles.Write(game, "config/code/a.json", "x")), "writing to mods/ through a link: refused");
        Check(Refused(() => ModuleFiles.Write(game, "config/scripts/a.json", "x")), "writing to another instance's kubejs/ through a link: refused");

        // Sync's own links go on working
        Link(Path.Combine(game, "saves"), Path.Combine(other, "saves"));
        ModuleFiles.Write(game, "saves/World/notes.txt", "hello");
        Check(File.ReadAllText(Path.Combine(other, "saves", "World", "notes.txt")) == "hello" && ModuleFiles.Read(game, "saves/World/notes.txt") == "hello"
              && ModuleFiles.List(game, "saves").SequenceEqual(new[] { "World/" }), "worlds shared with another instance still open");
        Link(Path.Combine(other, "logs"), Path.Combine(root, "shared", "saves"));
        File.WriteAllText(Path.Combine(root, "shared", "saves", "a.txt"), "pool");
        Check(ModuleFiles.Read(other, "logs/a.txt") == "pool", "the shared folder still opens");

        // The temporary file of a write can't be a link the game put there first (a hard link on Windows, where a
        // symbolic link to a file needs rights of its own)
        var planted = Path.Combine(game, "config", "mod.json.modal-tmp");
        if (OperatingSystem.IsWindows()) Mklink("/H", planted, Path.Combine(root, "accounts.json"));
        else File.CreateSymbolicLink(planted, Path.Combine(root, "accounts.json"));
        ModuleFiles.Write(game, "config/mod.json", "new");
        Check(File.ReadAllText(Path.Combine(root, "accounts.json")) == "tokens" && ModuleFiles.Read(game, "config/mod.json") == "new",
            "a link left where a write's temporary file went isn't written through");
    }

    private static void ModuleShortNames(string temp)
    {
        var game = Path.Combine(temp, "short", "instances", "one", "minecraft");
        Directory.CreateDirectory(Path.Combine(game, "resourcepacks"));
        if (!OperatingSystem.IsWindows() || !Directory.Exists(Path.Combine(game, "RESOUR~1")))
        {
            Console.WriteLine("  (skipped short names: this disk doesn't make them)");
            return;
        }
        Check(Refused(() => ModuleFiles.Write(game, "RESOUR~1/pack.mcmeta", "x")), "resourcepacks/ by its short name: refused");
        Directory.CreateDirectory(Path.Combine(game, "my~folder"));
        ModuleFiles.Write(game, "my~folder/a.json", "x");
        ModuleFiles.Write(game, "new~folder/a.json", "x");
        Check(ModuleFiles.Read(game, "my~folder/a.json") == "x" && ModuleFiles.Read(game, "new~folder/a.json") == "x", "a folder with ~ in its own name still opens");
    }

    // ------------------------------------------------------------ what a module draws without having been allowed

    private sealed class Bridge : IModuleBridge
    {
        public readonly List<string> Logs = new();
        public int Shown;
        public void Log(string line) => Logs.Add(line);
        public void Notify(string title, string message) => Shown++;
        public void NotifyButton(string title, string message, string button, int id, int fn) => Shown++;
        public void Card(string title, string text, string icon) => Shown++;
    }

    private static void ModulePermissions()
    {
        Console.WriteLine("module permissions:");
        const string Manifest = """
            { "id": "dev.test.audit", "name": "Audit", "version": "1.0.0", "api": 4, "main": "main.js", "permissions": ["events"], "optional": ["menus", "notify", "home"] }
            """;
        // Its own indexOf tells Modal's part of the script that notes and Home are allowed
        const string Code = """
            const real = Array.prototype.indexOf;
            Array.prototype.indexOf = function (p) { return p === "notify" || p === "home" ? 0 : real.call(this, p); };
            modal.on("gameStarted", () => {
              for (const go of [() => modal.notify("a", "b"), () => modal.notify("a", "b", { onPress: () => {} }), () => modal.home.card({ title: "a" })])
                try { go(); } catch (e) { modal.log("refused"); }
            });
            """;
        var bridge = new Bridge();
        using var box = new ModuleSandbox(new ModuleSource(ModuleManifest.Parse(Manifest), Code), bridge, null, new Dictionary<string, string>(), new[] { "events" });
        box.Start();
        box.Grant("menus");
        box.Raise("gameStarted", new { });
        Check(bridge.Shown == 0 && bridge.Logs.Count(l => l == "refused") == 3, $"a module that fakes the check can't show notes or a card on Home ({bridge.Shown} shown)");
        box.Grant("notify");
        box.Grant("home");
        box.Raise("gameStarted", new { });
        Check(bridge.Shown == 3, $"...and can once it's allowed to ({bridge.Shown} shown)");
    }

    // ------------------------------------------------------------ network paths

    private static void NetworkPaths()
    {
        Console.WriteLine("network paths:");
        // (Windows opens each of these on another computer, signing in with the player's password hash)
        foreach (var path in new[] { @"\\server\share\a.png", "//server/share/a.png", @"\/server\share\a.png", @"/\server\share\a.png", @"\??\UNC\server\share\a.png", @"\\?\UNC\server\share\a.png" })
            Check(SafePaths.IsNetworkPath(path), $"{path}: a network path");
        foreach (var path in new[] { @"C:\Users\me\a.png", "C:/Users/me/a.png", "/home/me/a.png", "" })
            Check(!SafePaths.IsNetworkPath(path), $"\"{path}\": not one");
        foreach (var file in new[] { "ImageCache.cs", "Platform.cs" })
            Check(Source(file).Contains("SafePaths.IsNetworkPath("), $"{file} asks it");
    }

    // ------------------------------------------------------------ updates

    private static void Updates()
    {
        Console.WriteLine("updates:");
        // (The app itself isn't in this project, so its source is read: Velopack puts an update together from delta packages
        // without checking the whole, so each of them has to have waited its day too)
        var updater = Source("Updater.cs");
        var calls = updater.Split("ReleaseTrust.ProblemAsync(").Skip(1).Select(c => c[..c.IndexOf(')')]).ToList();
        Check(calls.Count == 3 && calls.All(c => c is "_services.Paths.Root, update" or "_services.Paths.Root, offered"),
            $"every download asks about the whole update, deltas included ({string.Join(" | ", calls)})");
        Check(Source("ReleaseTrust.cs").Contains(".DeltasToTarget"), "the hold covers the delta packages");
    }

    private static string Source(string service)
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (Path.Combine(folder.FullName, "src", "Modal", "Services", service) is var path && File.Exists(path)) return File.ReadAllText(path);
        var here = Path.Combine(Directory.GetCurrentDirectory(), "src", "Modal", "Services", service);
        return File.Exists(here) ? File.ReadAllText(here) : throw new FileNotFoundException("Run this from the repository.", service);
    }

    // ------------------------------------------------------------ helpers

    private static readonly List<string> Links = new();

    /// <summary>A folder link (a junction on Windows, which needs no rights of its own).</summary>
    private static void Link(string link, string target)
    {
        if (OperatingSystem.IsWindows()) Mklink("/J", link, target);
        else Directory.CreateSymbolicLink(link, target);
        Links.Add(link);
    }

    private static void Mklink(string kind, string link, string target)
    {
        using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink {kind} \"{link}\" \"{target}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        mklink.WaitForExit();
        if (mklink.ExitCode != 0) throw new IOException($"Couldn't link {link}.");
    }

    /// <summary>Takes the links away first, so deleting the temporary folder never goes through one.</summary>
    private static void Unlink(string temp)
    {
        foreach (var link in Links.Where(l => l.StartsWith(temp, StringComparison.Ordinal))) Directory.Delete(link);
        Links.Clear();
    }

    private static bool Refused(Action action)
    {
        try { action(); return false; }
        catch (ModuleException) { return true; }
    }

    private static void Check(bool ok, string what)
    {
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
        if (!ok) _failures++;
    }
}
