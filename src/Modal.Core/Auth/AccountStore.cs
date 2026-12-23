using System.Text.Json;
using System.Text.Json.Nodes;
using Modal.Core.Launch;
using Modal.Core.Net;
using Modal.Core.Security;
using Modal.Core.Util;

namespace Modal.Core.Auth;

public sealed class MinecraftAccount
{
    public string Uuid { get; set; } = "";
    public string Username { get; set; } = "";
    public string Xuid { get; set; } = "0";
    public string? SkinUrl { get; set; }
    public string? SkinVariant { get; set; }

    public string? RefreshTokenProtected { get; set; }
    public string? AccessTokenProtected { get; set; }
    public DateTimeOffset AccessTokenExpiresAt { get; set; }

    /// <summary>The app id the refresh token was issued to (a refresh token only works with that app).</summary>
    public string? ClientId { get; set; }

    /// <summary>The scope the tokens were issued for; decides the endpoint form used to refresh them.</summary>
    public string? TokenScope { get; set; }

    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.Now;

    /// <summary>
    /// An offline account: a name of the player's choosing, no Microsoft sign-in, no skins. Made and picked only in
    /// Play's offline picker, while there's no internet and a Microsoft account signed in to Modal is proven to own the
    /// game (<see cref="AccountStore.CheckOwnershipAsync"/>). Never the account in use, and not in <see cref="AccountStore.Accounts"/>.
    /// </summary>
    public bool Offline { get; set; }

    /// <summary>When this account last started a game offline (the offline picker's "Played 2 days ago").</summary>
    public DateTimeOffset? LastPlayedOffline { get; set; }
}

/// <summary>Whether offline accounts may be used, and if not, why (a sentence for the player).</summary>
public sealed record OwnershipStatus(bool Owned, string? Why);

internal sealed class AccountsFile
{
    public string? ActiveUuid { get; set; }
    public List<MinecraftAccount> Accounts { get; set; } = new();
}

/// <summary>Saved Microsoft accounts. Tokens are encrypted at rest with <see cref="SecretProtector"/>.</summary>
public sealed class AccountStore
{
    private readonly ModalPaths _paths;
    private readonly MicrosoftAuthService _auth;
    // Only token refreshes await this gate. File edits take the plain lock below: they never span an await, so a UI
    // thread can take them without blocking the refresh continuation that has to run on that same thread.
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly object _fileLock = new();
    private AccountsFile _file;

    public AccountStore(ModalPaths paths, MicrosoftAuthService auth)
    {
        _paths = paths;
        _auth = auth;
        _file = Load();
    }

    public event Action? Changed;

    /// <summary>The Microsoft accounts signed in to Modal (offline accounts are only in <see cref="OfflineAccounts"/>).</summary>
    public IReadOnlyList<MinecraftAccount> Accounts
    {
        get { lock (_fileLock) return _file.Accounts.Where(a => !a.Offline).ToList(); }
    }

    /// <summary>The offline names made in Play's offline picker, the most recently played first.</summary>
    public IReadOnlyList<MinecraftAccount> OfflineAccounts
    {
        get { lock (_fileLock) return _file.Accounts.Where(a => a.Offline).OrderByDescending(a => a.LastPlayedOffline ?? a.AddedAt).ToList(); }
    }

    /// <summary>The Microsoft account in use. Never an offline one: those are picked for one game at a time, offline.</summary>
    public MinecraftAccount? Active
    {
        get
        {
            lock (_fileLock)
                return _file.Accounts.FirstOrDefault(a => !a.Offline && a.Uuid == _file.ActiveUuid) ?? _file.Accounts.FirstOrDefault(a => !a.Offline);
        }
    }

    public void SetActive(MinecraftAccount account)
    {
        if (account.Offline) return;
        lock (_fileLock)
        {
            _file.ActiveUuid = account.Uuid;
            Save();
        }
    }

    /// <summary>Records a skin change made through Minecraft Services (null = default skin).</summary>
    public void UpdateSkin(MinecraftAccount account, string? skinUrl, string? variant)
    {
        lock (_fileLock)
        {
            if (account.SkinUrl == skinUrl && account.SkinVariant == variant) return;
            account.SkinUrl = skinUrl;
            account.SkinVariant = variant;
            Save();
        }
    }

    public void Remove(MinecraftAccount account)
    {
        lock (_fileLock)
        {
            _file.Accounts.RemoveAll(a => a.Uuid == account.Uuid);
            if (_file.ActiveUuid == account.Uuid) _file.ActiveUuid = _file.Accounts.FirstOrDefault(a => !a.Offline)?.Uuid;
            Save();
        }
    }

    // ------------------------------------------------------------ offline accounts

    /// <summary>A name Minecraft accepts: 3 to 16 letters, digits or underscores.</summary>
    public static bool IsValidOfflineName(string name) =>
        name.Length is >= 3 and <= 16 && name.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_');

    /// <summary>The UUID Minecraft gives an offline player (Java's UUID.nameUUIDFromBytes("OfflinePlayer:" + name)), without dashes.</summary>
    public static string OfflineUuid(string name)
    {
        var hash = System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes("OfflinePlayer:" + name));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30); // version 3
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80); // IETF variant
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    /// Whether offline play is unlocked (offline names added, or any account played offline): only without an internet
    /// connection (online, the Microsoft account is for playing), and only while a Microsoft account signed in here is proven to own Minecraft by a proof
    /// Mojang signed (<see cref="OwnershipProof"/>), fetched while online (<see cref="RefreshOwnershipAsync"/>) within its
    /// grace. Editing Modal's files can't make one up: only Minecraft services hand them out, to accounts that own the
    /// game.
    /// </summary>
    public async Task<OwnershipStatus> CheckOwnershipAsync(CancellationToken ct)
    {
        List<MinecraftAccount> microsoft;
        lock (_fileLock) microsoft = _file.Accounts.Where(a => !a.Offline).ToList();
        if (microsoft.Count == 0)
            return new OwnershipStatus(false, NoMicrosoftAccountText);
        if (await Connectivity.IsOnlineAsync(ct))
            return new OwnershipStatus(false, "You're online, so play with your Microsoft account. Offline accounts are only for when there's no internet.");

        OwnershipProofs proofs;
        bool clockRight;
        lock (_fileLock)
        {
            proofs = OwnershipProofs.Load(_paths.OwnershipFile);
            clockRight = proofs.ClockLooksRight(DateTimeOffset.UtcNow);
            proofs.Save(_paths.OwnershipFile);
        }
        if (!clockRight)
            return new OwnershipStatus(false, "This PC's clock is behind, so Modal can't tell how long ago it checked that your Microsoft account owns Minecraft: Java Edition. Set the clock right and try again.");
        var now = DateTimeOffset.UtcNow;
        if (proofs.Proofs.Any(p => IsMine(p, microsoft) && p.IsValid(now))) return new OwnershipStatus(true, null);
        return new OwnershipStatus(false, "Modal hasn't checked in the last two weeks that your Microsoft account owns Minecraft: Java Edition. Connect to the internet and open Modal once, and you can play offline again.");
    }

    /// <summary>Why offline play is locked with no Microsoft account signed in.</summary>
    public const string NoMicrosoftAccountText =
        "Sign in once with a Microsoft account that owns Minecraft: Java Edition. After that, you can play offline whenever Modal has been online in the last two weeks.";

    /// <summary>
    /// A proof counts for an account signed in here: one whose saved sign-in this computer can decrypt (on Windows, only
    /// the same Windows user can), so a proof copied from someone else's computer with a made-up entry doesn't.
    /// </summary>
    private static bool IsMine(OwnershipProof proof, IEnumerable<MinecraftAccount> microsoft) => microsoft.Any(a =>
        string.Equals(a.Uuid.Replace("-", ""), proof.Uuid, StringComparison.OrdinalIgnoreCase)
        && SecretProtector.Unprotect(a.RefreshTokenProtected) is not null);

    /// <summary>
    /// While online: fetches a fresh ownership proof for a Microsoft account signed in here, when the saved one is over
    /// a day old, so offline accounts work when the internet is gone. Runs in the background (when Modal starts, after
    /// a sign-in); failures are quiet. True when a fresh or recent proof is saved.
    /// </summary>
    public async Task<bool> RefreshOwnershipAsync(CancellationToken ct)
    {
        List<MinecraftAccount> microsoft;
        lock (_fileLock) microsoft = _file.Accounts.Where(a => !a.Offline).ToList();
        var now = DateTimeOffset.UtcNow;
        if (OwnershipProofs.Load(_paths.OwnershipFile).Proofs.Any(p => IsMine(p, microsoft) && p.ExpiresAt > now.AddDays(1) && p.IsValid(now)))
            return true;
        foreach (var account in microsoft)
        {
            try
            {
                var launch = await GetLaunchAccountAsync(account, ct);
                var proof = await _auth.GetOwnershipProofAsync(launch.AccessToken, account.Uuid, ct);
                lock (_fileLock)
                {
                    var proofs = OwnershipProofs.Load(_paths.OwnershipFile);
                    proofs.Proofs.RemoveAll(p => p.Uuid == proof.Uuid);
                    proofs.Proofs.Add(proof);
                    // A certificate Mojang just issued says what time it is, near enough.
                    proofs.LatestSeen = SecretProtector.Protect((proof.ExpiresAt - TimeSpan.FromHours(48)).UtcTicks.ToString());
                    proofs.ClockLooksRight(DateTimeOffset.UtcNow);
                    proofs.Save(_paths.OwnershipFile);
                }
                return true;
            }
            catch (Exception ex) when (ex is AuthException or HttpRequestException or TaskCanceledException or InvalidOperationException && !ct.IsCancellationRequested)
            {
                // not this account (or no internet); another may do
            }
        }
        return false;
    }

    /// <summary>Adds an offline name (Play's offline picker), once <see cref="CheckOwnershipAsync"/> allows it. Not made the account in use.</summary>
    public async Task<MinecraftAccount> AddOfflineAsync(string name, CancellationToken ct)
    {
        name = name.Trim();
        if (!IsValidOfflineName(name)) throw new AuthException("A name is 3 to 16 letters, digits or underscores.");
        if (_file.Accounts.Any(a => !a.Offline && string.Equals(a.Username, name, StringComparison.OrdinalIgnoreCase)))
            throw new AuthException("That's your Microsoft account's name, which is already in the list.");
        var status = await CheckOwnershipAsync(ct);
        if (!status.Owned) throw new AuthException(status.Why!);
        lock (_fileLock)
        {
            var uuid = OfflineUuid(name);
            var account = _file.Accounts.FirstOrDefault(a => a.Offline && a.Uuid == uuid);
            if (account is null)
            {
                account = new MinecraftAccount { Offline = true, Uuid = uuid, Username = name };
                _file.Accounts.Add(account);
            }
            Save();
            return account;
        }
    }

    /// <summary>
    /// A launch identity for a game started from Play's offline picker: an offline name (its offline UUID), or a
    /// Microsoft account's own name and UUID (so its worlds' player data stays the same), with no token. Checked like
    /// adding one: only offline, with ownership proven (<see cref="CheckOwnershipAsync"/>).
    /// </summary>
    public async Task<LaunchAccount> GetOfflineLaunchAccountAsync(MinecraftAccount account, CancellationToken ct)
    {
        var status = await CheckOwnershipAsync(ct);
        if (!status.Owned) throw new AuthException(status.Why!);
        lock (_fileLock)
        {
            var saved = _file.Accounts.FirstOrDefault(a => a.Offline == account.Offline && a.Uuid == account.Uuid)
                ?? throw new AuthException("This account isn't in Modal any more.");
            saved.LastPlayedOffline = DateTimeOffset.Now;
            Save();
            return new LaunchAccount(saved.Username, saved.Offline ? OfflineUuid(saved.Username) : saved.Uuid, "0", "0", "legacy");
        }
    }

    /// <summary>Completes a sign-in: exchanges Microsoft tokens for a Minecraft session and saves the account.</summary>
    public async Task<MinecraftAccount> AddAsync(MicrosoftTokens tokens, IProgress<string>? stage, CancellationToken ct)
    {
        var login = await _auth.LoginToMinecraftAsync(tokens, stage, ct);
        await _refreshLock.WaitAsync(ct);
        try
        {
            lock (_fileLock)
            {
                var account = _file.Accounts.FirstOrDefault(a => a.Uuid == login.Uuid) ?? new MinecraftAccount();
                Apply(account, login, tokens, tokens.RefreshToken);
                if (!_file.Accounts.Contains(account)) _file.Accounts.Add(account);
                _file.ActiveUuid = account.Uuid;
                Save();
                // Ready for offline accounts once the internet is gone.
                _ = Task.Run(async () => { try { await RefreshOwnershipAsync(CancellationToken.None); } catch { /* next time */ } });
                return account;
            }
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>Returns a launch identity, refreshing the Minecraft token first when it's close to expiring.</summary>
    public async Task<LaunchAccount> GetLaunchAccountAsync(MinecraftAccount account, CancellationToken ct)
    {
        // An offline account plays only from the offline picker, while a Microsoft account here owns the game.
        if (account.Offline) return await GetOfflineLaunchAccountAsync(account, ct);

        await _refreshLock.WaitAsync(ct);
        try
        {
            string? access;
            string? refresh;
            lock (_fileLock)
            {
                access = SecretProtector.Unprotect(account.AccessTokenProtected);
                if (access is not null && account.AccessTokenExpiresAt >= DateTimeOffset.UtcNow.AddMinutes(10))
                    return new LaunchAccount(account.Username, account.Uuid, access, account.Xuid);
                refresh = SecretProtector.Unprotect(account.RefreshTokenProtected);
            }
            if (refresh is null) throw new AuthException("Please sign in to this account again.");

            // Network calls never hold the file lock: they can resume on the UI thread, which may be switching or
            // removing an account at the same time. Only the short file update below is serialized.
            var tokens = await _auth.RefreshAsync(refresh, account.ClientId, account.TokenScope, ct);
            var login = await _auth.LoginToMinecraftAsync(tokens, null, ct);
            lock (_fileLock)
            {
                Apply(account, login, tokens, string.IsNullOrEmpty(tokens.RefreshToken) ? refresh : tokens.RefreshToken);
                Save();
            }
            return new LaunchAccount(account.Username, account.Uuid, login.AccessToken, account.Xuid);
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private static void Apply(MinecraftAccount account, MinecraftLogin login, MicrosoftTokens tokens, string refreshToken)
    {
        account.ClientId = tokens.ClientId;
        account.TokenScope = tokens.Scope;
        account.Uuid = login.Uuid;
        account.Username = login.Username;
        account.Xuid = login.Xuid;
        account.SkinUrl = login.SkinUrl;
        account.SkinVariant = login.SkinVariant;
        account.AccessTokenProtected = SecretProtector.Protect(login.AccessToken);
        account.AccessTokenExpiresAt = login.ExpiresAt;
        account.RefreshTokenProtected = SecretProtector.Protect(refreshToken);
    }

    private AccountsFile Load()
    {
        try
        {
            if (!File.Exists(_paths.AccountsFile)) return new AccountsFile();
            var text = File.ReadAllText(_paths.AccountsFile);
            try
            {
                return ModalJson.Deserialize<AccountsFile>(text) ?? new AccountsFile();
            }
            catch (JsonException)
            {
                // Kept aside before the next sign-in saves over it; each account read on its own, so one that can't be
                // read (a newer Modal's, a hand edit) doesn't take the others with it
                ModalJson.KeepDamaged(_paths.AccountsFile);
                var node = JsonNode.Parse(text) as JsonObject;
                return new AccountsFile
                {
                    ActiveUuid = node?["activeUuid"] is JsonValue active && active.TryGetValue<string>(out var uuid) ? uuid : null,
                    Accounts = node?["accounts"] is JsonArray list ? ModalJson.DeserializeLenientList<MinecraftAccount>(list) : new(),
                };
            }
        }
        catch
        {
            // nothing readable; the user can sign in again (the damaged file is kept beside it)
        }
        return new AccountsFile();
    }

    private void Save()
    {
        ModalJson.WritePrivateFile(_paths.AccountsFile, _file);
        Changed?.Invoke();
    }
}
