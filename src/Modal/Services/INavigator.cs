using Modal.ViewModels;

namespace Modal.Services;

public enum InstanceTab
{
    Content,
    Logs,
    Files,
    Settings,
}

public interface INavigator
{
    void OpenHome();
    void OpenLibrary();
    void OpenInstance(InstanceViewModel instance, InstanceTab tab = InstanceTab.Content);
    /// <param name="target">Instance to install into, or null to just browse.</param>
    /// <param name="type">Which kind of content to show; null keeps the current tab.</param>
    /// <param name="source">"Modrinth" or "CurseForge" where that kind has both; null keeps the current one.</param>
    void OpenDiscover(InstanceViewModel? target = null, Core.Mods.ContentType? type = null, string? source = null);

    /// <summary>Discover's Plugins tab, for <paramref name="server"/>: what's listed works on it, and Install puts it there.</summary>
    void OpenDiscoverPlugins(ServerViewModel server);
    void OpenSettings();
    void OpenSkins();

    /// <summary>The list of servers.</summary>
    void OpenServers();

    /// <summary>One server's page (the tab it was last on).</summary>
    void OpenServer(ServerViewModel server);
    void OpenPage(PageViewModel page);

    /// <summary>Opens a Modrinth or CurseForge project's page; installs from it go to <paramref name="target"/>.</summary>
    void OpenProject(Core.Mods.ModSearchHit hit, InstanceViewModel? target);

    /// <summary>Opens a Modrinth creator's profile (Modrinth only: CurseForge's API has no profiles).</summary>
    void OpenCreator(string usernameOrId);

    /// <summary>Opens Discover searching for <paramref name="query"/> (in the kind of content given).</summary>
    void SearchDiscover(string query, InstanceViewModel? target, Core.Mods.ContentType type);

    /// <summary>The page being shown (detail pages remember it to go back).</summary>
    PageViewModel? CurrentPage { get; }

    /// <summary>Discover, which also does the installing for other pages (Home's recommendations).</summary>
    ViewModels.Pages.DiscoverViewModel Discover { get; }
}
