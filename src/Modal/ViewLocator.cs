using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Modal.Services;
using Modal.ViewModels;
using Modal.ViewModels.Dialogs;
using Modal.ViewModels.Pages;
using Modal.Views.Dialogs;
using Modal.Views.Pages;

namespace Modal;

/// <summary>Maps page and dialog view models to their views (explicitly, so it's trim-safe).</summary>
public sealed class ViewLocator : IDataTemplate
{
    public Control? Build(object? data) => data switch
    {
        HomeViewModel => new HomeView(),
        LibraryViewModel => new LibraryView(),
        InstanceDetailViewModel => new InstanceDetailView(),
        DiscoverViewModel => new DiscoverView(),
        ProjectDetailViewModel => new ProjectDetailView(),
        CreatorViewModel => new CreatorView(),
        SettingsViewModel => new SettingsView(),
        SkinsViewModel => new SkinsView(),
        SkinEditorViewModel => new SkinEditorView(),
        ServersViewModel => new ServersView(),
        ServerDetailViewModel => new ServerDetailView(),
        NewServerViewModel => new NewServerView(),
        ScreenshotsViewModel => new ScreenshotsView(),
        BannerEditorViewModel => new BannerEditorView(),
        InstanceBannerViewModel => new InstanceBannerView(),
        NewInstanceViewModel => new NewInstanceView(),
        ImportPrismViewModel => new ImportPrismView(),
        ImportSkinViewModel => new ImportSkinView(),
        CategoryNameViewModel => new CategoryNameView(),
        InstallTargetViewModel => new InstallTargetView(),
        PackPlaceViewModel => new PackPlaceView(),
        PluginServerViewModel => new PluginServerView(),
        LinkInstallViewModel => new LinkInstallView(),
        LoginViewModel => new LoginView(),
        ConfirmViewModel => new ConfirmView(),
        OfflinePlayViewModel => new OfflinePlayView(),
        SandboxIntroViewModel => new SandboxIntroView(),
        SecurityNoticeViewModel => new SecurityNoticeView(),
        WhatsNewViewModel => new WhatsNewView(),
        YouTubeLinksViewModel => new YouTubeLinksView(),
        MalwareFoundViewModel => new MalwareFoundView(),
        MalwareBlockedViewModel => new MalwareBlockedView(),
        CriticalUpdateViewModel => new CriticalUpdateView(),
        TermsViewModel => new TermsView(),
        CrashViewModel => new CrashView(),
        WearIfViewModel => new WearIfView(),
        ModpackVersionsViewModel => new ModpackVersionsView(),
        ModpackChangesViewModel => new ModpackChangesView(),
        LoaderSwitchViewModel => new LoaderSwitchView(),
        ShareModsViewModel => new ShareModsView(),
        FriendListViewModel => new FriendListView(),
        FriendModsViewModel => new FriendModsView(),
        ModulePageViewModel => new ModulePageView(),
        ModuleInstallViewModel => new ModuleInstallView(),
        ModulePopupViewModel => new ModulePopupView(),
        ModuleConsentViewModel => new ModuleConsentView(),
        _ => new TextBlock { Text = "No view for " + data?.GetType().Name },
    };

    public bool Match(object? data) => data is PageViewModel or DialogViewModel;
}
