using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Modal.Core.Auth;
using Modal.Core.Net;

namespace Modal.Core.Skins;

public sealed record ProfileSkin(string Url, SkinModel Model);

public sealed record ProfileCape(string Id, string Alias, string Url, bool IsActive);

public sealed record SkinProfile(ProfileSkin? Skin, IReadOnlyList<ProfileCape> Capes);

/// <summary>A player's skin fetched by username (for importing into the library).</summary>
public sealed record PlayerSkin(string Name, byte[] Png, SkinModel Model);

/// <summary>Reads and changes a Minecraft account's skin and cape through Minecraft Services.</summary>
public sealed class SkinService
{
    private const string ProfileUrl = "https://api.minecraftservices.com/minecraft/profile";

    private readonly AccountStore _accounts;

    public SkinService(AccountStore accounts)
    {
        _accounts = accounts;
    }

    public async Task<SkinProfile> GetProfileAsync(MinecraftAccount account, CancellationToken ct)
    {
        var json = await SendAsync(account, HttpMethod.Get, ProfileUrl, null, ct);
        return ParseProfile(account, json);
    }

    /// <summary>Uploads a skin texture and makes it the account's active skin.</summary>
    public async Task<SkinProfile> UploadSkinAsync(MinecraftAccount account, byte[] png, SkinModel model, CancellationToken ct)
    {
        var problem = SkinLibrary.Validate(png);
        if (problem is not null) throw new InvalidDataException(problem);

        var form = new MultipartFormDataContent
        {
            { new StringContent(model == SkinModel.Slim ? "slim" : "classic"), "variant" },
        };
        var file = new ByteArrayContent(png);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "skin.png");

        var json = await SendAsync(account, HttpMethod.Post, ProfileUrl + "/skins", form, ct);
        return ParseProfile(account, json);
    }

    /// <summary>Goes back to the default skin.</summary>
    public async Task<SkinProfile> ResetSkinAsync(MinecraftAccount account, CancellationToken ct)
    {
        var json = await SendAsync(account, HttpMethod.Delete, ProfileUrl + "/skins/active", null, ct);
        return ParseProfile(account, json);
    }

    /// <summary>Shows one of the capes the account owns (null hides the cape).</summary>
    public async Task<SkinProfile> SetCapeAsync(MinecraftAccount account, string? capeId, CancellationToken ct)
    {
        var json = capeId is null
            ? await SendAsync(account, HttpMethod.Delete, ProfileUrl + "/capes/active", null, ct)
            : await SendAsync(account, HttpMethod.Put, ProfileUrl + "/capes/active", JsonContent.Create(new { capeId }), ct);
        return ParseProfile(account, json);
    }

    /// <summary>Downloads any player's current skin by username (Mojang's public profile API).</summary>
    public static async Task<PlayerSkin> GetPlayerSkinAsync(string username, CancellationToken ct)
    {
        username = username.Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(username, "^[A-Za-z0-9_]{3,16}$"))
            throw new InvalidDataException("Minecraft usernames are 3–16 letters, numbers or underscores.");
        JsonNode? lookup;
        try
        {
            lookup = JsonNode.Parse(await ModalHttp.GetStringAsync(
                $"https://api.mojang.com/users/profiles/minecraft/{Uri.EscapeDataString(username)}", ct));
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent or HttpStatusCode.BadRequest)
        {
            lookup = null;
        }
        var id = lookup?["id"]?.GetValue<string>() ?? throw new InvalidDataException($"There's no Minecraft player called \"{username}\".");
        var name = lookup["name"]?.GetValue<string>() ?? username;

        var profile = JsonNode.Parse(await ModalHttp.GetStringAsync($"https://sessionserver.mojang.com/session/minecraft/profile/{id}", ct));
        var encoded = profile?["properties"]?.AsArray().FirstOrDefault(p => p?["name"]?.GetValue<string>() == "textures")?["value"]?.GetValue<string>()
                      ?? throw new InvalidDataException($"{name} doesn't have a custom skin.");
        var textures = JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)))?["textures"]?["SKIN"];
        var url = textures?["url"]?.GetValue<string>() ?? throw new InvalidDataException($"{name} uses the default skin.");
        var model = textures["metadata"]?["model"]?.GetValue<string>() == "slim" ? SkinModel.Slim : SkinModel.Classic;

        var png = await ModalHttp.Client.GetByteArrayAsync(url.Replace("http://", "https://"), ct);
        return new PlayerSkin(name, png, model);
    }

    private async Task<JsonNode?> SendAsync(MinecraftAccount account, HttpMethod method, string url, HttpContent? content, CancellationToken ct)
    {
        if (account.Offline) throw new AuthException("Skins and capes belong to a Microsoft account: an offline account plays with the default skin.");
        var launch = await _accounts.GetLaunchAccountAsync(account, ct);
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", launch.AccessToken);
        using var response = await ModalHttp.Client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
        {
            var message = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "Your sign-in expired. Sign in to this account again.",
                HttpStatusCode.TooManyRequests => "Minecraft is limiting how often skins can change. Try again in a minute.",
                HttpStatusCode.BadRequest when text.Contains("dimensions", StringComparison.OrdinalIgnoreCase)
                    => "Minecraft didn't accept the image size. Skins must be 64×64 pixels.",
                _ => $"Minecraft refused the change ({(int)response.StatusCode}).",
            };
            throw new InvalidOperationException(message);
        }
        return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
    }

    private SkinProfile ParseProfile(MinecraftAccount account, JsonNode? json)
    {
        var skinNode = json?["skins"]?.AsArray().FirstOrDefault(s => s?["state"]?.GetValue<string>() == "ACTIVE");
        var skin = skinNode?["url"]?.GetValue<string>() is { } url
            ? new ProfileSkin(url, skinNode["variant"]?.GetValue<string>()?.Equals("SLIM", StringComparison.OrdinalIgnoreCase) == true ? SkinModel.Slim : SkinModel.Classic)
            : null;

        var capes = json?["capes"]?.AsArray()
            .Where(c => c?["id"] is not null && c["url"] is not null)
            .Select(c => new ProfileCape(
                c!["id"]!.GetValue<string>(),
                c["alias"]?.GetValue<string>() ?? "Cape",
                c["url"]!.GetValue<string>(),
                c["state"]?.GetValue<string>() == "ACTIVE"))
            .ToList() ?? new List<ProfileCape>();

        // Keep the account's avatar in step with what we just changed.
        if (json is not null)
            _accounts.UpdateSkin(account, skin?.Url, skin?.Model == SkinModel.Slim ? "SLIM" : "CLASSIC");

        return new SkinProfile(skin, capes);
    }
}
