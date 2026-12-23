using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Modal.ViewModels.Pages;

namespace Modal.Views.Pages;

// The log keeps to its newest lines by itself while scrolled to the bottom (LogFollow, in the XAML).
public partial class InstanceDetailView : UserControl
{
    private InstanceDetailViewModel? _vm;

    public InstanceDetailView()
    {
        AvaloniaXamlLoader.Load(this);
        // The version picker closes once a version is picked (or one starts downloading).
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null) _vm.VersionPicked -= CloseVersions;
            _vm = DataContext as InstanceDetailViewModel;
            if (_vm is not null) _vm.VersionPicked += CloseVersions;
        };

        // Files dropped on the Content tab: each goes in its kind's folder (anything that can't says why)
        Modal.Controls.FileDrop.Attach(this.FindControl<DockPanel>("ContentArea")!,
            accepts: _ => _vm is not null,
            showZone: on => { if (_vm is not null) _vm.IsContentDropTarget = on; },
            drop: paths => _ = _vm?.AddContentFilesAsync(paths));

        // A picture dropped on the icon or the banner in Settings: one picture, for that one
        static bool OnePicture(IReadOnlyList<string> paths) => paths.Count == 1 && InstanceDetailViewModel.IsPicture(paths[0]);
        Modal.Controls.FileDrop.Attach(this.FindControl<Button>("IconTarget")!,
            accepts: paths => _vm is not null && OnePicture(paths),
            showZone: on => { if (_vm is not null) _vm.IsIconDropTarget = on; },
            drop: paths => _ = _vm?.DropIconAsync(paths[0]));
        Modal.Controls.FileDrop.Attach(this.FindControl<Button>("BannerTarget")!,
            accepts: paths => _vm is not null && OnePicture(paths),
            showZone: on => { if (_vm is not null) _vm.IsBannerDropTarget = on; },
            drop: paths => _ = _vm?.DropBannerAsync(paths[0]));

        var head = this.FindControl<Grid>("HeroHead")!;
        SizeChanged += (_, e) => head.Classes.Set("tight", e.NewSize.Width < Modal.Controls.ModulePieces.NarrowBelow);
    }

    private void CloseVersions() => this.FindControl<Button>("VersionButton")?.Flyout?.Hide();
}
