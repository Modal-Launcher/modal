using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Modal.Core.Java;
using Modal.Core.Linux;
using Modal.Core.Minecraft;

namespace Modal.Smoke;

/// <summary>
/// How games are started on Linux, on made-up computers: folders laid out like a laptop with two graphics cards, a
/// hardened system, a Steam Deck. Runs on any system. No network needed.
/// </summary>
internal static class LinuxSmoke
{
    private static int _failures;

    private static void Check(bool ok, string what)
    {
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
        if (!ok) _failures++;
    }

    /// <summary>A computer in a temporary folder.</summary>
    private sealed class Computer : IDisposable
    {
        public readonly string Root = Directory.CreateTempSubdirectory("modal-linux-").FullName;
        public readonly Dictionary<string, string> Variables = new() { ["PATH"] = "/usr/bin:/bin", ["HOME"] = "/home/alex", ["DISPLAY"] = ":0" };
        public Architecture Processor = Architecture.X64;
        public LinuxHost Host => new(Root, n => Variables.GetValueOrDefault(n), Processor);

        public Computer File(string path, string text = "") => File(path, System.Text.Encoding.UTF8.GetBytes(text));
        public Computer File(string path, byte[] bytes)
        {
            var full = Host.At(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            System.IO.File.WriteAllBytes(full, bytes);
            return this;
        }

        public Computer Library(string path, byte machine = 62)
        {
            var elf = new byte[64];
            "\u007fELF"u8.CopyTo(elf);
            elf[18] = machine;
            return File(path, elf);
        }

        /// <param name="extra">Files only some cards have ("mem_busy_percent").</param>
        public Computer Card(int number, string slot, string vendor, string device, string driver, bool boot, params string[] extra)
        {
            var folder = $"/sys/class/drm/card{number}/device/";
            File(folder + "uevent", $"DRIVER={driver}\nPCI_CLASS=30000\nPCI_ID={vendor}:{device}\nPCI_SLOT_NAME={slot}\n");
            File(folder + "vendor", $"0x{vendor}\n").File(folder + "device", $"0x{device}\n").File(folder + "boot_vga", boot ? "1\n" : "0\n");
            foreach (var name in extra) File(folder + name, "0\n");
            Directory.CreateDirectory(Host.At($"/sys/class/drm/card{number}-HDMI-A-1"));
            return this;
        }

        public void Dispose() => Directory.Delete(Root, true);
    }

    private const string PciIds = "# a comment\n1002  Advanced Micro Devices, Inc. [AMD/ATI]\n\t164e  Raphael\n\t\t1043 8877  Not a card\n\t7480  Navi 33 [Radeon RX 7600/7600 XT/7600M XT]\n10de  NVIDIA Corporation\n\t28a0  AD107M [GeForce RTX 4060 Max-Q / Mobile]\n8086  Intel Corporation\n\ta7a0  Raptor Lake-P [Iris Xe Graphics]\n\t56a0  DG2 [Arc A770]\n";

    private static Computer Laptop() => new Computer()
        .Card(1, "0000:00:02.0", "8086", "a7a0", "i915", boot: true)
        .Card(0, "0000:01:00.0", "10de", "28a0", "nvidia", boot: false)
        .File("/proc/driver/nvidia/gpus/0000:01:00.0/information", "Model: \t\t NVIDIA GeForce RTX 4060 Laptop GPU\nIRQ:   \t\t 187\n")
        .File("/usr/share/hwdata/pci.ids", PciIds)
        .Library("/usr/lib64/libGLX_nvidia.so.0");

    private static LinuxGame Game(string window = "lwjgl-glfw:3.3.3", bool sandboxed = false, string? jvm = null) =>
        new(new[] { "com.mojang:x:1", "org.lwjgl:" + window, "org.lwjgl:lwjgl-openal:3.3.3" }, sandboxed, jvm, "/home/alex/.local/share/modal");

    public static async Task<int> RunAsync()
    {
        _failures = 0;
        Cards();
        Displays();
        Libraries();
        Overlays();
        Workarounds();
        Own();
        Javas();
        Arm();
        await Unpacking();
        return _failures;
    }

    private static void Cards()
    {
        Console.WriteLine("Graphics cards");
        using (var laptop = Laptop())
        {
            var cards = GraphicsCards.List(laptop.Host);
            Check(cards.Count == 2 && cards.Single(c => c.IsDefault) is { Name: "Intel Iris Xe Graphics", IsDedicated: false }
                  && cards.Single(c => c.IsDedicated).Name == "NVIDIA GeForce RTX 4060 Laptop GPU", "Intel and NVIDIA: " + string.Join(", ", cards.Select(c => c.Name)));
            var plan = LinuxLaunch.Plan(laptop.Host, new(), Game());
            Check(plan.Environment.GetValueOrDefault("__GLX_VENDOR_LIBRARY_NAME") == "nvidia" && plan.Environment.GetValueOrDefault("__NV_PRIME_RENDER_OFFLOAD") == "1", "by itself, the game goes to the NVIDIA card");
            Check(LinuxLaunch.Plan(laptop.Host, new() { GraphicsCard = LinuxOptions.System }, Game()).Environment.Count == 0, "left to the system: nothing is set");
            plan = LinuxLaunch.Plan(laptop.Host, new() { GraphicsCard = "0000:00:02.0" }, Game());
            Check(plan.Environment["DRI_PRIME"] == "pci-0000_00_02_0" && !plan.Environment.ContainsKey("__NV_PRIME_RENDER_OFFLOAD"), "the processor's graphics, when picked");
            plan = LinuxLaunch.Plan(laptop.Host, new() { GraphicsCard = "0000:09:00.0" }, Game());
            Check(plan.Environment.Count == 0 && plan.Notes.Count == 1, "a card that's gone: " + plan.Notes[0]);
            plan = LinuxLaunch.Plan(laptop.Host, new() { Zink = true }, Game());
            Check(plan.Environment["__GLX_VENDOR_LIBRARY_NAME"] == "mesa" && plan.Environment["MESA_LOADER_DRIVER_OVERRIDE"] == "zink" && plan.Environment["__VK_LAYER_NV_optimus"] == "NVIDIA_only", "Zink on NVIDIA: Mesa's OpenGL, NVIDIA's Vulkan");
            laptop.Variables["DRI_PRIME"] = "0";
            Check(LinuxLaunch.Plan(laptop.Host, new(), Game()).Environment.Count == 0, "the player's own DRI_PRIME is left alone");
        }
        using (var broken = Laptop())
        {
            File.Delete(broken.Host.At("/usr/lib64/libGLX_nvidia.so.0"));
            Check(LinuxLaunch.Plan(broken.Host, new(), Game()).Environment.Count == 0, "NVIDIA without its OpenGL installed: not picked");
        }
        using (var amd = new Computer().File("/usr/share/misc/pci.ids", PciIds)
                   .Card(0, "0000:03:00.0", "1002", "7480", "amdgpu", false, "mem_busy_percent", "pcie_bw")
                   .Card(1, "0000:c4:00.0", "1002", "164e", "amdgpu", true))
        {
            var cards = GraphicsCards.List(amd.Host);
            Check(cards[0] is { Name: "AMD Radeon RX 7600/7600 XT/7600M XT", IsDedicated: true } && cards[1] is { Name: "AMD Raphael", IsDedicated: false, IsDefault: true }, "two from AMD, told apart");
            var plan = LinuxLaunch.Plan(amd.Host, new() { Zink = true }, Game());
            Check(plan.Environment["DRI_PRIME"] == "pci-0000_03_00_0" && plan.Environment["MESA_VK_DEVICE_SELECT"] == "1002:7480", "the card, with OpenGL and Vulkan");
        }
        using (var desktop = new Computer().Card(0, "0000:01:00.0", "1002", "7480", "amdgpu", true, "mem_busy_percent").Card(1, "0000:00:02.0", "8086", "a7a0", "i915", false))
            Check(LinuxLaunch.Plan(desktop.Host, new(), Game()).Environment.Count == 0, "a desktop on its card already: nothing is set");
        using (var virtualMachine = new Computer().Card(0, "0000:00:02.0", "8086", "a7a0", "i915", true).Card(1, "0000:01:00.0", "10de", "28a0", "vfio-pci", false))
            Check(LinuxLaunch.Plan(virtualMachine.Host, new(), Game()).Environment.Count == 0, "a card kept for a virtual machine isn't picked");
        using (var headless = new Computer())
            Check(GraphicsCards.List(headless.Host).Count == 0 && LinuxLaunch.Plan(headless.Host, new(), Game()).Notes.Count == 0, "no card at all");
        using (var bare = new Computer().File("/proc/driver/nvidia/gpus/0000:01:00.0/information", "Model: NVIDIA T400\n").File("/sys/bus/pci/devices/0000:01:00.0/boot_vga", "1"))
            Check(GraphicsCards.List(bare.Host) is [{ Name: "NVIDIA T400", IsDefault: true }], "NVIDIA without a display entry");
    }

    private static void Displays()
    {
        Console.WriteLine("Displays");
        using var pc = new Computer { Variables = { ["WAYLAND_DISPLAY"] = "wayland-0", ["XDG_SESSION_TYPE"] = "wayland" } };
        LinuxLaunch On(LinuxDisplay display, string window, string? glfw = null) => LinuxLaunch.Plan(pc.Host, new() { Display = display, Glfw = glfw }, Game(window));
        bool IsWayland(LinuxLaunch p) => p.Environment.TryGetValue("DISPLAY", out var d) && d is null && p.Environment["SDL_VIDEO_DRIVER"] == "wayland";
        Check(On(LinuxDisplay.Automatic, "lwjgl-glfw:3.3.3").Environment.Count == 0, "automatic: Minecraft's choice");
        Check(IsWayland(On(LinuxDisplay.Wayland, "lwjgl-sdl:3.4.3-mojang")), "Wayland with SDL (26.3)");
        var newer = On(LinuxDisplay.Wayland, "lwjgl-glfw:3.4.1");
        Check(IsWayland(newer) && newer.JvmArguments.Contains("-DMC_DEBUG_PREFER_WAYLAND=true"), "Wayland with GLFW 3.4 (26.2), which would ask for X11");
        Check(IsWayland(On(LinuxDisplay.Wayland, "lwjgl-glfw:3.3.3")) && On(LinuxDisplay.Wayland, "lwjgl-glfw:3.3.3").JvmArguments.Count == 0, "Wayland with 1.21");
        Check(On(LinuxDisplay.Wayland, "lwjgl-glfw:3.2.2") is { Environment.Count: 0 } old && old.Notes.Count == 1, "1.16 stays on X11, and says so");
        pc.Library("/usr/lib/libglfw.so.3");
        Check(IsWayland(On(LinuxDisplay.Wayland, "lwjgl-glfw:3.2.2", "system")), "unless it uses the computer's own GLFW");
        Check(LinuxLaunch.Plan(pc.Host, new() { Display = LinuxDisplay.Wayland }, new(new[] { "org.lwjgl.lwjgl:lwjgl:2.9.4" }, false, null, "/x")).Environment.Count == 0, "1.12.2 stays on X11");
        var x11 = On(LinuxDisplay.X11, "lwjgl-sdl:3.4.3");
        Check(x11.Environment["SDL_VIDEO_DRIVER"] == "x11" && x11.Environment["WAYLAND_DISPLAY"] is not (null or "wayland-0") && !x11.Environment.ContainsKey("DISPLAY"), "X11 on a Wayland desktop");
        pc.Variables.Remove("DISPLAY");
        Check(On(LinuxDisplay.X11, "lwjgl-sdl:3.4.3").Environment.Count == 0, "X11 without XWayland: stays on Wayland");
        pc.Variables.Remove("WAYLAND_DISPLAY");
        pc.Variables["DISPLAY"] = ":0";
        Check(On(LinuxDisplay.Wayland, "lwjgl-sdl:3.4.3") is { Environment.Count: 0, Notes.Count: 1 }, "Wayland on an X11 desktop: stays on X11");
    }

    private static void Libraries()
    {
        Console.WriteLine("The computer's own libraries");
        using var pc = new Computer()
            .Library("/usr/lib/libglfw.so.3", machine: 3).Library("/usr/lib64/libglfw.so.3") // (32-bit in the usual place)
            .Library("/home/alex/glfw patched/libglfw.so").File("/home/alex/notes.so", "not a library");
        LinuxLaunch With(LinuxOptions options, bool sandboxed = false, string? jvm = null) => LinuxLaunch.Plan(pc.Host, options, Game(sandboxed: sandboxed, jvm: jvm));
        Check(With(new() { Glfw = "system" }).JvmArguments is ["-Dorg.lwjgl.glfw.libname=/usr/lib64/libglfw.so.3"], "GLFW, the one for this processor");
        Check(With(new() { OpenAl = "system" }) is { JvmArguments.Count: 0, Notes.Count: 1 }, "OpenAL isn't installed: the game's own");
        Check(With(new() { Sdl = "system" }) is { JvmArguments.Count: 0, Notes.Count: 0 }, "a version without SDL isn't told about it");
        var own = With(new() { Glfw = "/home/alex/glfw patched/libglfw.so" }, sandboxed: true);
        Check(own.JvmArguments.Count == 1 && own.ReadOnly is ["/home/alex/glfw patched/libglfw.so"], "a file of the player's, which the sandbox lets the game read");
        Check(With(new() { Glfw = "/home/alex/notes.so" }) is { JvmArguments.Count: 0, Notes.Count: 1 }, "a file that isn't a library");
        Check(With(new() { Glfw = "system" }, jvm: "-Xmx4G \"-Dorg.lwjgl.glfw.libname=/x/y.so\"").JvmArguments.Count == 0, "the player's own Java argument wins");
        pc.Library("/opt/sdl/libSDL3.so.0.2.10").Library("/opt/sdl/libSDL3.so.0.4.2");
        int Sdl(string file) => LinuxLaunch.Plan(pc.Host, new() { Sdl = "/opt/sdl/" + file }, Game("lwjgl-sdl:3.4.3")).JvmArguments.Count;
        Check(Sdl("libSDL3.so.0.2.10") == 0 && Sdl("libSDL3.so.0.4.2") == 1, "SDL 3.2 is too old for Minecraft, 3.4 isn't");
        pc.Processor = Architecture.Arm64;
        Check(With(new() { Glfw = "system" }).JvmArguments.Count == 0, "not another processor's");
    }

    private static void Overlays()
    {
        Console.WriteLine("GameMode and MangoHud");
        using var pc = new Computer { Variables = { ["LD_PRELOAD"] = "/steam/gameoverlayrenderer.so" } };
        var both = new LinuxOptions { GameMode = true, MangoHud = true };
        Check(LinuxLaunch.Plan(pc.Host, both, Game()) is { GameMode: false, Environment.Count: 0, Notes.Count: 2 }, "neither is installed: said, and the game starts");
        pc.Library("/usr/lib/x86_64-linux-gnu/mangohud/libMangoHud_dlsym.so").Library("/usr/lib/x86_64-linux-gnu/mangohud/libMangoHud_opengl.so").Library("/usr/lib/x86_64-linux-gnu/mangohud/libMangoHud.so")
            .Library("/usr/lib/x86_64-linux-gnu/libgamemode.so.0").File("/usr/share/dbus-1/services/com.feralinteractive.GameMode.service")
            .File("/home/alex/.config/MangoHud/MangoHud.conf", "fps_only");
        var plan = LinuxLaunch.Plan(pc.Host, both, Game());
        Check(plan.GameMode && plan.Environment["LD_PRELOAD"] == "/steam/gameoverlayrenderer.so:/usr/lib/x86_64-linux-gnu/mangohud/libMangoHud_dlsym.so:/usr/lib/x86_64-linux-gnu/mangohud/libMangoHud_opengl.so" && !plan.Environment.ContainsKey("MANGOHUD_CONFIGFILE"), "both on, beside Steam's overlay");
        plan = LinuxLaunch.Plan(pc.Host, both, Game(sandboxed: true));
        Check(!plan.Environment["LD_PRELOAD"]!.Contains("steam") && plan.Environment["MANGOHUD_CONFIGFILE"] == "/home/alex/.config/MangoHud/MangoHud.conf" && plan.ReadOnly.Contains("/home/alex/.config/MangoHud/MangoHud.conf"), "sandboxed: with the player's MangoHud settings");
        pc.Library("/usr/lib/x86_64-linux-gnu/mangohud/libMangoHud_shim.so");
        Check(LinuxLaunch.Plan(pc.Host, both, Game()).Environment["LD_PRELOAD"]!.EndsWith(":/usr/lib/x86_64-linux-gnu/mangohud/libMangoHud_shim.so"), "a newer MangoHud's one library");
        Check(!new LinuxHost(pc.Root, n => null, Architecture.X64).IsGamescope && new LinuxHost(pc.Root, n => n == "XDG_CURRENT_DESKTOP" ? "gamescope" : null).IsGamescope, "Steam Deck's Game Mode is recognized");
    }

    private static void Workarounds()
    {
        Console.WriteLine("Workarounds");
        using var pc = new Computer().File("/proc/self/mounts", "/dev/sda2 / ext4 rw 0 0\ntmpfs /tmp tmpfs rw,nosuid 0 0\ntmpfs /tmp tmpfs rw,nosuid,nodev,noexec 0 0\n/dev/sdb1 /mnt/my\\040games ext4 rw,noexec 0 0\n/dev/sda3 /tmpfiles ext4 rw 0 0\n");
        Check(pc.Host.IsNoExec("/tmp") && pc.Host.IsNoExec("/tmp/a") && !pc.Host.IsNoExec("/tmpfiles") && !pc.Host.IsNoExec("/home/alex") && pc.Host.IsNoExec("/mnt/my games/modal"), "which drives run nothing");
        Check(LinuxLaunch.Plan(pc.Host, new(), Game()).JvmArguments is ["-Djava.io.tmpdir=/home/alex/.local/share/modal/cache/tmp"], "temporary files go to Modal's folder");
        Check(LinuxLaunch.Plan(pc.Host, new(), Game(sandboxed: true)).JvmArguments.Count == 0, "a sandboxed game has its own /tmp");
        var old = new LinuxGame(new[] { "org.lwjgl.lwjgl:lwjgl:2.9.4" }, true, null, "/x");
        Check(LinuxLaunch.Plan(pc.Host, new(), old).JvmArguments is ["-DLWJGL_DISABLE_XRANDR=true"], "1.12.2 without xrandr");
        pc.File("/usr/bin/xrandr");
        Check(LinuxLaunch.Plan(pc.Host, new(), old).JvmArguments.Count == 0 && LinuxLaunch.Plan(pc.Host, new(), Game(sandboxed: true)).JvmArguments.Count == 0, "with it, and in newer versions: nothing");
    }

    private static void Own()
    {
        Console.WriteLine("The player's own variables and command");
        var (variables, wrong) = LinuxLaunch.ReadEnvironment("# for the frame rate\n\nMESA_GL_VERSION_OVERRIDE=4.6\r\n export vblank_mode=\"0\" \nEMPTY=\nA B=1\nnothing\nURL=https://a.b/?x=1&y='2'\n");
        Check(variables is [("MESA_GL_VERSION_OVERRIDE", "4.6"), ("vblank_mode", "0"), ("EMPTY", ""), ("URL", "https://a.b/?x=1&y='2'")] && wrong is ["A B=1", "nothing"], "read, and the lines that aren't one named");
        using var laptop = Laptop();
        var plan = LinuxLaunch.Plan(laptop.Host, new() { Environment = "__GLX_VENDOR_LIBRARY_NAME=mesa" }, Game());
        Check(plan.Environment["__GLX_VENDOR_LIBRARY_NAME"] == "mesa", "they win over Modal's");
        laptop.File("/usr/bin/gamescope");
        Check(LinuxLaunch.Plan(laptop.Host, new() { Wrapper = "gamescope -W 1920 \"--name=my game\" --" }, Game()).Wrapper is ["/usr/bin/gamescope", "-W", "1920", "--name=my game", "--"], "a command with its arguments");
        string? told = null;
        try { LinuxLaunch.Plan(laptop.Host, new() { Wrapper = "prime-run" }, Game()); } catch (InvalidOperationException ex) { told = ex.Message; }
        Check(told is not null, "one that isn't installed: " + told);
        var copy = new LinuxOptions { Glfw = "system" };
        var other = copy.Copy(); other.Glfw = null;
        Check(copy.Glfw == "system", "an instance's settings are its own copy");
    }

    private static void Javas()
    {
        Console.WriteLine("Java on the computer");
        using var pc = new Computer { Variables = { ["SDKMAN_DIR"] = "/home/alex/.sdk" } };
        void Java(string home, string version, string? maker = null, bool jre = false) =>
            pc.File(home + (jre ? "/jre" : "") + "/bin/java").File(home + "/release", $"JAVA_VERSION=\"{version}\"\n" + (maker is null ? "" : $"IMPLEMENTOR=\"{maker}\"\n"));
        Java("/usr/lib/jvm/java-21-openjdk-amd64", "21.0.13", "Debian");
        Java("/usr/lib64/jvm/java-17-openjdk", "17.0.12", "Red Hat, Inc.");
        Java("/opt/openjdk-bin-25.0.1", "25.0.1", "Eclipse Adoptium");
        Java("/usr/lib/jvm/java-8-oracle", "1.8.0_442", jre: true);
        Java("/home/alex/.sdk/candidates/java/21.0.2-graalce", "21.0.2", "GraalVM Community");
        Java("/home/alex/.asdf/installs/java/temurin-11", "11.0.24", "N/A");
        pc.File("/opt/firefox/bin/java").File("/usr/lib/jvm/empty/readme");
        var found = JavaFinder.Find(pc.Host);
        Check(string.Join(" ", found.Select(j => j.MajorVersion)) == "25 21 21 17 11 8", string.Join("; ", found.Select(j => $"{j.Version} {j.Maker}")));
        Check(found.All(j => File.Exists(j.Path)) && found.Single(j => j.MajorVersion == 11).Maker is null, "each with its java program");
        Check(JavaFinder.Find().All(j => File.Exists(j.Path) && j.MajorVersion > 0), $"on this computer: {string.Join(", ", JavaFinder.Find().Select(j => j.Version))}");
    }

    private static void Arm()
    {
        Console.WriteLine("ARM64");
        static ResolvedLibrary Library(string name, bool natives = false) => new(name, "/x/" + name, "https://libraries.minecraft.net/x", "ab", 1, natives, null);
        string PathOf(string path) => "/libraries/" + path;
        var today = Arm64Libraries.Swap(new[] { Library("a:b:1"), Library("org.lwjgl:lwjgl:3.4.3-mojang"), Library("org.lwjgl:lwjgl:3.4.3-mojang:natives-linux"), Library("org.lwjgl:lwjgl-freetype:3.4.3-mojang-2.15.0:natives-linux") }, PathOf);
        Check(string.Join(" ", today.Select(l => l.Name)) == "a:b:1 org.lwjgl:lwjgl:3.4.3-mojang org.lwjgl:lwjgl:3.4.3:natives-linux-arm64 org.lwjgl:lwjgl-freetype:3.4.3:natives-linux-arm64"
              && today[2].Url == "https://repo1.maven.org/maven2/org/lwjgl/lwjgl/3.4.3/lwjgl-3.4.3-natives-linux-arm64.jar", "26.4: LWJGL's ARM64 half");
        var old = Arm64Libraries.Swap(new[] { Library("org.lwjgl:lwjgl:3.2.2"), Library("org.lwjgl:lwjgl:3.2.2", true), Library("org.lwjgl:lwjgl:3.2.2") }, PathOf);
        Check(string.Join(" ", old.Select(l => l.Name)) == "org.lwjgl:lwjgl:3.2.3 org.lwjgl:lwjgl:3.2.3:natives-linux-arm64" && old.All(l => !l.IsNatives), "1.16: the first LWJGL there is for ARM64, both halves");
        Check(Arm64Libraries.ProblemOf(new[] { Library("org.lwjgl.lwjgl:lwjgl:2.9.4") }) is not null && Arm64Libraries.ProblemOf(old) is null, "1.12.2 can't, and says why");
        Check(new[] { 8, 16, 17, 21, 24, 25, 26 }.Select(AdoptiumJava.Nearest).SequenceEqual(new[] { 8, 17, 17, 21, 25, 25, 26 }), "which Java");
    }

    private static async Task Unpacking()
    {
        Console.WriteLine("Unpacking Java");
        using var pc = new Computer();
        var archive = Path.Combine(pc.Root, "java.tar.gz");
        await using (var file = File.Create(archive))
        await using (var zipped = new GZipStream(file, CompressionLevel.Fastest))
        await using (var tar = new TarWriter(zipped))
        {
            void Add(string name, string text) => tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)), Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute });
            tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "jdk-21/"));
            Add("jdk-21/bin/java", "java");
            Add("jdk-21/../../outside", "no");
            Add("jdk-21/../outside", "no");
            tar.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "jdk-21/lib/own") { LinkName = "../bin/java" });
            tar.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "jdk-21/lib/passwords") { LinkName = "/etc/passwd" });
            tar.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "jdk-21/lib/up") { LinkName = "../../outside" });
        }
        var folder = Path.Combine(pc.Root, "java");
        await AdoptiumJava.UnpackAsync(archive, folder, default);
        Check(File.ReadAllText(Path.Combine(folder, "bin", "java")) == "java", "its files, without the folder around them");
        Check(!File.Exists(Path.Combine(pc.Root, "outside")) && !Path.Exists(Path.Combine(folder, "lib", "passwords")) && !Path.Exists(Path.Combine(folder, "lib", "up")), "nothing outside its folder, no links out of it");
        if (OperatingSystem.IsLinux())
            Check(File.Exists(Path.Combine(folder, "lib", "own")) && (File.GetUnixFileMode(Path.Combine(folder, "bin", "java")) & UnixFileMode.UserExecute) != 0, "links within it, and what runs can run");
    }
}
