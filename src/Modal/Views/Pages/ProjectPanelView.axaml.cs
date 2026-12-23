using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Modal.ViewModels.Pages;

namespace Modal.Views.Pages;

/// <summary>A project in Discover's side panel (the same view model as the full page, laid out for a narrow column).</summary>
public partial class ProjectPanelView : UserControl
{
    private readonly ScrollViewer? _scroller;
    private readonly Control? _tabs;
    private readonly Control? _content;
    private readonly Grid? _identity;
    private readonly Control? _title;
    private readonly SelectableTextBlock? _titleText;
    private ProjectDetailViewModel? _vm;

    public ProjectPanelView()
    {
        AvaloniaXamlLoader.Load(this);
        _scroller = this.FindControl<ScrollViewer>("PanelScroller");
        _tabs = this.FindControl<Control>("TabBar");
        _content = this.FindControl<Control>("PanelContent");
        _identity = this.FindControl<Grid>("Identity");
        _title = this.FindControl<Control>("TitleBlock");
        _titleText = this.FindControl<SelectableTextBlock>("TitleText");
        if (_identity is not null) _identity.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) PlaceTitle();
        };
        // Someone picked from "and 3 more" closes that list (right after the click: closing it first would cut the row
        // off from its command)
        if (this.FindControl<Button>("MoreCreators")?.Flyout is Flyout { Content: Control everyone } flyout)
            everyone.AddHandler(Button.ClickEvent, (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(flyout.Hide));
        _memory = new Modal.Controls.ScrollMemory(this, () => _scroller, () => _vm?.ScrollOffsets, () => _vm is null ? null : "panel " + _vm.ScrollSection,
            () => _vm is { IsWarmingUp: false, IsSectionWarmingUp: false, IsLoadingVersions: false });
        if (_scroller is not null)
            _scroller.ScrollChanged += (_, _) =>
            {
                _memory.Scrolled();
                LoadMoreIfNearEnd();
            };
    }

    private readonly Modal.Controls.ScrollMemory _memory;

    /// <summary>Room kept beside the name for the panel's buttons, which sit there pinned (set by Discover).</summary>
    public double TitleInset
    {
        set
        {
            _titleInset = value;
            PlaceTitle();
        }
    }

    private double _titleInset;

    /// <summary>
    /// The name beside the picture, leaving room for the pinned buttons; when there's too little of it (a word would break
    /// in two, or the name would stand in more than three lines), under both, with the whole width. The creators under it
    /// are below the buttons either way.
    /// </summary>
    private void PlaceTitle()
    {
        if (_identity is null || _title is null || _titleText is null || _identity.Bounds.Width <= 0) return;
        var room = _identity.Bounds.Width - 72 - _identity.ColumnSpacing - _titleInset;
        var words = (_vm?.PanelTitle ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var under = words.Any(w => TitleWidth(w) > room) || TitleWidth(string.Join(' ', words)) > room * 2.6;
        Grid.SetRow(_title, under ? 1 : 0);
        Grid.SetColumn(_title, under ? 0 : 1);
        Grid.SetColumnSpan(_title, under ? 2 : 1);
        _title.Margin = new Thickness(0, under ? 16 : 0, 0, 0);
        _titleText.Margin = new Thickness(0, 0, under ? 0 : _titleInset, 0);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnViewModelChanged;
        _vm = DataContext as ProjectDetailViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnViewModelChanged;
        PlaceTitle();
        // Another project starts at its top; one come back to, where it was left.
        if (_memory.HasSaved) _memory.Restore();
        else if (_scroller is not null && _vm is not null) _scroller.Offset = default;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProjectDetailViewModel.PanelTitle)) PlaceTitle();
        // Opening a version or a tab shows its start, right under the tabs; back to one, where it was left.
        if (e.PropertyName is not (nameof(ProjectDetailViewModel.SelectedVersion) or nameof(ProjectDetailViewModel.SelectedTab))) return;
        if (_memory.HasSaved) _memory.Restore();
        else ScrollToTabs();
    }

    private double TitleWidth(string text) => new Avalonia.Media.FormattedText(text, System.Globalization.CultureInfo.CurrentCulture,
        Avalonia.Media.FlowDirection.LeftToRight, new Avalonia.Media.Typeface(_titleText!.FontFamily, weight: _titleText.FontWeight), _titleText.FontSize, null).Width;

    private void ScrollToTabs()
    {
        if (_scroller is null || _tabs is null || _content is null) return;
        if (_tabs.TranslatePoint(default, _content) is not { } at) return;
        // Clear of the pinned buttons at the top.
        var top = Math.Max(0, at.Y + _content.Margin.Top - 60);
        if (_scroller.Offset.Y > top) _scroller.Offset = new Vector(_scroller.Offset.X, top);
    }

    /// <summary>Infinite scroll for the Versions tab.</summary>
    private void LoadMoreIfNearEnd()
    {
        if (_scroller is null || _vm is not { IsVersions: true, HasMoreVersions: true, IsLoadingMoreVersions: false }) return;
        var remaining = _scroller.Extent.Height - _scroller.Viewport.Height - _scroller.Offset.Y;
        if (remaining < 400) _vm.LoadMoreVersionsCommand.Execute(null);
    }
}
