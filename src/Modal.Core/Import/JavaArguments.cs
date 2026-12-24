using System.Text;

namespace Modal.Core.Import;

/// <summary>
/// The Java arguments written in an instance of another launcher. They can be a pack author's as well as the player's, so
/// the ones that start a program, load code from a file or let other programs into the game stay behind. The ones about
/// memory, the garbage collector or a mod's own settings come along.
/// </summary>
internal static class JavaArguments
{
    /// <summary>How arguments that run or load something start (with the last one, another program does, over the network too).</summary>
    private static readonly string[] Loading =
    {
        "-javaagent", "-agentlib", "-agentpath", "-Xrun", "-Xbootclasspath", "-XX:OnError", "-XX:OnOutOfMemoryError", "-XX:Flags", "-XX:VMOptionsFile",
        "-Djava.system.class.loader", "-Djava.library.path", "-Dsun.boot.library.path", "-Djava.ext.dirs", "-Djava.endorsed.dirs",
        "-Dorg.lwjgl.librarypath", "-Dorg.lwjgl.libname", "-Dorg.lwjgl.glfw.libname", "-Dorg.lwjgl.openal.libname", "-Dorg.lwjgl.opengl.libname",
        "-Djna.library.path", "-Djna.boot.library.path", "-Dfabric.addMods", "-Dloader.addMods",
        "-Dlog4j.configurationFile", "-Dlog4j2.configurationFile", "-Dcom.sun.management",
    };

    /// <summary>The same, as whole words with what they load behind them ("-cp some.jar").</summary>
    private static readonly HashSet<string> LoadingNext = new(StringComparer.Ordinal)
    {
        "-cp", "-classpath", "--class-path", "-jar", "-p", "--module-path", "--upgrade-module-path", "--patch-module", "-m", "--module", "--source",
    };

    /// <summary>Harmless ones that have something behind them too ("--add-opens java.base/java.lang=ALL-UNNAMED").</summary>
    private static readonly HashSet<string> OthersNext = new(StringComparer.Ordinal)
    {
        "--add-opens", "--add-exports", "--add-reads", "--add-modules", "--limit-modules", "--enable-native-access",
    };

    /// <summary>What comes along, written the way Modal reads it (null when it's nothing), and how many stay behind.</summary>
    public static (string? Text, int LeftOut) Take(string? text)
    {
        var taken = new List<string>();
        var leftOut = 0;
        var all = Split(text ?? "");
        for (var i = 0; i < all.Count; i++)
        {
            var name = all[i];
            var parts = new List<string> { name };
            if ((LoadingNext.Contains(name) || OthersNext.Contains(name)) && i + 1 < all.Count) parts.Add(all[++i]);
            var loads = LoadingNext.Contains(name.Split('=')[0]) || Loading.Any(l => name.StartsWith(l, StringComparison.Ordinal));
            // Without a dash Java takes it for the program to run; and Modal has no way to write one with a quote in it
            if (loads || name[0] != '-' || parts.Any(p => p.Contains('"'))) leftOut++;
            else taken.AddRange(parts);
        }
        return (taken.Count == 0 ? null : string.Join(' ', taken.Select(p => p.Any(char.IsWhiteSpace) ? $"\"{p}\"" : p)), leftOut);
    }

    /// <summary>One by one, as Prism Launcher takes them apart: spaces inside quotes of either kind stay, and a backslash there keeps what's behind it.</summary>
    private static List<string> Split(string text)
    {
        var all = new List<string>();
        var current = new StringBuilder();
        char? quote = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote is not null)
            {
                if (c == quote) quote = null;
                else current.Append(c == '\\' && i + 1 < text.Length ? text[++i] : c);
            }
            else if (c is '"' or '\'') quote = c;
            else if (!char.IsWhiteSpace(c)) current.Append(c);
            else if (current.Length > 0)
            {
                all.Add(current.ToString());
                current.Clear();
            }
        }
        if (current.Length > 0) all.Add(current.ToString());
        return all;
    }
}
