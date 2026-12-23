namespace Modal.Core.Modules;

/// <summary>
/// Which switches are on when the window asking about a module opens. Nothing that reaches past Modal's own screens (the
/// yellow and red permissions) is on unless the player turns it on there, however it was made or signed: a check mark
/// says Modal read the code, not that this player wants it in their instances.
/// </summary>
public static class ModuleConsent
{
    /// <summary>Yellow or red: starts off, and is only ever given by the player turning it on.</summary>
    public static bool IsRisky(string permission) =>
        ModuleManifest.WarningPermissions.Contains(permission) || ModuleManifest.DangerPermissions.Contains(permission);

    /// <param name="permissions">What it asks for.</param>
    /// <param name="builtIn">It's exactly a module that comes with Modal: everything it asks for starts on.</param>
    /// <param name="verified">Modal stands by exactly this code (built in or signed).</param>
    /// <param name="asked">What the version it replaces asked for (null: it's new here).</param>
    /// <param name="allowed">What that version was allowed.</param>
    public static IReadOnlyList<string> StartsOn(IEnumerable<string> permissions, bool builtIn, bool verified,
        IReadOnlyCollection<string>? asked = null, IReadOnlyCollection<string>? allowed = null) =>
        permissions.Where(p =>
        {
            if (asked?.Contains(p) != true) return builtIn || !IsRisky(p);
            if (allowed?.Contains(p) != true) return false; // turned off before: an update doesn't turn it back on
            // Anyone can make a file with another module's id and call it an update, so what reaches further only carries
            // over to code Modal stands by; the red one is asked about again every time
            return !IsRisky(p) || verified && !ModuleManifest.DangerPermissions.Contains(p);
        }).ToList();
}
