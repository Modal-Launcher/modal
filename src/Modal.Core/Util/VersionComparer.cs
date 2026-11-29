namespace Modal.Core.Util;

/// <summary>
/// Compares loose version strings such as "0.16.10", "47.2.0", "21.1.77-beta" or "26.1.2.115"
/// numerically segment by segment. A version with a pre-release suffix sorts before the same
/// version without one.
/// </summary>
public sealed class VersionComparer : IComparer<string>
{
    public static VersionComparer Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;

        var (xCore, xPre) = Split(x);
        var (yCore, yPre) = Split(y);

        var xs = xCore.Split('.', '_', '+');
        var ys = yCore.Split('.', '_', '+');
        var n = Math.Max(xs.Length, ys.Length);
        for (var i = 0; i < n; i++)
        {
            var a = i < xs.Length ? xs[i] : "0";
            var b = i < ys.Length ? ys[i] : "0";
            var aIsNum = long.TryParse(a, out var an);
            var bIsNum = long.TryParse(b, out var bn);
            int c = aIsNum && bIsNum ? an.CompareTo(bn) : string.CompareOrdinal(a, b);
            if (c != 0) return c;
        }

        return ComparePreRelease(xPre, yPre);
    }

    /// <summary>Compares dot-separated pre-release identifiers, with numeric ones compared as numbers ("beta.9" before "beta.10").</summary>
    private static int ComparePreRelease(string? x, string? y)
    {
        if (x is null && y is null) return 0;
        if (x is null) return 1;
        if (y is null) return -1;

        var xs = x.Split('.');
        var ys = y.Split('.');
        var n = Math.Max(xs.Length, ys.Length);
        for (var i = 0; i < n; i++)
        {
            // Fewer identifiers is the lower pre-release when all the earlier ones match.
            if (i >= xs.Length) return -1;
            if (i >= ys.Length) return 1;
            var a = xs[i];
            var b = ys[i];
            var aIsNum = long.TryParse(a, out var an);
            var bIsNum = long.TryParse(b, out var bn);
            // A numeric identifier sorts before a non-numeric one (as in the usual pre-release rules).
            int c = aIsNum && bIsNum ? an.CompareTo(bn)
                : aIsNum != bIsNum ? (aIsNum ? -1 : 1)
                : string.CompareOrdinal(a, b);
            if (c != 0) return c;
        }
        return 0;
    }

    private static (string Core, string? PreRelease) Split(string v)
    {
        var dash = v.IndexOf('-');
        return dash < 0 ? (v, null) : (v[..dash], v[(dash + 1)..]);
    }
}
