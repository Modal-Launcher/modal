using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Auth;
using Modal.Core.Settings;
using Modal.Services;
using Modal.ViewModels.Dialogs;

namespace Modal.ViewModels;

/// <summary>One of the tour's steps that just explains: a heading, a few lines, and the plain facts under them.</summary>
public sealed record OnboardingStep(string Title, string Text, IReadOnlyList<OnboardingFact> Facts);

/// <summary>A fact a step lists: what it's about, and the fact.</summary>
public sealed record OnboardingFact(string Label, string Text);

/// <summary>A step's name in the row along the top: done (and clickable), the one you're on, or still to come.</summary>
public sealed partial class OnboardingMark : ObservableObject
{
    public OnboardingMark(string name) => Name = name;

    public string Name { get; }

    [ObservableProperty] private bool _isDone;
    [ObservableProperty] private bool _isCurrent;
}

/// <summary>
/// The welcome tour, shown once after Modal is installed: agreeing to the Terms of Use (OnboardingViewModel.Terms, the one
/// step that can't be skipped), what an instance is, Discover, picking how Modal looks (Cards
/// or Lines, and the theme), then signing in with Microsoft (which can be skipped). Signing in happens right here, in
/// the tour's own column. Someone who has instances in Prism Launcher can bring them along (OnboardingViewModel.Prism).
/// Beside it all, a working Modal to try (<see cref="Demo"/>).
/// </summary>
public sealed partial class OnboardingViewModel : ObservableObject
{
    private readonly AppServices _services;

    /// <summary>The sign-in under way (the same as Login, but read without raising changes).</summary>
    private LoginViewModel? _current;

    private bool _loading;

    public OnboardingViewModel(AppServices services)
    {
        _services = services;
        var prism = services.Prism.FindAsync(); // there by the time the demo is, as a rule
        if (TermsGate.IsClosed(services)) _steps.Insert(0, Step.Terms);
        StartDemo();
        Marks = new(_steps.Select(step => new OnboardingMark(NameOf(step))));
        _loading = true;
        SelectedLayout = S.LinesLayout ? "Lines" : "Cards";
        SelectedTheme = services.Themes.Find(S.CustomThemeId) is null ? S.Theme.ToString() : null;
        _loading = false;
        RefreshAccount();
        UpdateMarks();
        _ = AddPrismStepAsync(prism);
    }

    private LauncherSettings S => _services.Settings.Current;

    public OnboardingStep Instances { get; } = new("Each instance is its own Minecraft",
        "An instance keeps its own version, mods, worlds and settings, so a 200-mod pack never touches your vanilla " +
        "survival world. The Modal beside this works, with sample instances: try it.",
        new OnboardingFact[]
        {
            new("Loaders", "Vanilla, Fabric, Forge, NeoForge and Quilt"),
            new("Versions", "Every release, and snapshots too"),
            new("Java", "Picked and downloaded for each version"),
        });

    public OnboardingStep Discover { get; } = new("Modrinth and CurseForge, in one search",
        "Browse both without leaving Modal, and install into any instance with one click.",
        new OnboardingFact[]
        {
            new("Kinds", "Mods, modpacks, resource packs, data packs, shaders, worlds, skins and servers"),
            new("Files", "Made for your version and loader"),
            new("Dependencies", "Installed with it, like Fabric API for Sodium"),
        });

    public OnboardingStep Appearance { get; } = new("Lines or cards",
        "Cards puts each part of a page in its own box. Lines keeps pages open, divided by thin lines. Modal beside " +
        "this changes as you choose, and both are in Settings later.", Array.Empty<OnboardingFact>());

    private enum Step
    {
        Terms,
        Instances,
        Discover,
        Appearance,
        Prism,
        FirstInstance,
        SignIn,
    }

    /// <summary>The steps, in order (the one for Prism Launcher only when there's something in it).</summary>
    private readonly List<Step> _steps = new() { Step.Instances, Step.Discover, Step.Appearance, Step.FirstInstance, Step.SignIn };

    private Step Current => _steps[Index];

    private static string NameOf(Step step) => step switch
    {
        Step.Terms => "Terms",
        Step.Instances => "Instances",
        Step.Discover => "Discover",
        Step.Appearance => "Appearance",
        Step.Prism => "Prism Launcher",
        Step.FirstInstance => "Your instance",
        _ => "Account",
    };

    /// <summary>The steps' names, along the top.</summary>
    public ObservableCollection<OnboardingMark> Marks { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStep1), nameof(IsStep2), nameof(IsStep3), nameof(IsPrismStep), nameof(IsFirstInstanceStep), nameof(IsSignInStep),
        nameof(CanGoBack), nameof(IsTourStep), nameof(ShowSkip), nameof(IsPickingFromPrism), nameof(ShowSkipTour), nameof(IsMakingFirstStep), nameof(ShowNext), nameof(SkipTourText),
        nameof(IsTermsStep), nameof(MustAgree))]
    private int _index;

    /// <summary>"Skip for now", on the sign-in step when no one's signed in (not while signing in: that has its own Back).</summary>
    public bool ShowSkip => IsSignInStep && !HasAccount && !IsSigningIn;

    public bool IsStep1 => Current == Step.Instances;
    public bool IsStep2 => Current == Step.Discover;
    public bool IsStep3 => Current == Step.Appearance;
    public bool IsPrismStep => Current == Step.Prism;
    public bool IsFirstInstanceStep => Current == Step.FirstInstance;
    public bool IsSignInStep => Current == Step.SignIn;
    public bool IsTourStep => !IsSignInStep;
    public bool CanGoBack => Index > 0 && !IsSigningIn;

    partial void OnIndexChanged(int value)
    {
        UpdateMarks();
        ShowStepInDemo();
    }

    // ------------------------------------------------------------ the working Modal beside the words

    private AppServices? _demoServices;
    private ListenerScope? _demoListeners;

    /// <summary>
    /// Modal itself, working, beside the words: sample instances and screenshots, everything else real (searching,
    /// installing into the samples, making instances, settings, signing in), except that Play and servers start nothing.
    /// Each step opens the page it's about; between steps it's the player's to use.
    /// </summary>
    [ObservableProperty] private MainWindowViewModel? _demo;

    private void StartDemo()
    {
        try
        {
            // Its pages listen to the player's own settings, accounts and live counts for as long as they live: those
            // listeners go with it at the end (see StopDemo).
            _demoListeners = new ListenerScope()
                .Watch(_services.Accounts, nameof(_services.Accounts.Changed))
                .Watch(_services.Settings, nameof(_services.Settings.Changed))
                .Watch(_services.LiveCounts, nameof(_services.LiveCounts.Changed))
                // and the modules (the same ones as the player's) and the season's look
                .Watch(_services.Modules, nameof(_services.Modules.SurfacesUpdated))
                .Watch(_services.Modules, nameof(_services.Modules.SidebarLabelsChanged))
                .Watch(_services.Modules.Items, nameof(_services.Modules.Items.CollectionChanged))
                .Watch(Halloween.Current, nameof(Halloween.Current.PropertyChanged))
                .Watch(Christmas.Current, nameof(Christmas.Current.PropertyChanged));
            _demoServices = AppServices.CreateDemo(_services);
            Demo = new MainWindowViewModel(_demoServices);
            ShowStepInDemo();
        }
        catch (Exception ex)
        {
            // Without it the tour is still the tour: the words, and the picture's region empty.
            UsageLog.Note("tour", "couldn't start the working Modal: " + ex.Message);
            StopDemo();
        }
    }

    private void ShowStepInDemo()
    {
        if (Demo is not { } demo) return;
        demo.Dialog?.Dismiss();
        switch (Current)
        {
            case Step.Terms or Step.Instances or Step.Prism:
                demo.OpenLibrary();
                break;
            case Step.Discover:
                demo.OpenDiscover();
                break;
            case Step.Appearance:
                // An instance with mods (the clearest difference between Cards and Lines), not one just made
                var instances = _demoServices?.InstanceStore.All.Where(i => !ReferenceEquals(i, _demoFirst)).ToList() ?? new();
                if ((instances.FirstOrDefault(HasMods) ?? instances.FirstOrDefault()) is { } instance) demo.OpenInstance(instance);
                else demo.OpenLibrary();
                break;
            case Step.FirstInstance:
                // The one they made, once made: theirs to look round (and the library it went into, before)
                if (_demoFirst is { } first) demo.OpenInstance(first);
                else demo.OpenLibrary();
                break;
            default:
                demo.OpenHome();
                break;
        }
    }

    private static bool HasMods(InstanceViewModel instance)
    {
        try
        {
            return Directory.Exists(instance.Model.ModsDirectory) && Directory.EnumerateFiles(instance.Model.ModsDirectory).Any();
        }
        catch (IOException)
        {
            return false;
        }
    }

    private void StopDemo()
    {
        if (Demo is { } demo)
        {
            // A dialog left open (Settings) and the page shown let go of what they listen to, as when they close;
            // Discover stops its network listeners and its offline check.
            demo.Dialog?.Dismiss();
            demo.CurrentPage.OnNavigatedFrom();
            demo.Discover.Release();
        }
        Demo = null;
        _demoListeners?.Release();
        _demoListeners = null;
        _demoServices?.DeleteDemoFiles();
        _demoServices = null;
    }

    private void UpdateMarks()
    {
        for (var i = 0; i < Marks.Count; i++)
        {
            Marks[i].IsDone = i < Index;
            Marks[i].IsCurrent = i == Index;
        }
    }

    [RelayCommand]
    private void Next()
    {
        if (Index < _steps.Count - 1 && !MustAgree) Index++;
    }

    /// <summary>
    /// "Skip tour" (or Esc): straight to signing in, the one step that matters. Tours people can't skip get skipped in
    /// spirit anyway: clicked through unread.
    /// </summary>
    [RelayCommand]
    private void SkipTour()
    {
        if (IsTourStep && !IsSigningIn && !MustAgree) Index = _steps.Count - 1;
    }

    [RelayCommand]
    private void Back()
    {
        if (!CanGoBack) return;
        Index--;
    }

    /// <summary>Clicking a step's name goes back to it (only ones already seen).</summary>
    [RelayCommand]
    private void GoTo(OnboardingMark mark)
    {
        var target = Marks.IndexOf(mark);
        if (target >= 0 && target < Index && !IsSigningIn) Index = target;
    }

    // ------------------------------------------------------------ how Modal looks

    // The same choices as Settings › Appearance, saved and put on as they're picked (the whole window changes with them).

    public IReadOnlyList<string> Layouts { get; } = new[] { "Lines", "Cards" };

    [ObservableProperty] private string _selectedLayout = "Lines";

    partial void OnSelectedLayoutChanged(string value)
    {
        if (_loading) return;
        S.LinesLayout = value == "Lines";
        _services.Settings.Save();
    }

    public IReadOnlyList<string> Themes { get; } = new[] { "Dark", "Light", "System" };

    /// <summary>The built-in theme picked; none while one of the player's own is in use (a reinstall that kept it).</summary>
    [ObservableProperty] private string? _selectedTheme = "Dark";

    partial void OnSelectedThemeChanged(string? value)
    {
        if (_loading || value is null) return;
        S.Theme = Enum.Parse<ThemePreference>(value);
        S.CustomThemeId = null;
        ThemeService.Apply(S.Theme);
        _services.Settings.Save();
    }

    // ------------------------------------------------------------ their first instance

    // Made by the player, here: named, a way to play and an icon picked, then Create. People value what they own more
    // than the same thing not yet theirs (the endowment effect: Kahneman, Knetsch & Thaler 1990), and more again what
    // they made or shaped themselves (the IKEA effect: Norton, Mochon & Ariely 2012; "I designed it myself": Franke,
    // Schreier & Kaiser 2010), as long as the making is small and ends in something finished. So: three quick choices
    // that visibly shape the result, a clear moment it's made, and the instance right there in the Modal beside the
    // words to look round (handling a thing makes it feel more one's own: Peck & Shu 2009). After the tour it's in
    // their library for real, and the last step offers to open it. No pressure the other way: it can be left out, and
    // nothing is said about losing anything; nothing downloads until Play.

    public OnboardingStep FirstInstance => new(HasImported ? "Make a new instance" : "Make your first instance",
        "Name it and pick how you'll play. Nothing downloads until you press Play.", Array.Empty<OnboardingFact>());

    public IReadOnlyList<string> PlayStyles { get; } = new[] { "Vanilla", "With mods" };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FirstNamePlaceholder))]
    private string _selectedPlayStyle = "Vanilla";

    [ObservableProperty] private string _firstName = "";

    public string FirstNamePlaceholder => SelectedPlayStyle == "Vanilla" ? "Survival" : "Modded";

    /// <summary>Its icon: the one every instance starts with (its letter), or a picture of their own.</summary>
    public IReadOnlyList<string> IconStyles { get; } = new[] { "Default", "Custom" };

    [ObservableProperty] private string _selectedIconStyle = "Default";

    /// <summary>The picture picked for "Custom" (its bytes and type), and a preview of it.</summary>
    private (byte[] Bytes, string Extension)? _firstPicture;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFirstPicture))]
    private Avalonia.Media.Imaging.Bitmap? _firstPicturePreview;

    public bool HasFirstPicture => FirstPicturePreview is not null;

    private bool _pickingPicture;

    partial void OnSelectedIconStyleChanged(string value)
    {
        if (_pickingPicture) return;
        if (value == "Custom" && _firstPicture is null) _ = PickFirstPictureAsync();
    }

    /// <summary>A picture for its icon (PNG, JPEG, WebP, GIF, BMP). Nothing picked: back to Default.</summary>
    [RelayCommand]
    private async Task PickFirstPictureAsync()
    {
        if (_services.MainWindow?.StorageProvider is not { } storage) return;
        _pickingPicture = true;
        try
        {
            var files = await storage.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = "Choose a picture for its icon",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new Avalonia.Platform.Storage.FilePickerFileType("Pictures") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.gif", "*.bmp" } },
                },
            });
            if (files.Count > 0)
            {
                await using var stream = await files[0].OpenReadAsync();
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms);
                var bytes = ms.ToArray();
                using var check = new MemoryStream(bytes);
                var preview = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(check, 96); // can it be shown?
                _firstPicture = (bytes, Path.GetExtension(files[0].Name));
                FirstPicturePreview = preview;
                FirstError = null;
            }
        }
        catch (Exception)
        {
            FirstError = "Couldn't use that picture. Pick a PNG, JPEG, WebP, GIF or BMP image.";
        }
        finally
        {
            SelectedIconStyle = _firstPicture is null ? "Default" : "Custom";
            _pickingPicture = false;
        }
    }

    /// <summary>The instance, with its picture when they picked one.</summary>
    private InstanceViewModel MakeInstance(AppServices services, FirstInstancePlan plan)
    {
        var instance = services.Instances.Create(plan.Name, plan.GameVersion, plan.Loader, plan.LoaderVersion);
        if (plan.Picture is { } picture)
        {
            instance.SetIconImage(picture.Bytes, picture.Extension);
            services.Instances.Save(instance);
        }
        return services.InstanceStore.Add(instance);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMakingFirst))]
    [NotifyCanExecuteChangedFor(nameof(CreateFirstCommand))]
    private bool _isCreatingFirst;

    [ObservableProperty] private string? _firstError;

    /// <summary>What they made: its name, versions and icon, made for real when the tour ends.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFirst), nameof(IsMakingFirst), nameof(IsMakingFirstStep), nameof(ShowNext), nameof(SkipTourText), nameof(FirstMadeText), nameof(SignInText), nameof(FinalOpenText),
        nameof(EndsWithImported), nameof(EndsWithNew))]
    private FirstInstancePlan? _first;

    public bool HasFirst => First is not null;

    /// <summary>On the step, still choosing: Create takes Next's place, and leaving it out reads "Not now".</summary>
    public bool IsMakingFirstStep => IsFirstInstanceStep && First is null;

    public bool ShowNext => IsTourStep && !IsMakingFirstStep && !IsPickingFromPrism && !MustAgree;

    public string SkipTourText => IsMakingFirstStep ? "Not now" : "Skip tour";
    public bool IsMakingFirst => First is null;

    public string FirstMadeText => First is { } f ? $"{f.Name} is in your library" : "";

    /// <summary>Its stand-in in the Modal beside the words.</summary>
    private InstanceViewModel? _demoFirst;

    [RelayCommand(CanExecute = nameof(CanCreateFirst))]
    private async Task CreateFirstAsync()
    {
        IsCreatingFirst = true;
        FirstError = null;
        try
        {
            var modded = SelectedPlayStyle != "Vanilla";
            var manifest = await _services.Manifest.GetAsync();
            var game = manifest.Versions.FirstOrDefault(v => v.IsRelease)?.Id
                       ?? throw new InvalidOperationException("Mojang's version list is empty.");
            string? loaderVersion = null;
            if (modded)
            {
                var versions = await _services.Loader(Core.Loaders.LoaderType.Fabric).GetVersionsAsync(game);
                loaderVersion = (versions.FirstOrDefault(v => v.Recommended) ?? versions.FirstOrDefault())?.Version
                                ?? throw new InvalidOperationException($"Fabric isn't out for Minecraft {game} yet.");
            }
            var name = string.IsNullOrWhiteSpace(FirstName) ? Translation.Text(FirstNamePlaceholder) ?? FirstNamePlaceholder : FirstName.Trim();
            First = new FirstInstancePlan(name, game, modded ? Core.Loaders.LoaderType.Fabric : Core.Loaders.LoaderType.Vanilla,
                loaderVersion, SelectedIconStyle == "Custom" ? _firstPicture : null);
            ShowFirstInDemo();
        }
        catch (Exception ex)
        {
            FirstError = ex is HttpRequestException
                ? "Couldn't reach Mojang to find the newest version. Check your internet connection, or make one later."
                : "Couldn't make it: " + ex.Message;
        }
        finally
        {
            IsCreatingFirst = false;
        }
    }

    private bool CanCreateFirst() => !IsCreatingFirst;

    /// <summary>"Change it": back to the choices (the stand-in goes; the choices stay as they were).</summary>
    [RelayCommand]
    private void ChangeFirst()
    {
        RemoveFirstFromDemo();
        First = null;
        ShowStepInDemo();
    }

    private void ShowFirstInDemo()
    {
        RemoveFirstFromDemo();
        if (_demoServices is not { } demo || First is not { } plan) return;
        try
        {
            _demoFirst = MakeInstance(demo, plan);
        }
        catch (Exception ex)
        {
            UsageLog.Note("tour", "couldn't show the first instance: " + ex.Message);
        }
        ShowStepInDemo();
    }

    private void RemoveFirstFromDemo()
    {
        if (_demoFirst is null || _demoServices is not { } demo) return;
        try
        {
            demo.InstanceStore.Remove(_demoFirst);
            demo.Instances.Delete(_demoFirst.Model);
        }
        catch (Exception ex)
        {
            UsageLog.Note("tour", "couldn't take the first instance out of the sample: " + ex.Message);
        }
        _demoFirst = null;
    }

    /// <summary>The one they made, put in their library (once, as the tour ends).</summary>
    private void CreateFirstForReal()
    {
        if (First is not { } plan || FirstMade is not null) return;
        try
        {
            FirstMade = MakeInstance(_services, plan);
            UsageLog.Note("tour", $"made a first instance ({plan.Loader} {plan.GameVersion})");
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't add " + plan.Name, ex.Message);
        }
    }

    /// <summary>Their first instance, in their library (after the tour).</summary>
    public InstanceViewModel? FirstMade { get; private set; }

    public string FinalOpenText => First is { } f ? "Open " + f.Name : "";

    [RelayCommand]
    private void StartWithFirst()
    {
        StartWith = OnboardingNext.FirstInstance;
        Finish();
    }

    // ------------------------------------------------------------ signing in

    /// <summary>Someone's signed in already (the tour shown again from Settings, or kept from a previous install).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAccount), nameof(NeedsAccount), nameof(ShowSkip), nameof(SignInTitle), nameof(SignInText))]
    private MinecraftAccount? _account;

    public bool HasAccount => Account is not null;

    public string SignInTitle => HasAccount ? "You're signed in" : "Sign in to play";

    public string SignInText => HasAccount
        ? "Your Microsoft account is ready, so Play works straight away. Switch or add accounts any time from the bottom of the sidebar."
        : (First is { } first
            ? $"Use the Microsoft account that owns Java Edition, and {first.Name} is ready to play."
            : "Use the Microsoft account that owns Java Edition.")
          + (HasImported ? " Modal doesn't copy your account from Prism Launcher." : "");
    public bool NeedsAccount => Account is null && !IsSigningIn;

    /// <summary>What signing in brings, and how it's safe (shown with the ways to sign in).</summary>
    public OnboardingStep SignIn { get; } = new("Sign in to play", "",
        new OnboardingFact[]
        {
            new("Unlocks", "Online play, Realms and your skins"),
            new("Password", "Stays with Microsoft, never in Modal"),
            new("Later", "Switch or add accounts from the sidebar"),
        });

    /// <summary>The sign-in under way, shown in place of the step's own buttons.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSigningIn), nameof(NeedsAccount), nameof(CanGoBack), nameof(ShowSkip))]
    private LoginViewModel? _login;

    public bool IsSigningIn => Login is not null;

    private void RefreshAccount() => Account = _services.Accounts.Active;

    [RelayCommand]
    private Task SignInAsync() => StartSignInAsync(login => login.SignInCommand.Execute(null));

    [RelayCommand]
    private Task UseDeviceCodeAsync() => StartSignInAsync(login => login.UseDeviceCodeCommand.Execute(null));

    private async Task StartSignInAsync(Action<LoginViewModel> start)
    {
        StopSignIn();
        var login = LoginViewModel.Inline(_services);
        _current = login;
        Login = login;
        // "Use a different method" (or Try again) goes back to the step's own buttons.
        login.PropertyChanged += OnLoginChanged;
        start(login);
        var result = await login.Result;
        if (!ReferenceEquals(_current, login)) return; // given up on meanwhile
        StopSignIn();
        if (result is MinecraftAccount account)
        {
            Account = account;
            Finish();
        }
    }

    private void OnLoginChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LoginViewModel.Step) && sender is LoginViewModel { Step: LoginStep.Intro } login && ReferenceEquals(login, _current))
            StopSignIn();
    }

    private void StopSignIn()
    {
        if (_current is { } login)
        {
            login.PropertyChanged -= OnLoginChanged;
            login.OnClosed(); // stops waiting for the browser or the code
        }
        _current = null;
        Login = null;
    }

    // ------------------------------------------------------------ the end

    /// <summary>"Skip for now": sign in later from the sidebar.</summary>
    [RelayCommand]
    private void Skip() => Finish();

    /// <summary>Already signed in: into Modal.</summary>
    [RelayCommand]
    private void Done() => Finish();

    /// <summary>
    /// What to do first, once signed in: the tour ends on a real first step (a new instance, or a modpack to install)
    /// rather than on an empty Home, so the first thing done in Modal is the thing it's for.
    /// </summary>
    public OnboardingNext StartWith { get; private set; }

    [RelayCommand]
    private void StartWithInstance()
    {
        StartWith = OnboardingNext.NewInstance;
        Finish();
    }

    [RelayCommand]
    private void StartWithModpacks()
    {
        StartWith = OnboardingNext.Modpacks;
        Finish();
    }

    /// <summary>Raised once, when the tour's over (signed in, skipped, or done).</summary>
    public event Action? Finished;

    private bool _finished;

    private void Finish()
    {
        if (_finished) return;
        _finished = true;
        StopSignIn();
        // After the fade (the working Modal stays on screen while the tour fades away).
        Avalonia.Threading.DispatcherTimer.RunOnce(StopDemo, TimeSpan.FromMilliseconds(600));
        LeavePrism();
        CreateFirstForReal();
        _services.Settings.Current.OnboardingDone = true;
        _services.Settings.Save();
        Finished?.Invoke();
    }
}

/// <summary>Where the tour hands over (see OnboardingViewModel.StartWith).</summary>
public enum OnboardingNext
{
    Home,
    NewInstance,
    Modpacks,
    FirstInstance,
    Instances,
}

/// <summary>The first instance made in the tour: made for real as the tour ends.</summary>
public sealed record FirstInstancePlan(string Name, string GameVersion, Modal.Core.Loaders.LoaderType Loader, string? LoaderVersion,
    (byte[] Bytes, string Extension)? Picture);
