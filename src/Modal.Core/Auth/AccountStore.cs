using Modal.Core.Launch;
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
}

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

    public IReadOnlyList<MinecraftAccount> Accounts => _file.Accounts;

    public MinecraftAccount? Active =>
        _file.Accounts.FirstOrDefault(a => a.Uuid == _file.ActiveUuid) ?? _file.Accounts.FirstOrDefault();

    public void SetActive(MinecraftAccount account)
    {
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
            if (_file.ActiveUuid == account.Uuid) _file.ActiveUuid = _file.Accounts.FirstOrDefault()?.Uuid;
            Save();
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
            if (File.Exists(_paths.AccountsFile))
                return ModalJson.Deserialize<AccountsFile>(File.ReadAllText(_paths.AccountsFile)) ?? new AccountsFile();
        }
        catch
        {
            // ignore a corrupt file; the user can sign in again
        }
        return new AccountsFile();
    }

    private void Save()
    {
        ModalJson.WritePrivateFile(_paths.AccountsFile, _file);
        Changed?.Invoke();
    }
}
