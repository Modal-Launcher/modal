using System.Security.Cryptography;
using Modal.Core.Files;

namespace Modal.Core.Servers;

/// <summary>
/// A server's picture: the one Modal shows for it, and (when that's wanted) the one players see beside its message of
/// the day. The second is Minecraft's own <c>server-icon.png</c>, 64 × 64, read by the server as it starts.
/// </summary>
public static class ServerIcon
{
    /// <summary>What Minecraft looks for in the server's folder.</summary>
    public const string ListFileName = "server-icon.png";

    /// <summary>The only size Minecraft takes.</summary>
    public const int ListSize = 64;

    private const string OwnName = "modal-icon";
    private static readonly string[] Extensions = { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp" };

    /// <summary>The picture chosen for the server in Modal, or null when it shows its letter.</summary>
    public static string? PathOf(ManagedServer server) => Own(server) is { } path && File.Exists(path) ? path : null;

    /// <summary>Makes a picture the server's icon in Modal (replacing any previous one). Save the config afterwards.</summary>
    public static void Set(ManagedServer server, byte[] image, string extension)
    {
        var ext = extension.StartsWith('.') ? extension.ToLowerInvariant() : "." + extension.ToLowerInvariant();
        if (!Extensions.Contains(ext)) ext = ".png";
        var file = OwnName + ext;
        // Written whole before the old one goes, so a failed write never leaves the server without its icon
        AtomicFile.WriteAllBytes(Path.Combine(server.Directory, file), image);
        if (!string.Equals(server.Config.IconFile, file, StringComparison.OrdinalIgnoreCase)) Clear(server);
        server.Config.IconFile = file;
    }

    /// <summary>Goes back to the letter. Save the config afterwards.</summary>
    public static void Clear(ManagedServer server)
    {
        if (Own(server) is { } old)
        {
            try { File.Delete(old); } catch { /* in use: harmless leftover */ }
        }
        server.Config.IconFile = null;
    }

    /// <summary>
    /// Puts a 64 × 64 PNG beside the message of the day. A server-icon.png that isn't Modal's (from before, or put there
    /// since) is moved aside first, and <see cref="ClearListIcon"/> puts it back. Save the config afterwards.
    /// </summary>
    public static void SetListIcon(ManagedServer server, byte[] png)
    {
        var path = Path.Combine(server.Directory, ListFileName);
        if (File.Exists(path) && !IsOurs(server, path))
        {
            var aside = FreeName(server.Directory);
            File.Move(path, Path.Combine(server.Directory, aside));
            server.Config.ListIconAside = aside;
        }
        AtomicFile.WriteAllBytes(path, png);
        server.Config.ListIconHash = Hash(png);
    }

    /// <summary>
    /// Takes Modal's picture away from beside the message of the day, and puts back the one that was there before. One
    /// that somebody has put there since isn't Modal's and stays. Save the config afterwards.
    /// </summary>
    public static void ClearListIcon(ManagedServer server)
    {
        var path = Path.Combine(server.Directory, ListFileName);
        if (File.Exists(path) && IsOurs(server, path)) File.Delete(path);
        if (Aside(server) is { } aside && File.Exists(aside) && !File.Exists(path)) File.Move(aside, path);
        server.Config.ListIconHash = null;
        server.Config.ListIconAside = null;
    }

    /// <summary>Modal's picture is the one beside the message of the day.</summary>
    public static bool IsListed(ManagedServer server)
    {
        var path = Path.Combine(server.Directory, ListFileName);
        return server.Config.ListIconHash is not null && File.Exists(path) && IsOurs(server, path);
    }

    /// <summary>There's a server-icon.png Modal didn't make (or one waiting to come back).</summary>
    public static bool HasOther(ManagedServer server)
    {
        if (Aside(server) is { } aside && File.Exists(aside)) return true;
        var path = Path.Combine(server.Directory, ListFileName);
        return File.Exists(path) && !IsOurs(server, path);
    }

    private static bool IsOurs(ManagedServer server, string path)
    {
        if (server.Config.ListIconHash is not { } hash) return false;
        try { return Hash(File.ReadAllBytes(path)) == hash; }
        catch { return false; } // can't tell: treated as somebody else's, which is never deleted
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static string FreeName(string folder)
    {
        var name = "server-icon-before.png";
        for (var n = 2; File.Exists(Path.Combine(folder, name)); n++) name = $"server-icon-before-{n}.png";
        return name;
    }

    private static string? Own(ManagedServer server) => Named(server, server.Config.IconFile, OwnName);
    private static string? Aside(ManagedServer server) => Named(server, server.Config.ListIconAside, "server-icon-before");

    /// <summary>
    /// A picture named in the server's config, in its own folder. The config can be edited by hand or come with a copied
    /// server: only a name Modal gives its pictures counts, so nothing else is ever shown, moved or deleted.
    /// </summary>
    private static string? Named(ManagedServer server, string? name, string start) =>
        name is not null && name.IndexOfAny(new[] { '/', '\\', ':' }) < 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && name.StartsWith(start, StringComparison.OrdinalIgnoreCase) && Extensions.Contains(Path.GetExtension(name).ToLowerInvariant())
            ? Path.Combine(server.Directory, name)
            : null;
}
