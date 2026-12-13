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
        ImportSkinViewModel => new ImportSkinView(),
        InstallTargetViewModel => new InstallTargetView(),
        LinkInstallViewModel => new LinkInstallView(),
        LoginViewModel => new LoginView(),
        ConfirmViewModel => new ConfirmView(),
        SandboxIntroViewModel => new SandboxIntroView(),
        SecurityNoticeViewModel => new SecurityNoticeView(),
        CriticalUpdateViewModel => new CriticalUpdateView(),
        CrashViewModel => new CrashView(),
        WearIfViewModel => new WearIfView(),
        ModpackVersionsViewModel => new ModpackVersionsView(),
        ModpackChangesViewModel => new ModpackChangesView(),
        ModulePageViewModel => new ModulePageView(),
        ModuleInstallViewModel => new ModuleInstallView(),
        ModulePopupViewModel => new ModulePopupView(),
        ModuleConsentViewModel => new ModuleConsentView(),
        _ => new TextBlock { Text = "No view for " + data?.GetType().Name },
    };

    public bool Match(object? data) => data is PageViewModel or DialogViewModel;
}
