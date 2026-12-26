using System.IO.Compression;
using Modal.Core;
using Modal.Core.Net;
using Modal.Core.Security;
using Modal.Core.Servers;

namespace Modal.Smoke;

/// <summary>Tries what a hostile modpack, archive or server could send, and checks each is refused.</summary>
internal static class SecuritySmoke
{
    private static int _failures;

    public static int Run()
    {
        _failures = 0;
        var temp = Path.Combine(Path.GetTempPath(), "modal-security-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            Paths(temp);
            Versions(temp);
            Backups(temp);
            Downloads(temp).GetAwaiter().GetResult();
            OfflineAccounts(temp).GetAwaiter().GetResult();
            Sandbox(temp);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
        return _failures;
    }

    /// <summary>Offline accounts only with a Microsoft account proven (by Mojang's signature) to own the game.</summary>
    private static async Task OfflineAccounts(string temp)
    {
        Check(Modal.Core.Auth.AccountStore.OfflineUuid("Notch") == "b50ad385829d3141a2167e7d7539ba7f", "an offline account's UUID is the one Minecraft gives it");
        Check(Modal.Core.Auth.AccountStore.IsValidOfflineName("Steve_1") && !Modal.Core.Auth.AccountStore.IsValidOfflineName("no")
              && !Modal.Core.Auth.AccountStore.IsValidOfflineName("bad name"), "offline names are 3 to 16 letters, digits or underscores");

        var root = Path.Combine(temp, "accounts");
        Directory.CreateDirectory(root);
        var paths = new Modal.Core.ModalPaths(root);
        var store = new Modal.Core.Auth.AccountStore(paths, new Modal.Core.Auth.MicrosoftAuthService(() => null));
        Check(!(await store.CheckOwnershipAsync(CancellationToken.None)).Owned, "no Microsoft account: offline accounts aren't allowed");
        Check(await ThrowsAsync<Modal.Core.Auth.AuthException>(() => store.AddOfflineAsync("Steve", CancellationToken.None)), "...and none can be added");
        var steve = new Modal.Core.Auth.MinecraftAccount { Offline = true, Uuid = Modal.Core.Auth.AccountStore.OfflineUuid("Steve"), Username = "Steve" };
        Check(await ThrowsAsync<Modal.Core.Auth.AuthException>(() => store.GetOfflineLaunchAccountAsync(steve, CancellationToken.None)), "...or played");

        // A made-up Microsoft account and a proof signed with a key that isn't Mojang's.
        var uuid = Guid.NewGuid().ToString("N");
        var token = Modal.Core.Security.SecretProtector.Protect("x");
        File.WriteAllText(paths.AccountsFile,
            "{\"activeUuid\":\"" + uuid + "\",\"accounts\":[{\"uuid\":\"" + uuid + "\",\"username\":\"Fake\",\"refreshTokenProtected\":\"" + token + "\"}]}");
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var spki = rsa.ExportSubjectPublicKeyInfo();
        var expires = DateTimeOffset.UtcNow.AddHours(40);
        var millis = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(millis, expires.ToUnixTimeMilliseconds());
        var payload = Convert.FromHexString(uuid).Concat(millis).Concat(spki).ToArray();
        var forged = new Modal.Core.Auth.OwnershipProof(uuid, expires, Convert.ToBase64String(spki),
            Convert.ToBase64String(rsa.SignData(payload, System.Security.Cryptography.HashAlgorithmName.SHA1, System.Security.Cryptography.RSASignaturePadding.Pkcs1)));
        Check(!forged.IsSignedByMojang(), "a proof signed with any key but Mojang's is refused");
        Modal.Core.Auth.OwnershipProof.TrustLiveKeys(new[] { Convert.ToBase64String(spki) });
        Check(forged.IsSignedByMojang(), "...and the check itself works (with that key trusted for the test)");
        Modal.Core.Auth.OwnershipProof.TrustLiveKeys(Array.Empty<string>());
        new Modal.Core.Auth.OwnershipProofs { Proofs = { forged } }.Save(paths.OwnershipFile);
        var faked = new Modal.Core.Auth.AccountStore(paths, new Modal.Core.Auth.MicrosoftAuthService(() => null));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var status = await faked.CheckOwnershipAsync(limit.Token);
        Check(!status.Owned, "a made-up Microsoft account with a forged proof doesn't allow offline accounts");
        if (await Modal.Core.Net.Connectivity.IsOnlineAsync(limit.Token))
            Check(status.Why?.Contains("Offline accounts are only for when there's no internet") == true, "online, offline accounts can't be added or played");

        // Offline names are never the account in use, nor in the account menu: only Play's offline picker lists them.
        File.WriteAllText(paths.AccountsFile,
            "{\"activeUuid\":\"" + steve.Uuid + "\",\"accounts\":[{\"uuid\":\"" + steve.Uuid + "\",\"username\":\"Steve\",\"offline\":true},"
            + "{\"uuid\":\"" + uuid + "\",\"username\":\"Fake\",\"refreshTokenProtected\":\"" + token + "\"}]}");
        var mixed = new Modal.Core.Auth.AccountStore(paths, new Modal.Core.Auth.MicrosoftAuthService(() => null));
        Check(mixed.Active?.Username == "Fake", "an offline name saved as in use isn't: the Microsoft account is");
        Check(mixed.Accounts.Count == 1 && mixed.Accounts[0].Username == "Fake", "the account menu lists only Microsoft accounts");
        Check(mixed.OfflineAccounts.Count == 1 && mixed.OfflineAccounts[0].Username == "Steve", "the offline picker lists the offline name");
        mixed.SetActive(mixed.OfflineAccounts[0]);
        Check(mixed.Active?.Username == "Fake", "an offline name can't be made the account in use");
    }

    private static async Task<bool> ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); return false; }
        catch (T) { return true; }
        catch { return false; }
    }

    private static void Check(bool ok, string what)
    {
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
        if (!ok) _failures++;
    }

    /// <summary>The game sandbox's fixes: what a mod in it could otherwise do to get out, or to get at Modal's files.</summary>
    private static void Sandbox(string temp)
    {
        // The crash popup's "Turn off the sandbox" only for the helper's own error, never for words in the game's output.
        var tag = Modal.Core.Launch.GameSandbox.NewErrorTag();
        Check(Modal.Core.Launch.GameSandbox.HelperError($"[Modal sandbox {tag}] couldn't make the AppContainer", tag) == "couldn't make the AppContainer",
            "the helper's tagged error is read");
        Check(Modal.Core.Launch.GameSandbox.HelperError("[Modal sandbox] AppContainer creation failed", tag) is null,
            "an untagged \"[Modal sandbox]\" line (a mod's) isn't");
        Check(Modal.Core.Launch.GameSandbox.HelperError($"[Modal sandbox {Modal.Core.Launch.GameSandbox.NewErrorTag()}] x", tag) is null,
            "a line with another tag isn't");
        var instance = new Modal.Core.Instances.Instance(Path.Combine(temp, "instances", "sandboxed"), new Modal.Core.Instances.InstanceConfig { Name = "Sandboxed" });
        Directory.CreateDirectory(instance.GameDirectory);
        var faked = Modal.Core.Crashes.CrashAnalyzer.Analyze(new Modal.Core.Crashes.CrashInput
        {
            Instance = instance, Text = "[Modal sandbox] AppContainer creation failed: Access is denied", ExitCode = 87,
        });
        Check(faked?.Id != "sandbox-failed", "a mod printing the sandbox's words doesn't get \"Turn off the sandbox\" offered");
        var real = Modal.Core.Crashes.CrashAnalyzer.Analyze(new Modal.Core.Crashes.CrashInput
        {
            Instance = instance, Text = "", ExitCode = 87, SandboxError = "couldn't make the AppContainer",
        });
        Check(real?.Id == "sandbox-failed", "the helper's own error does");
        var wrongCode = Modal.Core.Crashes.CrashAnalyzer.Analyze(new Modal.Core.Crashes.CrashInput
        {
            Instance = instance, Text = "", ExitCode = 1, SandboxError = "couldn't make the AppContainer",
        });
        Check(wrongCode?.Id != "sandbox-failed", "...only with the helper's exit code");

        // Each instance its own home folder (one AppContainer for all, one game at a time: GameSessionManager).
        var other = new Modal.Core.Instances.Instance(Path.Combine(temp, "instances", "other"), new Modal.Core.Instances.InstanceConfig { Name = "Other" });
        var paths = new ModalPaths(temp);
        Check(Modal.Core.Launch.GameSandbox.HomeDirectory(paths, instance) != Modal.Core.Launch.GameSandbox.HomeDirectory(paths, other), "two instances get two home folders");

        // Windows: one AppContainer (one game at a time). Elsewhere one sandbox name per instance.
        var name = Modal.Core.Launch.GameSandbox.ContainerName(instance);
        var otherName = Modal.Core.Launch.GameSandbox.ContainerName(other);
        Check(OperatingSystem.IsWindows() ? name == otherName : name != otherName && name.All(char.IsAsciiLetterOrDigit),
            "the sandbox's name is the one container on Windows, one per instance elsewhere");

        // The helper's other failures: another game in the sandbox, and this launch's files.
        var busy = Modal.Core.Crashes.CrashAnalyzer.Analyze(new Modal.Core.Crashes.CrashInput
        {
            Instance = instance, Text = "", ExitCode = 88, SandboxError = "another game is already running in the sandbox",
        });
        Check(busy?.Id == "sandbox-busy" && busy.Fix.Kind == Modal.Core.Crashes.CrashFixKind.None, "another game in the sandbox is said, with no fix offered");
        var files = Modal.Core.Crashes.CrashAnalyzer.Analyze(new Modal.Core.Crashes.CrashInput
        {
            Instance = instance, Text = "", ExitCode = 89, SandboxError = "preparing the game's home folder",
        });
        Check(files?.Id == "sandbox-files" && files.Fix.Kind == Modal.Core.Crashes.CrashFixKind.ResetSandboxHome,
            "this launch's files failing offers resetting them, never turning the sandbox off");

        // Java: only a real Java installation in its bin folder, never a whole drive, profile or other folder.
        var jdk = Path.Combine(temp, "jdk");
        var exe = OperatingSystem.IsWindows() ? "java.exe" : "java";
        Directory.CreateDirectory(Path.Combine(jdk, "bin"));
        Directory.CreateDirectory(Path.Combine(jdk, "lib"));
        File.WriteAllText(Path.Combine(jdk, "bin", exe), "");
        File.WriteAllText(Path.Combine(temp, exe), "");
        var notJava = Path.Combine(temp, "stuff");
        Directory.CreateDirectory(Path.Combine(notJava, "bin"));
        File.WriteAllText(Path.Combine(notJava, "bin", exe), "");
        Check(Modal.Core.Launch.GameSandbox.JavaHome(Path.Combine(jdk, "bin", exe)) is null, "a bin folder without a Java installation around it is refused");
        File.WriteAllText(Path.Combine(jdk, "release"), "JAVA_VERSION=21");
        File.WriteAllText(Path.Combine(jdk, "lib", "modules"), "");
        Check(Modal.Core.Launch.GameSandbox.JavaHome(Path.Combine(jdk, "bin", exe)) == jdk, "a Java installation opens up that Java's folder");
        Check(Modal.Core.Launch.GameSandbox.JavaHome(Path.Combine(temp, exe)) is null, "a Java outside a bin folder is refused (it would open up its grandparent)");
        Check(Modal.Core.Launch.GameSandbox.JavaHome(Path.Combine(notJava, "bin", exe)) is null, "a java file in any other bin folder is refused (Documents/bin would open up Documents)");

        // A missing helper with the sandbox on: no game, and never quietly without the sandbox.
        try
        {
            new Modal.Core.Launch.GameLauncher(paths, null!, null!, Array.Empty<Modal.Core.Loaders.ILoaderProvider>())
                .Start(null!, null!, new Modal.Core.Launch.LaunchDefaults { Sandbox = true, SandboxHelper = null });
            Check(false, "a missing helper stops the launch");
        }
        catch (InvalidOperationException ex)
        {
            Check(ex.Message.Contains("helper"), "a missing helper stops the launch, saying why");
        }

        // NBT a mod could leave in a world: too deep, or claiming more than it holds.
        var deep = new MemoryStream();
        deep.WriteByte(10); deep.Write(new byte[2]); // root compound, no name
        for (var i = 0; i < 100_000; i++) { deep.WriteByte(9); deep.Write(new byte[2]); deep.WriteByte(9); deep.Write(new byte[] { 0, 0, 0, 1 }); }
        deep.Position = 0;
        Check(Throws<InvalidDataException>(() => Modal.Core.Util.Nbt.Read(deep)), "NBT nested 100,000 deep is refused (no stack overflow)");
        var huge = new MemoryStream(new byte[] { 10, 0, 0, 7, 0, 1, (byte)'x', 0x7f, 0xff, 0xff, 0xff, 0 });
        Check(Throws<InvalidDataException>(() => Modal.Core.Util.Nbt.Read(huge)), "an NBT array claiming 2 GB is refused before it's made");

        // Links the game makes in its folder: copies and exports never go through them.
        var game = Path.Combine(temp, "game");
        var secret = Path.Combine(temp, "accounts.json");
        File.WriteAllText(secret, "refresh token");
        Directory.CreateDirectory(Path.Combine(game, "config"));
        File.WriteAllText(Path.Combine(game, "config", "real.txt"), "settings");
        var linked = false;
        try
        {
            File.CreateSymbolicLink(Path.Combine(game, "config", "x.txt"), secret);
            linked = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine("  (skipped the file link checks: this account can't make symbolic links)");
        }
        if (linked)
        {
            Check(Modal.Core.Util.SafeFiles.IsLink(Path.Combine(game, "config", "x.txt")), "a file link is seen as one");
            var copy = Path.Combine(temp, "copy");
            Modal.Core.Util.FolderCopy.Copy(game, copy);
            Check(File.Exists(Path.Combine(copy, "config", "real.txt")) && !File.Exists(Path.Combine(copy, "config", "x.txt")),
                "copying a game folder leaves the link to Modal's logins behind");
            Check(!Modal.Core.Util.SafeFiles.FilesIn(game, recursive: true).Any(f => f.EndsWith("x.txt")), "listing a game folder's files leaves links out");
        }
        var junction = Path.Combine(game, "saves");
        if (TryJunction(junction, temp))
        {
            Check(Modal.Core.Util.SafeFiles.PassesThroughLink(game, Path.Combine(junction, "accounts.json")), "a path through a folder link the game made is seen");
            Check(!Modal.Core.Util.SafeFiles.FilesIn(game, recursive: true).Any(f => f.EndsWith("accounts.json")), "listing a game folder doesn't go into a linked folder");
            Directory.Delete(junction);
        }
        var shared = Path.Combine(temp, "shared", "saves");
        Directory.CreateDirectory(shared);
        if (TryJunction(junction, shared))
        {
            Check(!Modal.Core.Util.SafeFiles.PassesThroughLink(game, Path.Combine(junction, "level.dat"), temp), "Sync's own link to a shared pool is still followed");
            Directory.Delete(junction);
        }
        // A link that looks like Sync's but leads on through another link (to Modal's own folder).
        var hop = Path.Combine(temp, "instances", "a", "minecraft", "y");
        Directory.CreateDirectory(Path.GetDirectoryName(hop)!);
        if (TryJunction(hop, temp) && TryJunction(junction, hop))
        {
            Check(!Modal.Core.Util.SafeFiles.IsSyncLink(junction, temp), "a link into another instance that leads on elsewhere isn't Sync's");
            Check(Modal.Core.Util.SafeFiles.PassesThroughLink(game, Path.Combine(junction, "accounts.json"), temp), "...so a path through it is seen as a link");
            Check(Modal.Core.Util.SafeFiles.OpenRead(game, Path.Combine(junction, "accounts.json"), temp) is null, "...and nothing is read through it");
            Directory.Delete(junction);
        }
        if (Directory.Exists(hop)) Directory.Delete(hop); // a link back up: Windows won't delete it with the whole folder
        var pool = Path.Combine(temp, "instances", "b", "minecraft", "saves");
        Directory.CreateDirectory(pool);
        if (TryJunction(junction, pool))
        {
            Check(Modal.Core.Util.SafeFiles.IsSyncLink(junction, temp), "a link to another instance's same folder is Sync's");
            Directory.Delete(junction);
        }

        // Files dropped on an instance whose shader packs are shared: into Sync's folder, but not into one the game linked.
        var dropped = Path.Combine(temp, "Drop me.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(dropped, System.IO.Compression.ZipArchiveMode.Create)) zip.CreateEntry("shaders/final.fsh");
        var synced = new Modal.Core.Instances.Instance(Path.Combine(temp, "instances", "drops"),
            new() { Name = "Drops", GameVersion = "1.21.1", Loader = Modal.Core.Loaders.LoaderType.Fabric, LoaderVersion = "0.16.0" });
        var packs = Path.Combine(synced.GameDirectory, "shaderpacks");
        var sharedPacks = Path.Combine(temp, "shared", "shaderpacks");
        var elsewhere = Path.Combine(temp, "elsewhere");
        Directory.CreateDirectory(synced.GameDirectory);
        Directory.CreateDirectory(sharedPacks);
        Directory.CreateDirectory(elsewhere);
        if (TryJunction(packs, sharedPacks))
        {
            var result = Modal.Core.Mods.ContentFiles.Add(synced, new[] { dropped }).Single();
            Check(result.Problem is null && File.Exists(Path.Combine(sharedPacks, "Drop me.zip")), $"a shader pack dropped on an instance goes into the shader packs it shares ({result.Problem})");
            Directory.Delete(packs);
        }
        if (TryJunction(packs, elsewhere))
        {
            var result = Modal.Core.Mods.ContentFiles.Add(synced, new[] { dropped }).Single();
            Check(result.Problem is not null && !Directory.EnumerateFileSystemEntries(elsewhere).Any(), "...but not into a folder the game linked elsewhere");
            Directory.Delete(packs);
        }

        // Writing in a game folder: never into a folder the game linked elsewhere, and never through a file link.
        var linkedConfig = Path.Combine(game, "defaultconfigs");
        var outside = Path.Combine(temp, "outside");
        Directory.CreateDirectory(outside);
        if (TryJunction(linkedConfig, outside))
        {
            Check(Throws<IOException>(() => Modal.Core.Util.SafeFiles.WriteAllText(game, Path.Combine(linkedConfig, "a.txt"), "x")) && !File.Exists(Path.Combine(outside, "a.txt")),
                "nothing is written into a folder the game linked elsewhere");
            Directory.Delete(linkedConfig);
        }
        Modal.Core.Util.SafeFiles.WriteAllText(game, Path.Combine(game, "options.txt"), "fov:70");
        Check(File.ReadAllText(Path.Combine(game, "options.txt")) == "fov:70" && !Directory.EnumerateFiles(game, "*.modal-tmp").Any(),
            "a game file is written whole, with no temporary file left");
        if (linked)
        {
            var linkFile = Path.Combine(game, "servers.dat");
            File.CreateSymbolicLink(linkFile, secret);
            Modal.Core.Util.SafeFiles.WriteAllText(game, linkFile, "servers");
            Check(File.ReadAllText(secret) == "refresh token" && !Modal.Core.Util.SafeFiles.IsLink(linkFile) && File.ReadAllText(linkFile) == "servers",
                "a link the game left where Modal writes is replaced, not written through");
            Check(Modal.Core.Util.SafeFiles.OpenRead(game, Path.Combine(game, "config", "x.txt")) is null, "a file link isn't opened for reading");
        }
        var big = Path.Combine(game, "big.txt");
        File.WriteAllBytes(big, new byte[2048]);
        Check(Throws<InvalidDataException>(() => Modal.Core.Util.SafeFiles.ReadAllBytes(game, big, 1024)), "a game file larger than allowed is refused as it's read");
        Check(Modal.Core.Util.SafeFiles.ReadAllBytes(game, big, 4096)?.Length == 2048, "...and read whole when it fits");

        // Sync only shares a source's real folder: not one its game turned into a link (into another instance's own
        // folder, say), however many links deep.
        var roots = new[] { Path.Combine(temp, "instances"), Path.Combine(temp, "shared") };
        var realSaves = Path.Combine(temp, "instances", "src", "minecraft", "saves");
        Directory.CreateDirectory(realSaves);
        Check(Modal.Core.Instances.InstanceSync.TrustedSharedFolder(realSaves, roots) is not null, "Sync shares a source's real folder");
        var victim = Path.Combine(temp, "instances", "victim");
        Directory.CreateDirectory(victim);
        var linkedSaves = Path.Combine(temp, "instances", "evil", "minecraft", "saves");
        Directory.CreateDirectory(Path.GetDirectoryName(linkedSaves)!);
        if (TryJunction(linkedSaves, victim))
        {
            Check(Modal.Core.Instances.InstanceSync.TrustedSharedFolder(linkedSaves, roots) is null,
                "...but not a source folder its game linked into another instance's own folder");
            Directory.Delete(linkedSaves);
        }

        // A version-switch record can't move anything over instance.json (one a game got into the instance folder).
        var forged = new Modal.Core.Instances.Instance(Path.Combine(temp, "instances", "forged"), new Modal.Core.Instances.InstanceConfig { Name = "Forged", Sandbox = true });
        Directory.CreateDirectory(forged.GameDirectory);
        File.WriteAllText(forged.ConfigPath, "{\"Name\":\"Forged\",\"Sandbox\":true}");
        File.WriteAllText(Path.Combine(forged.Directory, "payload.json"), "{\"Name\":\"Forged\",\"Sandbox\":false}");
        File.WriteAllText(Path.Combine(forged.Directory, "version-switch.json"),
            "{\"Kept\":\"other\",\"Moves\":[[\"instance.json\",\"payload.json\"]]}");
        Modal.Core.Instances.InstanceVersions.Repair(forged);
        Check(File.ReadAllText(forged.ConfigPath).Contains("\"Sandbox\":true"), "a forged version-switch record doesn't replace instance.json");

        // The helper declining (91) never offers turning the sandbox off; its "can't run here" (87) does, for this
        // instance only.
        var refused = Modal.Core.Crashes.CrashAnalyzer.Analyze(new Modal.Core.Crashes.CrashInput
        {
            Instance = instance, Text = "", ExitCode = 91, SandboxError = "abstract sockets a game could reach",
        });
        Check(refused?.Id == "sandbox-refused" && refused.Fix.Kind == Modal.Core.Crashes.CrashFixKind.None, "the sandbox declining doesn't offer turning it off");
        Check(real?.Fix.ButtonText.Contains("this instance") == true, "turning the sandbox off is offered for the failing instance only");
    }

    private static bool TryJunction(string link, string target)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
                mklink.WaitForExit();
                return mklink.ExitCode == 0;
            }
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
        catch { return false; }
    }

    private static void Paths(string temp)
    {
        var root = Path.Combine(temp, "instances");
        Check(SafePaths.IsInside(Path.Combine(root, "a", "b.jar"), root), "a file in the folder is inside");
        Check(!SafePaths.IsInside(root, root), "the folder itself isn't inside itself");
        Check(!SafePaths.IsInside(root + "-evil" + Path.DirectorySeparatorChar + "x", root), "a sibling sharing the name's start isn't inside");
        Check(!SafePaths.IsInside(Path.Combine(root, "..", "x"), root), "\"..\" climbs out");
        foreach (var bad in new[] { "", ".", "..", "a/b", "a\\b", "C:", "con:x", "x.", "x ", "a?b" })
            Check(!SafePaths.IsSafeName(bad), $"name \"{bad}\" is refused");
        foreach (var good in new[] { "world", "world_nether", "My World (2)", "level.dat_old" })
            Check(SafePaths.IsSafeName(good), $"name \"{good}\" is allowed");
    }

    private static void Versions(string temp)
    {
        foreach (var good in new[] { "1.21.1", "0.16.9", "47.2.0", "21.1.72-beta", "1.20.1-forge-47.2.0", "24w14a", "1.14 Pre-Release 2",
                     "b1.1_01", "rd-132211", "fabric-loader-0.16.9-1.21.1", "quilt-loader-0.27.1-beta.1-1.21", "1.7.10-10.13.4.1614-1.7.10" })
            Check(SafePaths.IsSafeVersion(good), $"version \"{good}\" is allowed");
        foreach (var bad in new[] { "", "..", "../../x", "1.21/../../x", "1.21\\..\\x", "C:\\x", "1.21?x=1", "1.21#x", "%2e%2e", "/1.21", "1.21." })
            Check(!SafePaths.IsSafeVersion(bad), $"version \"{bad}\" is refused");

        var paths = new ModalPaths(temp);
        Check(Throws(() => paths.VersionJson("../../evil")), "a version folder can't be outside versions/");
        Check(paths.VersionJson("1.21.1").StartsWith(paths.Versions, StringComparison.Ordinal), "a plain version's folder is in versions/");
    }

    private static void Backups(string temp)
    {
        var dir = Path.Combine(temp, "servers", "test");
        var outside = Path.Combine(temp, "servers", "keep-me");
        Directory.CreateDirectory(Path.Combine(dir, "world"));
        Directory.CreateDirectory(Path.Combine(dir, "mods"));
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(dir, "world", "level.dat"), "old");
        File.WriteAllText(Path.Combine(dir, "mods", "mod.jar"), "mod");
        File.WriteAllText(Path.Combine(outside, "precious.txt"), "keep");
        var server = new ManagedServer(dir, new ServerConfig());

        string Zip(string name, params (string Entry, string Text)[] files)
        {
            var path = Path.Combine(temp, name + ".zip");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var (entry, text) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
                writer.Write(text);
            }
            return path;
        }

        bool Restores(string zip)
        {
            try
            {
                ServerData.RestoreBackup(server, new ServerBackup("b", zip, 0, DateTime.Now));
                return true;
            }
            catch (InvalidDataException)
            {
                return false;
            }
        }

        Check(!Restores(Zip("climb", ("world/level.dat", "x"), ("../keep-me/precious.txt", "gone"))), "a backup with \"../\" is refused");
        Check(!Restores(Zip("rooted", ("world/level.dat", "x"), ("/etc/x", "x"))), "a backup with \"/\" is refused");
        Check(!Restores(Zip("drive", ("world/level.dat", "x"), ("C:/x/y", "x"))), "a backup with a drive is refused");
        Check(!Restores(Zip("loose", ("world/level.dat", "x"), ("server.jar", "x"))), "a backup with a file at the top is refused");
        Check(!Restores(Zip("mods", ("world/level.dat", "x"), ("mods/evil.jar", "x"))), "a backup with a folder that isn't a world is refused");
        Check(File.ReadAllText(Path.Combine(outside, "precious.txt")) == "keep" && File.Exists(Path.Combine(dir, "mods", "mod.jar"))
              && File.ReadAllText(Path.Combine(dir, "world", "level.dat")) == "old", "nothing was deleted by the refused backups");
        Check(Restores(Zip("good", ("world/level.dat", "new"), ("world/region/r.0.0.mca", "r"))), "a real backup restores");
        Check(File.ReadAllText(Path.Combine(dir, "world", "level.dat")) == "new", "and its world is back");

        File.WriteAllText(server.PropertiesPath, "level-name=..\n");
        Check(!ServerData.WorldFolders(server).Any(), "level-name \"..\" names no world folders");
    }

    private static async Task Downloads(string temp)
    {
        foreach (var url in new[] { "file:///C:/Windows/win.ini", "ftp://example.com/x.jar", @"\\server\share\x.jar" })
        {
            var refused = false;
            try
            {
                await Downloader.DownloadFileAsync(new DownloadItem(url, Path.Combine(temp, "dl.jar")));
            }
            catch (IOException ex) when (ex.Message.Contains("HTTPS"))
            {
                refused = true;
            }
            Check(refused && !File.Exists(Path.Combine(temp, "dl.jar")), $"download from {url} is refused");
        }

        // The CurseForge key goes only to CurseForge's file servers, over HTTPS.
        var keyBefore = Downloader.CurseForgeApiKey;
        Downloader.CurseForgeApiKey = () => " test-key ";
        try
        {
            foreach (var url in new[] { "https://edge.forgecdn.net/files/1/2/a.jar", "https://mediafilez.forgecdn.net/files/1/2/a.jar", "https://forgecdn.net/a.jar" })
                Check(Downloader.CurseForgeKeyFor(url) == "test-key", $"the CurseForge key is sent to {url}");
            foreach (var url in new[]
            {
                "http://edge.forgecdn.net/files/1/2/a.jar", "https://forgecdn.net.example.com/a.jar", "https://evilforgecdn.net/a.jar",
                "https://cdn.modrinth.com/data/a.jar", "https://api.curseforge.com/v1/mods", "https://example.com/?u=edge.forgecdn.net",
            })
                Check(Downloader.CurseForgeKeyFor(url) is null, $"the CurseForge key isn't sent to {url}");
            Downloader.CurseForgeApiKey = () => "  ";
            Check(Downloader.CurseForgeKeyFor("https://edge.forgecdn.net/a.jar") is null, "no key header when no key is set");
        }
        finally
        {
            Downloader.CurseForgeApiKey = keyBefore;
        }
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (InvalidDataException)
        {
            return true;
        }
    }
}
