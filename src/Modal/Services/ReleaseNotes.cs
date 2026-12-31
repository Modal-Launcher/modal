using Velopack;

namespace Modal.Services;

/// <summary>One part of a version's changelog: "Instances", and what changed there.</summary>
public sealed record ReleaseChanges(string Title, IReadOnlyList<string> Items);

/// <summary>
/// What a version of Modal brought, shown in Modal itself (<see cref="ViewModels.Dialogs.WhatsNewViewModel"/>): it comes
/// with the version, so it needs no connection. A release adds itself at the top of <see cref="All"/>.
/// </summary>
/// <param name="Version">The version in full ("2.0.0", or "2.0.0-dev.1" for a development build).</param>
/// <param name="Name">How it's called ("Modal 2.0").</param>
/// <param name="Released">The day it came out.</param>
/// <param name="Description">What it is, a paragraph each.</param>
/// <param name="Changes">Everything that changed, by part of Modal.</param>
/// <param name="Video">The ID of a YouTube video about it, shown above the description.</param>
public sealed record ReleaseNotes(string Version, string Name, DateTime Released, IReadOnlyList<string> Description, IReadOnlyList<ReleaseChanges> Changes, string? Video = null)
{
    /// <summary>Newest first.</summary>
    public static IReadOnlyList<ReleaseNotes> All { get; } = new ReleaseNotes[]
    {
        new("2.1.1", "Modal 2.1.1", new DateTime(2027, 1, 1),
            new[]
            {
                "Modal now asks you to agree to its Terms of Use before you can use it.",
                "If Modal is new on your PC, the Terms are the first step of the welcome tour. If you updated from an older version, a pop-up asks when Modal opens. It shows the full text, with a short summary above it, and you can read all of it without a connection.",
                "The pop-up comes back after every update, even when the Terms stay the same. From the next update on, it also says whether they changed since you last agreed, and lists what's different.",
                "The Terms are the ones on modallauncher.com/terms. This update doesn't change them. If you're not an adult, a parent or guardian has to read them and agree for you. If you don't want to agree, you can close Modal, and your instances and worlds stay on your PC.",
                "Modal remembers which version of the Terms you agreed to, and when. It keeps that on your PC and doesn't send it to us.",
            },
            new ReleaseChanges[]
            {
                new("Terms of Use", new[]
                {
                    "The welcome tour starts with the Terms. You can go on to the other steps once you've agreed.",
                    "After each update, Modal asks again before you can use it.",
                    "Games don't start until you've agreed. If you opened Modal with an install link, it waits and opens afterwards.",
                    "Settings has the Terms under About, with their version and the day you agreed.",
                    "The step and the pop-up are translated into all 17 languages. The Terms themselves are in English.",
                }),
                new("Other changes", new[]
                {
                    "In descriptions of mods and modpacks, a new line no longer starts with an extra space.",
                }),
            }),
        new("2.1.0", "Modal 2.1", new DateTime(2026, 12, 26),
            new[]
            {
                "Modal 2.1 checks what you install for known malware, and fixes shader packs that you drag into a game or an instance. It also brings the game sandbox up to date.",
                "Modal 2.0 looked for malware when you started a game. Now it also looks when you click Install. If Modgrade has found malware in something, Modal doesn't install it, and a pop-up says what the malware does and links to Modgrade's report. That goes for mods, modpacks, resource packs, shaders, data packs, worlds and server plugins, and for updates, install links and mod lists from friends too.",
                "Sometimes a mod is fine but needs another one that's on Modgrade's list. Modal then installs neither, and tells you which one it was. It also looks at the files inside a modpack before it makes the instance.",
                "The check uses a copy of Modgrade's list on your PC, so nobody is told what you install. It can't find malware that hasn't been reported yet. Files you drag in yourself are checked when the game starts, as before.",
                "If you use the sandbox on Windows, you may have dragged a shader pack into the shader pack folder and found that the game couldn't open it. Windows keeps a file's old permissions when you move it, and those kept the sandboxed game out until you restarted it. The sandbox now corrects them when the file arrives. This works for resource packs, mods and worlds as well.",
                "Dropping a shader pack on an instance in Modal didn't work either if your instances share their shader packs through Sync. Modal thought a game had made the link to the shared folder, and refused the file. The Content and Files tabs now accept it.",
                "Modal's sandbox is based on the one Modrinth makes, and we moved to its newest version. It fixes some Forge versions that didn't start. On Windows, VR mods like Vivecraft can read your VR settings, and mods can open a folder or show a file in Explorer.",
                "While we were at it, we found that a sandboxed game on Windows could see files that another instance's game had left in a folder they share. Modal now empties that folder before each game. The sandbox is still off unless you turn it on in Settings.",
            },
            new ReleaseChanges[]
            {
                new("Malware", new[]
                {
                    "Modal doesn't install anything that's on Modgrade's malware list. A pop-up says what the malware does, with a link to the report.",
                    "If a mod needs one that's on the list, neither is installed.",
                    "A modpack with a file from the list isn't installed. Modal checks this before it makes the instance.",
                    "Updates, install links, mod lists from friends and downloads by modules are checked too.",
                    "Modal gets the list when you open Discover. If it has never been able to download it, installs aren't checked, and it tries again when you start a game.",
                }),
                new("Shader packs and other files", new[]
                {
                    "With the sandbox on in Windows, files you move into a running game's folders can be read right away. You had to restart the game before.",
                    "You can drop shader packs and resource packs on an instance that shares them through Sync.",
                }),
                new("Sandbox", new[]
                {
                    "It's based on the newest version of Modrinth's sandbox.",
                    "Some Forge versions that didn't start in the sandbox do now.",
                    "VR mods can read your VR settings on Windows.",
                    "Mods can open folders and show files in Explorer.",
                    "It changes fewer Windows permissions when a game starts.",
                    "A game can't see files that another instance's game left in the sandbox's shared folder.",
                }),
                new("Other changes", new[]
                {
                    "Escape closes a pop-up that opens right after you click Install. It did nothing before.",
                }),
            }),
        new("2.0.0", "Modal 2.0", new DateTime(2026, 12, 24),
            new[]
            {
                "Modal 2.0 adds instance categories, mod lists you can share with friends, offline play and a malware check. Your instances, worlds, skins and accounts carry over from 1.4. This text describes everything that's new since then.",
                "Modal can import instances from Prism Launcher. Choose it from the New menu on the Instances page, or in the welcome tour if you have Prism on your PC. It copies the worlds, mods, settings, icons and play time, sets up the same mod loader, and turns Prism's groups into categories. Prism keeps its own copies, and Modal doesn't change anything in its folder.",
                "You can sort the Instances page with categories. Add one from the New menu and drag instances into it. Everything on the page can be dragged into a different order too. When you make an instance, you now pick the mod loader from a list, and there's a short explanation if you don't know what a loader is.",
                "The Settings tab of an instance can switch it to another mod loader, or to another version of the same one. Modal checks your mods first and shows you which of them exist for the new loader. It keeps the old files in case you want to switch back. If you install a different version of a modpack you already have, Modal asks whether to put it in that instance or make a new one.",
                "There's a Share button beside Play. It gives you a link to your mod list that you can send to a friend. Their Modal then sets up an instance with the same mods and versions, or adds the mods to an instance they have. If you change your mods later, they see the differences the next time they play and decide whether to take them. You can leave mods out of the list and stop sharing whenever you want. Mods have to come from Modrinth or CurseForge for this to work. The list is encrypted on your PC, so Modal's sync server can't read it.",
                "Modal works offline now. You need to have signed in once with a Microsoft account that owns Minecraft: Java Edition, and Modal has to go online at least every two weeks to check it.",
                "Before a game starts, Modal compares its files with a list of known Minecraft malware kept by Modgrade. If a file is on it, the game won't start and Modal offers to delete the file. Modal downloads the full list and checks it on your PC, so your mods aren't sent to anyone. Malware that hasn't been reported yet won't be found this way.",
                "Before the release we went through Modal looking for security holes and for ways to lose your data, and fixed what we found. Modal now asks before it throws away edits to a file or a skin you haven't saved, and before it saves over a file that Minecraft or a mod has changed in the meantime. Updates, version switches and snapshots that stop halfway no longer take your mods or worlds with them.",
                "Fabric shows an error window when it can't start a game, usually because a mod is missing or doesn't match. If Modal recognizes the problem, it closes that window and shows its own, with a button that fixes it. There's a switch for this in Settings if you prefer Fabric's.",
                "For Paper and Purpur servers, there's a Plugins tab in Discover. It installs plugins from Modrinth for your server's version, including the plugins they need. You can also give a server a picture, which other players see in their server list.",
                "Modules can add tabs, menu entries and other parts to Modal's pages. If you don't want one of those parts, you can hide it. Modal lists a module's permissions before you add it, and you can say no to the optional ones. If we've checked a module, it has a verified badge. We took the five modules from 1.4 out of Discover, but if you had one, it's still there.",
                "Screenshots can be sorted into categories by dragging, and filtered by instance, category or date. Ctrl+click and Shift+click select more than one. Sorting them in Modal doesn't move the files.",
                "The character on the Skins page walks, and its cape swings as it goes. Skins in your library walk while the mouse is over them.",
                "We redid all of Modal's pop-ups. They have the same sizes and buttons, and they scroll if your window is small. Many of them have a drawing that shows what a button will do, using your own instance or skin. Icons in the sidebar move a little when you point at them. If you don't like the movement, turn on Reduce motion in Settings.",
                "Until 26 December, Modal's built-in themes are green and gold for Christmas, and there are trees in the sidebar. If you made your own theme, it doesn't change. The switch for this is in Settings, under Seasonal events. The Christmas colors are in the theme editor too, so you can use them in July.",
                "On Linux, Settings has a new page. You can pick a graphics card there, choose between Wayland and X11, and switch on GameMode, MangoHud or Zink. It also has environment variables, a command to start the game through, and the option to use your distribution's GLFW, SDL or OpenAL. You can set all of this for a single instance as well. Laptops with two graphics cards use the faster one for games. We also fixed games not starting when /tmp is mounted noexec, and Minecraft 1.12.2 and older not starting without xrandr.",
                "We've only tried the Linux settings in a virtual machine, so we don't know yet how they do on real NVIDIA and AMD cards or on a Steam Deck. Modal for Linux needs an x86-64 processor.",
                "There's a Mac version for the first time, for macOS 12 and newer, on Apple silicon and Intel. We don't have a Mac, so nobody has tested it. It may not even open. If you try it, please tell us what happened on Discord or GitHub. macOS will block it the first time, because Apple hasn't notarized it, and you'll have to allow it in System Settings, under Privacy & Security. On Apple silicon, Minecraft 1.18.2 and older need Rosetta. The game sandbox doesn't work on Macs.",
                "Modal used to install updates by itself. Now it tells you in the sidebar and waits until you click Update. If an update fixes a serious security problem, we can mark it critical, and then Modal still downloads it and asks you to install it before you can go on.",
                "Videos in mod descriptions play in YouTube's own player now. Modal used to draw its own controls over them, which YouTube's rules don't allow.",
            },
            new ReleaseChanges[]
            {
                new("Instances", new[]
                {
                    "You can make categories from the New menu and drag instances into them. Move to in an instance's menu does the same.",
                    "Instances and categories can be dragged into any order.",
                    "When you make an instance, you pick the mod loader from a list that explains what loaders are.",
                    "An instance can switch to another mod loader or loader version from its Settings tab. You see which mods have a version for the new loader first, and the old files are kept.",
                    "Vanilla instances don't offer shaders anymore, because shaders need a mod.",
                    "A modpack is installed in its newest version for the newest Minecraft it supports.",
                    "If you install another version of a modpack you have, Modal asks whether it goes into that instance or a new one.",
                    "Import from Prism Launcher in the New menu copies instances with their worlds, mods, settings, icons and play time. Prism's groups become categories.",
                }),
                new("Playing", new[]
                {
                    "You can play offline for two weeks after Modal was last online, with your account's name or an offline name.",
                    "Modal checks a game's files against Modgrade's malware list before each start. The check runs on your PC.",
                    "When Modal knows why a Fabric game can't start, it shows its own explanation and fix in place of Fabric's error window. There's a switch for it in Settings.",
                }),
                new("Sharing with friends", new[]
                {
                    "The Share button beside Play copies a link to an instance's mods. You can add a note, and leave out mods like a minimap.",
                    "Opening the link shows the mods and adds an instance with them. They can also go into an instance your friend already has.",
                    "If the link doesn't open Modal, copy it and press Ctrl+V in Modal, or use Join a friend in the New menu.",
                    "When the shared mods have changed, Modal lists the differences before you play. Your old mods are kept.",
                    "It works with mods from Modrinth and CurseForge. The list is encrypted before it leaves your PC.",
                }),
                new("Modules", new[]
                {
                    "The five modules from 1.4 were taken out of Discover. If you had added one, you still have it.",
                    "Modules can add tabs, menu entries and parts to Modal's pages, and you can hide each of them.",
                    "You see a module's permissions before you add it, and can turn off the optional ones.",
                    "Modules we've checked have a verified badge.",
                    "A module's page can have an animated icon in the sidebar.",
                    "Discover gets its list of modules from Modal's GitHub, so new ones appear without an update. The Modules tab is hidden while that list is empty.",
                }),
                new("Servers", new[]
                {
                    "Discover has a Plugins tab for Paper and Purpur servers. It installs the file for your server's version and the plugins it depends on.",
                    "A server's icon is a letter, or a picture you choose. Minecraft's server list can show the picture too.",
                }),
                new("Skins", new[]
                {
                    "The character on the Skins page walks, and its cape moves.",
                    "Skins in the library walk while the mouse is over them.",
                }),
                new("Screenshots", new[]
                {
                    "You can drag screenshots into categories. The files stay in the instance's folder.",
                    "Categories can be put side by side, and you can change how wide they are.",
                    "The page can be filtered by instance, category and date.",
                    "Ctrl+click and Shift+click select several screenshots.",
                    "Placeholders show where the screenshots will be while the page loads.",
                }),
                new("Look and feel", new[]
                {
                    "Icons in the sidebar are animated. Reduce motion turns that off, along with the walking skins.",
                    "Pop-ups that ask a question have a drawing of what will happen. It starts when you point at the button.",
                    "Pop-ups scroll in a small window, and Tab stays inside the open one.",
                    "Buttons have the same sizes and colors on every page.",
                    "We adjusted the colors of the built-in themes, and of themes made from a single color.",
                    "What's new opens in Modal. It used to open the website.",
                    "The built-in themes have Christmas colors from 20 to 26 December. You can turn it off in Settings, under Seasonal events.",
                }),
                new("Linux", new[]
                {
                    "Settings has a Linux page with the graphics card, Wayland or X11, GameMode, MangoHud, Zink, the system's GLFW, SDL and OpenAL, environment variables and a start command. An instance can have its own settings.",
                    "Games use the dedicated card on laptops with two graphics cards.",
                    "Minecraft 1.19 and newer can run on Wayland, in the sandbox too.",
                    "Games start when /tmp is mounted noexec.",
                    "Minecraft 1.12.2 and older start without xrandr.",
                    "Menus and tooltips open inside Modal's window in the Steam Deck's Game Mode. We haven't tried this on a Steam Deck.",
                    "Show in folder selects the file.",
                }),
                new("macOS", new[]
                {
                    "There's a Mac version for Apple silicon and Intel, for macOS 12 and newer. Nobody has tested it on a Mac yet.",
                    "Minecraft 1.18.2 and older need Rosetta on Apple silicon. Modal tells you how to install it.",
                    "Deleted worlds and screenshots go to the Trash.",
                }),
                new("Security", new[]
                {
                    "A module can't reach files outside the instance it's allowed to use by going through a link in that folder.",
                    "Modal doesn't open network paths that a file or a link gives it. On Windows, opening one can send your password hash to another computer.",
                    "Every part of an update waits a day before it's installed. Smaller update packages could skip that wait before.",
                }),
                new("Your data", new[]
                {
                    "Closing a file or a skin with unsaved changes asks you first, and so does restarting Modal for an update.",
                    "If Minecraft or a mod changed a config file while you had it open, Modal asks before saving over it.",
                    "A mod update, a version switch or a snapshot that's interrupted can be finished or undone without losing files.",
                    "Turning on sync while a game is running doesn't replace that instance's own files.",
                    "Editing one value in a JSON or YAML config keeps the comments and the rest of the file.",
                }),
                new("Updates", new[]
                {
                    "Modal tells you about a new version in the sidebar and waits for you to click Update.",
                    "Critical security updates still download by themselves. You have to install one before you can use Modal again.",
                }),
                new("Other changes", new[]
                {
                    "YouTube videos play in YouTube's own player, one at a time, and stop when you leave the page. A button under the video has the links to YouTube.",
                    "The Windows installer is about a quarter smaller. It shows how much space Modal needs.",
                    "A crash or a full disk can't leave Modal's files half written anymore.",
                }),
            }, Video: "K-VQ7KPzPR4"),
    };

    /// <summary>The notes for a version: its own, or the newest from before it (a small fix has none of its own).</summary>
    public static ReleaseNotes? For(string version)
        => SemanticVersion.TryParse(version.TrimStart('v', 'V'), out var wanted)
            ? All.FirstOrDefault(n => SemanticVersion.Parse(n.Version) <= wanted)
            : null;
}
