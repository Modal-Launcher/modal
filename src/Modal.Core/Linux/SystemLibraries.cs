namespace Modal.Core.Linux;

/// <summary>One of the libraries Minecraft brings along that the computer may have its own copy of.</summary>
/// <param name="Property">The JVM setting LWJGL reads for where it is.</param>
/// <param name="Artifact">LWJGL's library for it: a version that doesn't use it doesn't list it.</param>
public sealed record SystemLibrary(string Name, string Property, string Artifact, string[] Files, Func<LinuxOptions, string?> Choice)
{
    public static readonly SystemLibrary Glfw = new("GLFW", "org.lwjgl.glfw.libname", "lwjgl-glfw", new[] { "libglfw.so.3", "libglfw.so" }, o => o.Glfw);
    public static readonly SystemLibrary OpenAl = new("OpenAL", "org.lwjgl.openal.libname", "lwjgl-openal", new[] { "libopenal.so.1", "libopenal.so" }, o => o.OpenAl);
    public static readonly SystemLibrary Sdl = new("SDL", "org.lwjgl.sdl.libname", "lwjgl-sdl", new[] { "libSDL3.so.0", "libSDL3.so" }, o => o.Sdl);

    public static readonly IReadOnlyList<SystemLibrary> All = new[] { Glfw, Sdl, OpenAl };

    /// <summary>
    /// SDL before 3.4 lacks functions Minecraft calls as it starts, and the game crashes. The file the usual name leads
    /// to has the version in its own: SDL 3.2.10 is "libSDL3.so.0.2.10".
    /// </summary>
    public bool IsTooOld(LinuxHost host, string path)
    {
        if (this != Sdl) return false;
        try
        {
            var real = File.ResolveLinkTarget(host.At(path), returnFinalTarget: true)?.Name ?? Path.GetFileName(path);
            return System.Text.RegularExpressions.Regex.Match(real, @"\.so\.0\.(\d+)\.") is { Success: true } match
                   && int.TryParse(match.Groups[1].Value, out var minor) && minor < 4;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The computer's own copy, or null when it has none.</summary>
    public string? Find(LinuxHost host) => host.FindLibrary(Files);
}
