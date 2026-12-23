using System.Text.RegularExpressions;

namespace Modal.Core.Auth;

public enum MicrosoftClientKind
{
    Invalid,

    /// <summary>A Microsoft Entra app: a GUID, signed in through login.microsoftonline.com.</summary>
    Entra,

    /// <summary>A legacy Microsoft account (Live) app: 16 hex digits such as 0000000048…, signed in through login.live.com.</summary>
    Live,
}

/// <summary>Recognises and validates the two kinds of Microsoft application (client) IDs.</summary>
public static partial class MicrosoftClientIds
{
    /// <summary>Modal's own Microsoft Entra app, approved for the Minecraft API, used for every sign-in.</summary>
    public const string BuiltIn = "f7eedb7f-d93d-4af4-8ea9-4b5a401d480d";

    // Microsoft's own Minecraft apps. Signing in with one of these would make Modal present itself
    // to players (and to Microsoft) as Mojang's launcher, so they are refused.
    private static readonly HashSet<string> FirstPartyIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "00000000402b5328", // Minecraft Launcher
        "000000004c12ae6f", // Minecraft client
    };

    public static MicrosoftClientKind GetKind(string? id)
    {
        id = id?.Trim();
        if (string.IsNullOrEmpty(id)) return MicrosoftClientKind.Invalid;
        if (Guid.TryParse(id, out _)) return MicrosoftClientKind.Entra;
        if (LiveIdPattern().IsMatch(id)) return MicrosoftClientKind.Live;
        return MicrosoftClientKind.Invalid;
    }

    public static bool IsFirstParty(string? id) => id is not null && FirstPartyIds.Contains(id.Trim());

    /// <summary>Null when <paramref name="id"/> can be used, otherwise a message for the player.</summary>
    public static string? Validate(string? id)
    {
        if (IsFirstParty(id))
            return "That ID belongs to Microsoft's own Minecraft apps, so Modal can't sign in as it. Use an app you registered yourself.";
        if (GetKind(id) == MicrosoftClientKind.Invalid)
            return "That doesn't look like an application ID. Use the GUID from Azure (1a2b3c4d-…) or a 16-character Microsoft account app ID (0000000048…).";
        return null;
    }

    [GeneratedRegex(@"^[0-9a-fA-F]{16}\z")]
    private static partial Regex LiveIdPattern();
}
