using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Auth;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

public enum LoginStep
{
    Intro,
    Browser,
    DeviceCode,
    Working,
    Success,
    Error,
}

/// <summary>
/// The Microsoft sign-in flow. "Continue with Microsoft" opens the system browser (so password managers,
/// passkeys and 2FA all work) and catches the redirect locally; a device code is offered for
/// signing in on another device.
/// </summary>
public sealed partial class LoginViewModel : DialogViewModel
{
    private readonly AppServices _services;
    private CancellationTokenSource? _cts;

    private LoginViewModel(AppServices services)
    {
        _services = services;
        _step = LoginStep.Intro;
    }

    public static async Task<MinecraftAccount?> ShowAsync(AppServices services)
        => await services.Dialogs.ShowAsync(new LoginViewModel(services)) as MinecraftAccount;

    /// <summary>
    /// The same sign-in shown inside another screen (the welcome tour), which has its own intro and its own way back:
    /// no intro or close button here, and no fixed width. <see cref="DialogViewModel.Result"/> says how it ended.
    /// </summary>
    public static LoginViewModel Inline(AppServices services) => new(services) { IsInline = true };

    public bool IsInline { get; private init; }

    public bool ShowIntro => IsIntro && !IsInline;
    public bool ShowClose => CanDismiss && !IsInline;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIntro), nameof(IsBrowser), nameof(IsDeviceCode),
        nameof(IsWorking), nameof(IsSuccess), nameof(IsError), nameof(CanDismiss), nameof(ShowIntro), nameof(ShowClose))]
    private LoginStep _step;

    public bool IsIntro => Step == LoginStep.Intro;
    public bool IsBrowser => Step == LoginStep.Browser;
    public bool IsDeviceCode => Step == LoginStep.DeviceCode;
    public bool IsWorking => Step == LoginStep.Working;
    public bool IsSuccess => Step == LoginStep.Success;
    public bool IsError => Step == LoginStep.Error;

    public override bool CanDismiss => Step is not (LoginStep.Working or LoginStep.Success);

    [ObservableProperty] private string? _userCode;
    [ObservableProperty] private string? _verificationUri;
    [ObservableProperty] private string? _authUrl;
    [ObservableProperty] private string _workingText = "Signing in";
    [ObservableProperty] private string? _errorText;
    [ObservableProperty] private string? _accountName;

    /// <summary>Whoever signed in, for the picture.</summary>
    [ObservableProperty] private BlockArt? _head;

    public override void OnClosed() => _cts?.Cancel();

    // ------------------------------------------------------------ flows

    /// <summary>"Continue with Microsoft": Microsoft's page in the player's own browser, which comes back to a temporary local listener.</summary>
    [RelayCommand]
    private async Task SignInAsync()
    {
        var ct = Restart();
        Step = LoginStep.Browser;
        try
        {
            var tokens = await _services.Auth.SignInWithBrowserAsync(uri =>
            {
                AuthUrl = uri.ToString();
                Platform.OpenUrl(AuthUrl);
            }, ct);
            await CompleteAsync(tokens, ct);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // The player went back or closed the dialog; nothing to report.
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    [RelayCommand]
    private async Task UseDeviceCodeAsync()
    {
        var ct = Restart();
        Step = LoginStep.Working;
        WorkingText = "Getting a sign-in code";
        try
        {
            var info = await _services.Auth.StartDeviceCodeAsync(ct);
            UserCode = info.UserCode;
            VerificationUri = info.VerificationUri;
            Step = LoginStep.DeviceCode;
            var tokens = await _services.Auth.CompleteDeviceCodeAsync(info, ct);
            await CompleteAsync(tokens, ct);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // The player went back or closed the dialog; nothing to report.
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    private async Task CompleteAsync(MicrosoftTokens tokens, CancellationToken ct)
    {
        Step = LoginStep.Working;
        WorkingText = "Signing in to Xbox Live";
        var account = await _services.Accounts.AddAsync(tokens, new Progress<string>(s => WorkingText = s), ct);
        AccountName = account.Username;
        // Their skin first (if it doesn't take long), so it's really them who comes up in the picture.
        if (account.SkinUrl is { Length: > 0 } skin && _services.Images is { } images)
            await Task.WhenAny(images.GetAsync(skin, decodeWidth: 0), Task.Delay(1500, ct));
        Head = account.SkinUrl is { Length: > 0 } ? BlockArt.Head(account.SkinUrl, account.Username) : BlockArt.DefaultHead;
        Step = LoginStep.Success;
        await Task.Delay(BlockScene.IsWatched ? 1900 : 1300, ct);
        Close(account);
    }

    private void Fail(Exception ex)
    {
        ErrorText = ex switch
        {
            AuthException => ex.Message,
            HttpRequestException => "Couldn't reach Microsoft. Check your internet connection and try again.",
            _ => "Something went wrong while signing in: " + ex.Message,
        };
        Step = LoginStep.Error;
    }

    private CancellationToken Restart()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        return _cts.Token;
    }

    // ------------------------------------------------------------ small actions

    [RelayCommand]
    private void Back()
    {
        _cts?.Cancel();
        Step = LoginStep.Intro;
    }

    [RelayCommand]
    private void ReopenBrowser()
    {
        if (AuthUrl is not null) Platform.OpenUrl(AuthUrl);
    }

    [RelayCommand]
    private async Task CopyAuthLinkAsync()
    {
        if (AuthUrl is not null && await Platform.CopyAsync(AuthUrl)) _services.Toasts.Success("Link copied");
    }

    [RelayCommand]
    private async Task CopyCodeAsync()
    {
        if (UserCode is not null && await Platform.CopyAsync(UserCode)) _services.Toasts.Success("Code copied");
    }

    [RelayCommand]
    private void OpenVerificationPage()
    {
        if (VerificationUri is not null) Platform.OpenUrl(VerificationUri);
    }

    [RelayCommand]
    private void Cancel() => Dismiss();
}
