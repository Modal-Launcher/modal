using CommunityToolkit.Mvvm.Input;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

/// <summary>
/// A YouTube video's links, from the button under it: the video and its channel on YouTube, YouTube's Terms of Service
/// (which every app with YouTube's player has to link to) and Google's Privacy Policy. They open in the browser, and the
/// pop-up stays, so more than one can be opened.
/// </summary>
public sealed partial class YouTubeLinksViewModel : DialogViewModel
{
    private YouTubeLinksViewModel(string watchUrl, string? title, string? channel, string? channelUrl)
    {
        var links = new List<YouTubeLink> { new("Watch on YouTube", string.IsNullOrWhiteSpace(title) ? "This video, on its own page" : title, watchUrl) };
        // The address comes from YouTube's answer: nothing but its own site is opened
        if (!string.IsNullOrWhiteSpace(channel) && channelUrl?.StartsWith("https://www.youtube.com/", StringComparison.Ordinal) == true)
            links.Add(new("Channel", channel, channelUrl));
        links.Add(new("YouTube Terms of Service", "They apply to videos you watch in Modal too", "https://www.youtube.com/t/terms"));
        links.Add(new("Google Privacy Policy", "What Google does with your data", "https://policies.google.com/privacy"));
        Links = links;
    }

    public IReadOnlyList<YouTubeLink> Links { get; }

    /// <summary>Shows it. When the video is in What's new, that comes back afterwards.</summary>
    public static async Task ShowAsync(DialogService dialogs, string watchUrl, string? title, string? channel, string? channelUrl)
    {
        var before = dialogs.Current as WhatsNewViewModel;
        await dialogs.ShowAsync(new YouTubeLinksViewModel(watchUrl, title, channel, channelUrl));
        if (before is not null && dialogs.Current is null) _ = dialogs.ShowAsync(before);
    }

    [RelayCommand]
    private static void Open(YouTubeLink link) => Platform.OpenUrl(link.Url);

    [RelayCommand]
    private void Done() => Close();
}

/// <summary>A row: what it is, a line about it, and where it goes.</summary>
public sealed record YouTubeLink(string Name, string Detail, string Url);
