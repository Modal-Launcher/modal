using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Modal.Core.Net;

namespace Modal.Core.Auth;

/// <summary>Tokens from a Microsoft sign-in, plus the app ID and scope needed to refresh them later.</summary>
public sealed record MicrosoftTokens(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt, string ClientId, string Scope)
{
    /// <summary>Xbox Live expects "t=" before an MBI_SSL service ticket and "d=" before a delegated token.</summary>
    internal string RpsPrefix => Scope.Contains("MBI_SSL", StringComparison.OrdinalIgnoreCase) ? "t=" : "d=";
}

public sealed record DeviceCodeInfo(string UserCode, string DeviceCode, string VerificationUri, int IntervalSeconds,
    DateTimeOffset ExpiresAt, string ClientId, string Scope);

public sealed record MinecraftLogin(string AccessToken, DateTimeOffset ExpiresAt, string Uuid, string Username,
    string Xuid, string? SkinUrl, string? SkinVariant);

/// <summary>A sign-in failure with a message that can be shown to the player as-is.</summary>
public sealed class AuthException : Exception
{
    public AuthException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Microsoft account → Xbox Live → XSTS → Minecraft services, with an application id that Mojang
/// has approved for the Minecraft API. Two kinds of id work:
/// <list type="bullet">
/// <item>Microsoft Entra apps (GUIDs) sign in through login.microsoftonline.com (consumers tenant).</item>
/// <item>Legacy Microsoft account apps (16 hex digits, 0000000048…) sign in through login.live.com.</item>
/// </list>
/// </summary>
public sealed class MicrosoftAuthService
{
    private sealed record Endpoints(string Authorize, string Token, string DeviceCode);

    private static readonly Endpoints EntraEndpoints = new(
        "https://login.microsoftonline.com/consumers/oauth2/v2.0/authorize",
        "https://login.microsoftonline.com/consumers/oauth2/v2.0/token",
        "https://login.microsoftonline.com/consumers/oauth2/v2.0/devicecode");

    private static readonly Endpoints LiveEndpoints = new(
        "https://login.live.com/oauth20_authorize.srf",
        "https://login.live.com/oauth20_token.srf",
        "https://login.live.com/oauth20_connect.srf");

    private const string DelegatedScope = "XboxLive.signin offline_access";
    private const string ServiceTicketScope = "service::user.auth.xboxlive.com::MBI_SSL";

    /// <summary>login.live.com only redirects desktop apps to this Microsoft-hosted page.</summary>
    public const string LiveRedirectUri = "https://login.live.com/oauth20_desktop.srf";

    private readonly Func<string?> _clientId;

    public MicrosoftAuthService(Func<string?> clientId)
    {
        _clientId = clientId;
    }

    public bool IsConfigured => MicrosoftClientIds.Validate(_clientId()) is null;

    /// <summary>
    /// Legacy app ids can't redirect to a local listener, so the UI signs them in with an embedded
    /// window (<see cref="SignInWithEmbeddedWindowAsync"/>) instead of the system browser.
    /// </summary>
    public bool UsesLegacyApp => MicrosoftClientIds.GetKind(_clientId()) == MicrosoftClientKind.Live;

    private string ClientId
    {
        get
        {
            var id = _clientId()?.Trim();
            if (string.IsNullOrEmpty(id))
                throw new AuthException("Microsoft sign-in isn't available in this build of Modal.");
            if (MicrosoftClientIds.Validate(id) is { } problem)
                throw new AuthException(problem);
            return id;
        }
    }

    private static bool IsLive(string clientId) => MicrosoftClientIds.GetKind(clientId) == MicrosoftClientKind.Live;

    private static Endpoints EndpointsFor(string clientId) => IsLive(clientId) ? LiveEndpoints : EntraEndpoints;

    /// <summary>Scopes to try in order; legacy apps may be allowed only one of the two forms.</summary>
    private static string[] ScopesFor(string clientId)
        => IsLive(clientId) ? new[] { DelegatedScope, ServiceTicketScope } : new[] { DelegatedScope };

    // ------------------------------------------------------------------ browser (auth code + PKCE)

    /// <summary>
    /// Opens the Microsoft sign-in page in the browser and waits for it to redirect back to a
    /// temporary loopback listener. <paramref name="openBrowser"/> is called with the URL to open.
    /// Only for Microsoft Entra app ids; see <see cref="UsesLegacyApp"/>.
    /// </summary>
    public async Task<MicrosoftTokens> SignInWithBrowserAsync(Action<Uri> openBrowser, CancellationToken ct)
    {
        var clientId = ClientId;
        if (IsLive(clientId))
            throw new InvalidOperationException("Legacy app ids sign in with SignInWithEmbeddedWindowAsync.");

        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));

        using var server = LoopbackServer.Start();
        var redirectUri = $"http://localhost:{server.Port}";

        var url = $"{EntraEndpoints.Authorize}?client_id={Uri.EscapeDataString(clientId)}" +
                  "&response_type=code" +
                  $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
                  $"&scope={Uri.EscapeDataString(DelegatedScope)}" +
                  $"&code_challenge={challenge}&code_challenge_method=S256" +
                  $"&state={state}&prompt=select_account";
        openBrowser(new Uri(url));

        var query = await server.WaitForCallbackAsync(state, ct);
        var code = ReadAuthorizationCode(query, state);

        return await RequestTokensAsync(EntraEndpoints.Token, clientId, DelegatedScope, new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["code_verifier"] = verifier,
            ["scope"] = DelegatedScope,
        }, ct);
    }

    // ------------------------------------------------------------------ sign-in window (any app id)

    /// <summary>The redirect URIs app registrations commonly use, tried in order until one is accepted.</summary>
    public static IReadOnlyList<string> RedirectCandidates(string clientId) => IsLive(clientId)
        ? new[] { LiveRedirectUri, LoopbackRedirectUri, NativeClientRedirectUri }
        : new[] { LoopbackRedirectUri, NativeClientRedirectUri, LiveRedirectUri };

    public const string LoopbackRedirectUri = "http://localhost";
    public const string NativeClientRedirectUri = "https://login.microsoftonline.com/common/oauth2/nativeclient";

    /// <summary>
    /// Signs in inside a window Modal controls, which works with every kind of app id. Microsoft only
    /// redirects to addresses registered for the app, and shows an error page otherwise; the window
    /// reports that page, so this tries the common redirect addresses until one is accepted.
    /// <paramref name="preferredRedirect"/> (the one that worked last time) is tried first.
    /// </summary>
    /// <returns>The tokens, and the redirect address that worked (worth remembering).</returns>
    public async Task<(MicrosoftTokens Tokens, string RedirectUri)> SignInWithWindowAsync(
        IAuthWindow window, string? preferredRedirect, CancellationToken ct)
    {
        var clientId = ClientId;
        var endpoints = EndpointsFor(clientId);
        var scopes = ScopesFor(clientId);
        var redirects = RedirectCandidates(clientId).ToList();
        if (preferredRedirect is not null && redirects.Remove(preferredRedirect))
            redirects.Insert(0, preferredRedirect);

        foreach (var redirect in redirects)
        {
            for (var s = 0; s < scopes.Length; s++)
            {
                var scope = scopes[s];
                var state = Base64Url(RandomNumberGenerator.GetBytes(16));
                var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
                var url = $"{endpoints.Authorize}?client_id={Uri.EscapeDataString(clientId)}" +
                          "&response_type=code" +
                          $"&redirect_uri={Uri.EscapeDataString(redirect)}" +
                          $"&scope={Uri.EscapeDataString(scope)}" +
                          $"&state={state}";
                if (!IsLive(clientId))
                {
                    var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
                    url += $"&code_challenge={challenge}&code_challenge_method=S256&prompt=select_account";
                }

                var result = await window.NavigateAsync(new Uri(url), new Uri(redirect), ct);
                switch (result.Outcome)
                {
                    case AuthWindowOutcome.Closed:
                        throw new AuthException("Sign-in was cancelled.");
                    case AuthWindowOutcome.RedirectRejected:
                        goto nextRedirect; // this address isn't registered for the app; try the next one
                    case AuthWindowOutcome.PageError:
                        throw new AuthException(DescribePageError(result.PageText));
                }

                var callback = result.Callback!;
                var query = ParseQuery(callback.Query);
                if (!query.ContainsKey("code") && !query.ContainsKey("error") && callback.Fragment.Length > 1)
                    query = ParseQuery(callback.Fragment.TrimStart('#'));

                // Some legacy apps are only allowed the other scope form; try it before giving up.
                if (query.TryGetValue("error", out var error) && error == "invalid_scope" && s < scopes.Length - 1)
                    continue;

                var code = ReadAuthorizationCode(query, state);
                var form = new Dictionary<string, string>
                {
                    ["client_id"] = clientId,
                    ["grant_type"] = "authorization_code",
                    ["code"] = code,
                    ["redirect_uri"] = redirect,
                    ["scope"] = scope,
                };
                if (!IsLive(clientId)) form["code_verifier"] = verifier;

                var tokens = await RequestTokensAsync(endpoints.Token, clientId, scope, form, ct);
                return (tokens, redirect);
            }

            throw new AuthException(DescribeOAuthError("invalid_scope", null));

            nextRedirect:;
        }

        throw new AuthException(
            "Your app registration has no redirect address Modal can use. In Azure, open the app → Authentication → " +
            "add the Mobile and desktop platform with http://localhost, or use \"Sign in on another device\".");
    }

    /// <summary>True when an error page from Microsoft is about an unregistered redirect address.</summary>
    public static bool IsRedirectRejectedPage(string pageText)
        => pageText.Contains("redirect_uri", StringComparison.OrdinalIgnoreCase) &&
           (pageText.Contains("not valid", StringComparison.OrdinalIgnoreCase) ||
            pageText.Contains("does not match", StringComparison.OrdinalIgnoreCase))
           || pageText.Contains("AADSTS50011", StringComparison.Ordinal);

    /// <summary>True when the page is one of Microsoft's sign-in error pages (as opposed to a normal step).</summary>
    public static bool IsErrorPage(string pageText)
        => IsRedirectRejectedPage(pageText)
           || pageText.Contains("unauthorized_client", StringComparison.Ordinal)
           || pageText.Contains("invalid_client", StringComparison.Ordinal)
           || pageText.Contains("invalid_request", StringComparison.Ordinal)
           || System.Text.RegularExpressions.Regex.IsMatch(pageText, @"AADSTS\d{5,}");

    private static string DescribePageError(string? text)
    {
        text ??= "";
        var match = System.Text.RegularExpressions.Regex.Match(text, @"\b(unauthorized_client|invalid_client|invalid_request|invalid_scope)\b");
        return DescribeOAuthError(match.Success ? match.Value : null, text.Trim());
    }

    private static string ReadAuthorizationCode(Dictionary<string, string> query, string expectedState)
    {
        if (query.TryGetValue("error", out var error))
        {
            query.TryGetValue("error_description", out var description);
            throw new AuthException(error == "access_denied"
                ? "Sign-in was cancelled."
                : DescribeOAuthError(error, description));
        }
        if (!query.TryGetValue("state", out var returnedState) || returnedState != expectedState)
            throw new AuthException("The sign-in response didn't match this request. Please try again.");
        if (!query.TryGetValue("code", out var code))
            throw new AuthException("Microsoft didn't return an authorization code.");
        return code;
    }

    // ------------------------------------------------------------------ device code

    public async Task<DeviceCodeInfo> StartDeviceCodeAsync(CancellationToken ct)
    {
        var clientId = ClientId;
        var endpoints = EndpointsFor(clientId);
        var scopes = ScopesFor(clientId);

        for (var i = 0; ; i++)
        {
            var form = new Dictionary<string, string> { ["client_id"] = clientId, ["scope"] = scopes[i] };
            if (IsLive(clientId)) form["response_type"] = "device_code";

            using var response = await ModalHttp.Client.PostAsync(endpoints.DeviceCode, new FormUrlEncodedContent(form), ct);
            var json = await ReadJsonAsync(response, ct);
            if (!response.IsSuccessStatusCode || json?["device_code"] is null)
            {
                var error = json?["error"]?.GetValue<string>();
                if (error == "invalid_scope" && i < scopes.Length - 1) continue;
                throw new AuthException(DescribeOAuthError(error, json?["error_description"]?.GetValue<string>()));
            }

            return new DeviceCodeInfo(
                json["user_code"]!.GetValue<string>(),
                json["device_code"]!.GetValue<string>(),
                json["verification_uri"]?.GetValue<string>() ?? "https://www.microsoft.com/link",
                json["interval"]?.GetValue<int>() ?? 5,
                DateTimeOffset.UtcNow.AddSeconds(json["expires_in"]?.GetValue<int>() ?? 900),
                clientId,
                scopes[i]);
        }
    }

    public async Task<MicrosoftTokens> CompleteDeviceCodeAsync(DeviceCodeInfo info, CancellationToken ct)
    {
        var tokenUrl = EndpointsFor(info.ClientId).Token;
        var interval = TimeSpan.FromSeconds(Math.Max(1, info.IntervalSeconds));
        while (DateTimeOffset.UtcNow < info.ExpiresAt)
        {
            await Task.Delay(interval, ct);
            using var response = await ModalHttp.Client.PostAsync(tokenUrl, new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["client_id"] = info.ClientId,
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                    ["device_code"] = info.DeviceCode,
                }), ct);
            var json = await ReadJsonAsync(response, ct);
            if (response.IsSuccessStatusCode) return ParseTokens(json!, info.ClientId, info.Scope);

            var error = json?["error"]?.GetValue<string>();
            switch (error)
            {
                case "authorization_pending":
                    continue;
                case "slow_down":
                    interval += TimeSpan.FromSeconds(5);
                    continue;
                case "authorization_declined":
                    throw new AuthException("Sign-in was declined.");
                case "expired_token":
                    throw new AuthException("The code expired. Please start again.");
                default:
                    throw new AuthException(DescribeOAuthError(error, json?["error_description"]?.GetValue<string>()));
            }
        }
        throw new AuthException("The code expired. Please start again.");
    }

    // ------------------------------------------------------------------ refresh

    /// <summary>
    /// Refreshes with the app id and scope the tokens were originally issued for (a refresh token
    /// only works with the app that issued it). Falls back to the configured app id for accounts
    /// saved before Modal recorded it.
    /// </summary>
    public Task<MicrosoftTokens> RefreshAsync(string refreshToken, string? clientId, string? scope, CancellationToken ct)
    {
        var id = string.IsNullOrWhiteSpace(clientId) ? ClientId : clientId.Trim();
        if (MicrosoftClientIds.Validate(id) is { } problem) throw new AuthException(problem);
        var tokenScope = string.IsNullOrWhiteSpace(scope) ? ScopesFor(id)[0] : scope;

        return RequestTokensAsync(EndpointsFor(id).Token, id, tokenScope, new Dictionary<string, string>
        {
            ["client_id"] = id,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["scope"] = tokenScope,
        }, ct);
    }

    private async Task<MicrosoftTokens> RequestTokensAsync(string tokenUrl, string clientId, string scope,
        Dictionary<string, string> form, CancellationToken ct)
    {
        using var response = await ModalHttp.Client.PostAsync(tokenUrl, new FormUrlEncodedContent(form), ct);
        var json = await ReadJsonAsync(response, ct);
        if (!response.IsSuccessStatusCode)
        {
            var error = json?["error"]?.GetValue<string>();
            if (error == "invalid_grant")
            {
                throw new AuthException(form["grant_type"] == "refresh_token"
                    ? "Your Microsoft session has expired. Please sign in again."
                    : "Microsoft didn't accept the sign-in response. Please try again.");
            }
            throw new AuthException(DescribeOAuthError(error, json?["error_description"]?.GetValue<string>()));
        }
        return ParseTokens(json!, clientId, scope);
    }

    private static MicrosoftTokens ParseTokens(JsonNode json, string clientId, string scope) => new(
        json["access_token"]!.GetValue<string>(),
        json["refresh_token"]?.GetValue<string>() ?? "",
        DateTimeOffset.UtcNow.AddSeconds(json["expires_in"]?.GetValue<int>() ?? 3600),
        clientId,
        scope);

    // ------------------------------------------------------------------ Xbox + Minecraft

    public async Task<MinecraftLogin> LoginToMinecraftAsync(MicrosoftTokens tokens, IProgress<string>? stage, CancellationToken ct)
    {
        stage?.Report("Signing in to Xbox Live");

        // The ticket prefix follows the token type; try the other form once in case the app's
        // tokens are issued differently than their scope suggests.
        var prefixes = tokens.RpsPrefix == "t=" ? new[] { "t=", "d=" } : new[] { "d=", "t=" };
        JsonNode? xbl = null;
        foreach (var prefix in prefixes)
        {
            var attempt = await PostJsonAsync("https://user.auth.xboxlive.com/user/authenticate", new
            {
                Properties = new { AuthMethod = "RPS", SiteName = "user.auth.xboxlive.com", RpsTicket = prefix + tokens.AccessToken },
                RelyingParty = "http://auth.xboxlive.com",
                TokenType = "JWT",
            }, ct);
            if (attempt.Response.IsSuccessStatusCode && attempt.Json?["Token"] is not null)
            {
                xbl = attempt.Json;
                break;
            }
        }
        if (xbl is null)
            throw new AuthException("Xbox Live rejected the sign-in. Please try again in a moment.");
        var xblToken = xbl["Token"]!.GetValue<string>();

        stage?.Report("Authorizing with Xbox");
        var xsts = await PostJsonAsync("https://xsts.auth.xboxlive.com/xsts/authorize", new
        {
            Properties = new { SandboxId = "RETAIL", UserTokens = new[] { xblToken } },
            RelyingParty = "rp://api.minecraftservices.com/",
            TokenType = "JWT",
        }, ct);
        if (!xsts.Response.IsSuccessStatusCode)
            throw new AuthException(DescribeXboxError(xsts.Json?["XErr"]?.GetValue<long>()));
        var xstsToken = xsts.Json!["Token"]!.GetValue<string>();
        var userHash = xsts.Json["DisplayClaims"]?["xui"]?[0]?["uhs"]?.GetValue<string>()
                       ?? throw new AuthException("Xbox didn't return a user hash.");

        stage?.Report("Signing in to Minecraft");
        var mc = await PostJsonAsync("https://api.minecraftservices.com/authentication/login_with_xbox",
            new { identityToken = $"XBL3.0 x={userHash};{xstsToken}" }, ct);
        if (!mc.Response.IsSuccessStatusCode)
        {
            var text = mc.Json?.ToJsonString() ?? "";
            if (mc.Response.StatusCode == HttpStatusCode.Forbidden || text.Contains("Invalid app registration", StringComparison.OrdinalIgnoreCase))
                throw new AuthException("Minecraft isn't accepting sign-ins from Modal yet (Mojang still has to approve it). Please try again later.");
            if (mc.Response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new AuthException("Too many sign-in attempts. Please wait a minute and try again.");
            throw new AuthException($"Minecraft sign-in failed ({(int)mc.Response.StatusCode}).");
        }
        var mcToken = mc.Json!["access_token"]!.GetValue<string>();
        var expires = DateTimeOffset.UtcNow.AddSeconds(mc.Json["expires_in"]?.GetValue<int>() ?? 86400);

        stage?.Report("Loading your profile");
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.minecraftservices.com/minecraft/profile");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", mcToken);
        using var profileResponse = await ModalHttp.Client.SendAsync(request, ct);
        if (profileResponse.StatusCode == HttpStatusCode.NotFound)
            throw new AuthException("This Microsoft account doesn't own Minecraft: Java Edition, or hasn't picked a username yet. Visit minecraft.net to set one up.");
        await ModalHttp.EnsureSuccessAsync(profileResponse, ct);
        var profile = await ReadJsonAsync(profileResponse, ct);

        var skin = profile?["skins"]?.AsArray()
            .FirstOrDefault(s => s?["state"]?.GetValue<string>() == "ACTIVE") ?? profile?["skins"]?.AsArray().FirstOrDefault();

        return new MinecraftLogin(
            mcToken,
            expires,
            profile!["id"]!.GetValue<string>(),
            profile["name"]!.GetValue<string>(),
            ReadXuid(mcToken) ?? "0",
            skin?["url"]?.GetValue<string>(),
            skin?["variant"]?.GetValue<string>());
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<(HttpResponseMessage Response, JsonNode? Json)> PostJsonAsync(string url, object body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body, options: new JsonSerializerOptions()),
        };
        request.Headers.Accept.ParseAdd("application/json");
        var response = await ModalHttp.Client.SendAsync(request, ct);
        return (response, await ReadJsonAsync(response, ct));
    }

    private static async Task<JsonNode?> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonNode.Parse(text); } catch (JsonException) { return null; }
    }

    /// <summary>The Minecraft access token is a JWT whose payload carries the player's Xbox user id.</summary>
    private static string? ReadXuid(string jwt)
    {
        try
        {
            var payload = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            var json = JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
            return json?["xuid"]?.ToString();
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            var key = Uri.UnescapeDataString(idx < 0 ? pair : pair[..idx]);
            var value = idx < 0 ? "" : Uri.UnescapeDataString(pair[(idx + 1)..].Replace('+', ' '));
            result[key] = value;
        }
        return result;
    }

    private static string DescribeOAuthError(string? error, string? description)
    {
        description ??= "";
        // These come from how Modal's app is registered with Microsoft, which players can't change: say so plainly.
        if (description.Contains("AADSTS700016", StringComparison.Ordinal) || error == "unauthorized_client"
            || description.Contains("does not exist or is not enabled for consumers", StringComparison.OrdinalIgnoreCase))
            return "Microsoft isn't accepting Modal's sign-ins for personal accounts yet. Please try again later.";
        if (description.Contains("AADSTS50011", StringComparison.Ordinal))
            return "Microsoft didn't accept Modal's sign-in address. Try \"Use another device\" instead.";
        if (error == "invalid_scope")
            return "Microsoft didn't allow Modal to sign in to Xbox Live. Please try again later.";
        if (error == "invalid_request" && description.Contains("redirect_uri", StringComparison.OrdinalIgnoreCase))
            return "This kind of sign-in isn't available right now. Try \"Use another device\" instead.";
        if (description.Contains("AADSTS7000218", StringComparison.Ordinal) || error == "invalid_client")
            return "Signing in with a code isn't available right now. Use \"Continue with Microsoft\" instead.";
        var firstLine = description.Split('\n')[0].Trim();
        return string.IsNullOrEmpty(firstLine) ? $"Microsoft sign-in failed ({error ?? "unknown error"})." : firstLine;
    }

    private static string DescribeXboxError(long? code) => code switch
    {
        2148916227 => "This account has been banned from Xbox.",
        2148916229 => "This account is restricted by parental controls. An adult needs to allow multiplayer and online play.",
        2148916233 => "This Microsoft account doesn't have an Xbox profile yet. Sign in once at xbox.com or minecraft.net to create one.",
        2148916234 => "You need to accept the Xbox terms of use. Sign in at xbox.com and try again.",
        2148916235 => "Xbox Live isn't available in your country or region.",
        2148916236 or 2148916237 => "This account needs adult verification on the Xbox page before it can play.",
        2148916238 => "This is a child account. An adult needs to add it to a Microsoft family before it can play.",
        _ => "Xbox Live refused the sign-in" + (code is null ? "." : $" (error {code})."),
    };

    private static string Base64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// A tiny HTTP listener on 127.0.0.1 and ::1 that waits for the OAuth redirect. Uses raw sockets so
    /// it needs no URL reservations or admin rights.
    /// </summary>
    private sealed class LoopbackServer : IDisposable
    {
        private readonly List<TcpListener> _listeners = new();

        public int Port { get; private set; }

        /// <summary>
        /// Both loopback addresses on the same port. When ::1 is already taken on that port, another port is tried:
        /// browsers try ::1 first for "localhost", so whatever held it (another program, a game) would get the redirect.
        /// Only without IPv6 at all is 127.0.0.1 alone enough, since then nothing can listen on ::1 either.
        /// </summary>
        public static LoopbackServer Start()
        {
            for (var attempt = 0; ; attempt++)
            {
                var server = new LoopbackServer();
                var v4 = new TcpListener(IPAddress.Loopback, 0);
                v4.Start();
                server.Port = ((IPEndPoint)v4.LocalEndpoint).Port;
                server._listeners.Add(v4);
                try
                {
                    var v6 = new TcpListener(IPAddress.IPv6Loopback, server.Port);
                    v6.Start();
                    server._listeners.Add(v6);
                    return server;
                }
                catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
                {
                    server.Dispose();
                    if (attempt >= 20) throw new IOException("Couldn't find a free port on this computer for the sign-in to return to.", ex);
                }
                catch (SocketException)
                {
                    return server; // no IPv6 here: browsers use 127.0.0.1
                }
            }
        }

        /// <summary>
        /// The redirect's query. Only a request carrying this sign-in's <paramref name="state"/> counts: anything else on
        /// this PC that finds the port (a web page, another program) is answered and ignored, so it can't end the sign-in.
        /// </summary>
        public async Task<Dictionary<string, string>> WaitForCallbackAsync(string state, CancellationToken ct)
        {
            using var reg = ct.Register(Dispose);
            var accepts = _listeners.ToDictionary(l => l, l => l.AcceptTcpClientAsync(ct).AsTask());

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var finished = await Task.WhenAny(accepts.Values);
                var listener = accepts.First(kv => kv.Value == finished).Key;
                TcpClient client;
                try
                {
                    client = await finished;
                }
                catch (Exception) when (ct.IsCancellationRequested)
                {
                    throw new OperationCanceledException(ct);
                }
                accepts[listener] = listener.AcceptTcpClientAsync(ct).AsTask();

                using (client)
                {
                    // A connection that sends nothing is dropped after a few seconds rather than holding up the real one.
                    using var slow = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    slow.CancelAfter(TimeSpan.FromSeconds(5));
                    try
                    {
                        var stream = client.GetStream();
                        var requestLine = await ReadRequestLineAsync(stream, slow.Token);
                        var target = requestLine?.Split(' ').ElementAtOrDefault(1) ?? "/";
                        // Only a path ("/?code=…"): "@elsewhere" would otherwise be read as another host.
                        if (!target.StartsWith('/') || !Uri.TryCreate("http://localhost" + target, UriKind.Absolute, out var uri)
                            || uri.AbsolutePath != "/")
                        {
                            await WriteResponseAsync(stream, "404 Not Found", "", slow.Token);
                            continue;
                        }

                        var query = ParseQuery(uri.Query);
                        if (!query.TryGetValue("state", out var returned) || returned != state)
                        {
                            await WriteResponseAsync(stream, "400 Bad Request", "", slow.Token);
                            continue;
                        }
                        var ok = query.ContainsKey("code");
                        await WriteResponseAsync(stream, "200 OK", ResultPage(ok), slow.Token);
                        return query;
                    }
                    catch (Exception) when (!ct.IsCancellationRequested)
                    {
                        // That connection was too slow or broke off: wait for the next.
                    }
                }
            }
        }

        private static async Task<string?> ReadRequestLineAsync(NetworkStream stream, CancellationToken ct)
        {
            var buffer = new byte[8192];
            var total = 0;
            while (total < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(total), ct);
                if (read == 0) break;
                total += read;
                var text = Encoding.ASCII.GetString(buffer, 0, total);
                if (text.Contains("\r\n\r\n", StringComparison.Ordinal) || text.Contains("\n\n", StringComparison.Ordinal))
                    return text.Split('\n')[0].Trim();
            }
            return total > 0 ? Encoding.ASCII.GetString(buffer, 0, total).Split('\n')[0].Trim() : null;
        }

        private static async Task WriteResponseAsync(NetworkStream stream, string status, string html, CancellationToken ct)
        {
            var body = Encoding.UTF8.GetBytes(html);
            var header = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n");
            await stream.WriteAsync(header, ct);
            await stream.WriteAsync(body, ct);
            await stream.FlushAsync(ct);
        }

        private static string ResultPage(bool success)
        {
            var title = success ? "You're signed in" : "Sign-in didn't finish";
            var text = success
                ? "You can close this tab and head back to Modal."
                : "Head back to Modal to see what happened and try again.";
            var mark = success
                ? "<path d='M20 6 9 17l-5-5'/>"
                : "<path d='M18 6 6 18'/><path d='m6 6 12 12'/>";
            return $$"""
                <!doctype html><html lang="en"><head><meta charset="utf-8"><title>Modal — {{title}}</title>
                <meta name="viewport" content="width=device-width,initial-scale=1">
                <style>
                  :root { color-scheme: dark; }
                  body { margin:0; min-height:100vh; display:grid; place-items:center; background:#0d1117;
                         font-family: Inter, "Segoe UI", system-ui, sans-serif; color:#e6edf3; }
                  .card { text-align:center; padding:48px 56px; border-radius:20px; background:#151a21;
                          border:1px solid #232a33; box-shadow:0 24px 60px rgba(0,0,0,.45); animation:in .35s ease-out; }
                  .badge { width:64px; height:64px; margin:0 auto 20px; border-radius:18px; display:grid; place-items:center;
                           background:linear-gradient(135deg,#7dd3fc,#38bdf8); color:#04121c; }
                  h1 { font-size:22px; margin:0 0 8px; font-weight:600; }
                  p { margin:0; color:#9aa6b2; font-size:15px; }
                  @keyframes in { from { opacity:0; transform:translateY(8px) scale(.98); } to { opacity:1; transform:none; } }
                </style></head>
                <body><div class="card">
                  <div class="badge"><svg width="30" height="30" viewBox="0 0 24 24" fill="none" stroke="currentColor"
                       stroke-width="2.5" stroke-linecap="round" stroke-linejoin="round">{{mark}}</svg></div>
                  <h1>{{title}}</h1><p>{{text}}</p>
                </div></body></html>
                """;
        }

        public void Dispose()
        {
            foreach (var l in _listeners)
            {
                try { l.Stop(); } catch { /* ignore */ }
            }
        }
    }
}
