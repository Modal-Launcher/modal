using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls;
using Modal.Controls.Scenes;
using Modal.Core.Skins;
using Modal.Services;
using Modal.Skins;
using Modal.ViewModels.Dialogs;

namespace Modal.ViewModels.Pages;

/// <summary>A settings panel under the editor's toolbar.</summary>
public enum EditorPanel
{
    None,
    Tools,
    Skin,
    /// <summary>Every way to move around and paint.</summary>
    Controls,
}

/// <summary>A row of the menu a right-click on the figure (or beside it) opens.</summary>
public sealed record PartMenuItem(string Text, Modal.UI.Icons.LucideIconKind Icon, IRelayCommand Command);

/// <summary>
/// The skin editor: a 3D player painted directly, with one floating toolbar. Tools are configured by
/// right-clicking them (or all at once from the ⋯ menu), and the ⋯ menu also holds the skin's own settings,
/// saving and exporting.
/// </summary>
public sealed partial class SkinEditorViewModel : PageViewModel
{
    private readonly AppServices _services;
    private SkinEntry? _entry;

    private SkinEditorViewModel(AppServices services, SkinDocument document, SkinEntry? entry, string name)
    {
        _services = services;
        _entry = entry;
        Document = document;
        _name = name;
        _selectedModel = document.Model == SkinModel.Slim ? "Slim" : "Classic";
        document.Changed += OnDocumentChanged;
    }

    public static SkinEditorViewModel ForNew(AppServices services, SkinModel model)
        => new(services, SkinDocument.CreateStarter(model), null, "New skin");

    public static SkinEditorViewModel ForEntry(AppServices services, SkinEntry entry)
    {
        var doc = SkinDocument.FromPng(File.ReadAllBytes(services.Skins.PathOf(entry)));
        doc.Model = entry.Model;
        return new SkinEditorViewModel(services, doc, entry, entry.Name);
    }

    public static SkinEditorViewModel ForCopy(AppServices services, byte[] png, string name, SkinModel model)
    {
        var doc = SkinDocument.FromPng(png);
        doc.Model = model;
        return new SkinEditorViewModel(services, doc, null, name);
    }

    public SkinDocument Document { get; }

    public IReadOnlyList<string> Models { get; } = new[] { "Classic", "Slim" };

    /// <summary>A starting palette; colours picked while editing are added in front.</summary>
    public ObservableCollection<Color> Swatches { get; } = new(new[]
    {
        "#5CC8FF", "#3FA9E6", "#1E3A5F", "#2C3E66", "#F5F7FA", "#9AA6B2", "#3B4250", "#121418",
        "#D9A27E", "#B97A57", "#8A5A3C", "#3B2A1F", "#E5484D", "#F59E0B", "#4ADE80", "#A78BFA",
    }.Select(Color.Parse));

    [ObservableProperty] private string _name;
    [ObservableProperty] private string _selectedModel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPencil), nameof(IsEraser), nameof(IsFill), nameof(IsPicker), nameof(IsTurn))]
    private SkinTool _tool = SkinTool.Pencil;

    [ObservableProperty] private Color _color = Color.Parse("#5CC8FF");
    [ObservableProperty] private bool _showOverlay = true;
    [ObservableProperty] private int _revision;
    [ObservableProperty] private string? _hoverText;

    // ------------------------------------------------------------ tool settings

    public IReadOnlyList<int> Sizes { get; } = new[] { 1, 2, 3, 4 };
    [ObservableProperty] private int _brushSize = 1;
    [ObservableProperty] private int _eraserSize = 1;
    [ObservableProperty] private bool _pickerReturns = true;

    public IReadOnlyList<string> FillScopes { get; } = new[] { "Connected", "Whole part", "Everywhere" };
    [ObservableProperty] private string _fillScopeChoice = "Connected";
    public FillScope FillScope => Array.IndexOf(FillScopes.ToArray(), FillScopeChoice) switch { 1 => FillScope.Part, 2 => FillScope.Everywhere, _ => FillScope.Face };
    partial void OnFillScopeChoiceChanged(string value)
    {
        OnPropertyChanged(nameof(FillScope));
        OnPropertyChanged(nameof(FillScopeHint));
    }

    public string FillScopeHint => Spelling.Apply(FillScope switch
    {
        FillScope.Part => "Recolours that colour on every side of the body part you click.",
        FillScope.Everywhere => "Recolours that colour everywhere on the skin.",
        _ => "Fills the connected area of one colour on the side you click.",
    });

    public IReadOnlyList<string> Layers { get; } = new[] { "Automatic", "Skin", "Outer layer" };
    [ObservableProperty] private string _layerChoice = "Automatic";
    public PaintLayer PaintLayer => Array.IndexOf(Layers.ToArray(), LayerChoice) switch { 1 => PaintLayer.Base, 2 => PaintLayer.Outer, _ => PaintLayer.Auto };

    partial void OnLayerChoiceChanged(string value)
    {
        OnPropertyChanged(nameof(PaintLayer));
        OnPropertyChanged(nameof(LayerHint));
        OnPropertyChanged(nameof(ShowOverlayInView));
        if (PaintLayer == PaintLayer.Outer) ShowOverlay = true; // can't paint what isn't shown
    }

    public string LayerHint => PaintLayer switch
    {
        PaintLayer.Base => "Paints the skin itself, under the outer layer (hidden while you paint).",
        PaintLayer.Outer => "Paints the outer layer: hats, jackets, sleeves and trousers.",
        _ => "Paints whatever you see: the outer layer where it has pixels, the skin elsewhere.",
    };

    // ------------------------------------------------------------ body parts

    /// <summary>One body part that can be hidden, to reach (and paint) the sides it covers.</summary>
    public sealed partial class BodyPartToggle(SkinEditorViewModel owner, string name, BodyParts part) : ObservableObject
    {
        public string Name { get; } = name;
        public BodyParts Part { get; } = part;

        [ObservableProperty] private bool _isShown = true;

        partial void OnIsShownChanged(bool value) => owner.OnPartsChanged();
    }

    public IReadOnlyList<BodyPartToggle> BodyPartToggles => _bodyParts ??= new[]
    {
        new BodyPartToggle(this, "Head", BodyParts.Head),
        new BodyPartToggle(this, "Body", BodyParts.Body),
        new BodyPartToggle(this, "Right arm", BodyParts.RightArm),
        new BodyPartToggle(this, "Left arm", BodyParts.LeftArm),
        new BodyPartToggle(this, "Right leg", BodyParts.RightLeg),
        new BodyPartToggle(this, "Left leg", BodyParts.LeftLeg),
    };

    private BodyPartToggle[]? _bodyParts;

    public BodyParts HiddenParts => BodyPartToggles.Where(t => !t.IsShown).Aggregate(BodyParts.None, (all, t) => all | t.Part);

    private void OnPartsChanged() => OnPropertyChanged(nameof(HiddenParts));

    [RelayCommand]
    private void ShowAllParts()
    {
        foreach (var toggle in BodyPartToggles) toggle.IsShown = true;
    }

    // ------------------------------------------------------------ right-click menu on the figure

    /// <summary>What the menu is about: the part clicked, or "Hidden parts" beside the figure.</summary>
    [ObservableProperty] private string _partMenuTitle = "";

    public ObservableCollection<PartMenuItem> PartMenu { get; } = new();

    /// <summary>Shown beside the figure when nothing is hidden (there's nothing to bring back).</summary>
    [ObservableProperty] private bool _partMenuEmpty;

    /// <summary>
    /// Fills the menu for a right-click: on a part, hiding it (to paint what it covers) or showing only it; beside
    /// the figure (<see cref="BodyParts.None"/>), bringing hidden parts back.
    /// </summary>
    public void PreparePartMenu(BodyParts part)
    {
        PartMenu.Clear();
        var clicked = BodyPartToggles.FirstOrDefault(t => t.Part == part);
        var hidden = BodyPartToggles.Where(t => !t.IsShown).ToList();
        if (clicked is not null)
        {
            var the = "the " + clicked.Name.ToLowerInvariant();
            PartMenuTitle = clicked.Name;
            PartMenu.Add(new PartMenuItem($"Hide {the}", Modal.UI.Icons.LucideIconKind.EyeOff, new RelayCommand(() => clicked.IsShown = false)));
            PartMenu.Add(new PartMenuItem($"Show only {the}", Modal.UI.Icons.LucideIconKind.Scan, new RelayCommand(() =>
            {
                foreach (var t in BodyPartToggles) t.IsShown = t == clicked;
            })));
        }
        else
        {
            PartMenuTitle = hidden.Count == 0 ? "Body parts" : "Hidden parts";
            foreach (var t in hidden)
                PartMenu.Add(new PartMenuItem($"Show the {t.Name.ToLowerInvariant()}", Modal.UI.Icons.LucideIconKind.Eye,
                    new RelayCommand(() => t.IsShown = true)));
        }
        if (hidden.Count > (clicked is null ? 1 : 0))
            PartMenu.Add(new PartMenuItem("Show all parts", Modal.UI.Icons.LucideIconKind.PersonStanding, ShowAllPartsCommand));
        PartMenuEmpty = PartMenu.Count == 0;
    }

    [RelayCommand]
    private void ShowControls() => Panel = Panel == EditorPanel.Controls ? EditorPanel.None : EditorPanel.Controls;

    public bool IsControlsPanel => Panel == EditorPanel.Controls;

    // ------------------------------------------------------------ panels (⋯ menu)

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsToolsPanel), nameof(IsSkinPanel), nameof(IsControlsPanel), nameof(IsPanelOpen))]
    private EditorPanel _panel;

    public bool IsToolsPanel => Panel == EditorPanel.Tools;
    public bool IsSkinPanel => Panel == EditorPanel.Skin;
    public bool IsPanelOpen => Panel != EditorPanel.None;

    [RelayCommand]
    private void ShowToolSettings() => Panel = IsToolsPanel ? EditorPanel.None : EditorPanel.Tools;

    [RelayCommand]
    private void ShowSkinSettings() => Panel = IsSkinPanel ? EditorPanel.None : EditorPanel.Skin;

    [RelayCommand]
    private void ClosePanel() => Panel = EditorPanel.None;

    // ------------------------------------------------------------ first-visit hint

    /// <summary>
    /// How to move around, shown once over the figure. The full list of controls is in the ⋯ menu, rather than as
    /// a long sentence along the bottom of the editor.
    /// </summary>
    public bool ShowHint => !_services.Settings.Current.SkinEditorHintSeen;

    [RelayCommand]
    private void DismissHint()
    {
        if (_services.Settings.Current.SkinEditorHintSeen) return;
        _services.Settings.Current.SkinEditorHintSeen = true;
        _services.Settings.Save();
        OnPropertyChanged(nameof(ShowHint));
    }

    /// <summary>The base layer is painted with the outer layer hidden, so it can be seen.</summary>
    public bool ShowOverlayInView => ShowOverlay && PaintLayer != PaintLayer.Base;

    partial void OnShowOverlayChanged(bool value) => OnPropertyChanged(nameof(ShowOverlayInView));
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _isBusy;

    public bool IsPencil => Tool == SkinTool.Pencil;
    public bool IsEraser => Tool == SkinTool.Eraser;
    public bool IsFill => Tool == SkinTool.Fill;
    public bool IsPicker => Tool == SkinTool.Picker;
    public bool IsTurn => Tool == SkinTool.Turn;
    public bool CanUndo => Document.CanUndo;
    public bool CanRedo => Document.CanRedo;
    public bool HasAccount => _services.Accounts.Active is { Offline: false };
    public SkinModel Model => SelectedModel == "Slim" ? SkinModel.Slim : SkinModel.Classic;

    partial void OnSelectedModelChanged(string value)
    {
        Document.Model = Model;
        OnPropertyChanged(nameof(Model));
        IsDirty = true;
        Revision++;
    }

    partial void OnNameChanged(string value) => IsDirty = true;

    partial void OnColorChanged(Color value)
    {
        // Remember colours as they're used (picked or chosen), most recent first.
        if (Swatches.Contains(value)) return;
        Swatches.Insert(0, value);
        while (Swatches.Count > 24) Swatches.RemoveAt(Swatches.Count - 1);
    }

    private void OnDocumentChanged()
    {
        Revision++;
        IsDirty = true;
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    [RelayCommand]
    private void SetTool(string tool) => Tool = Enum.Parse<SkinTool>(tool);

    [RelayCommand]
    private void PickSwatch(Color color) => Color = color;

    [RelayCommand]
    private void Undo() => Document.Undo();

    [RelayCommand]
    private void Redo() => Document.Redo();

    [RelayCommand]
    private void Save() => SaveToLibrary(toast: true);

    private SkinEntry? SaveToLibrary(bool toast)
    {
        try
        {
            var png = Document.ToPng();
            if (_entry is null)
            {
                _entry = _services.Skins.Add(png, Name, Model);
            }
            else
            {
                _services.Skins.UpdateTexture(_entry, png);
                _services.Skins.Update(_entry, Name, Model);
            }
            IsDirty = false;
            if (toast) _services.Toasts.Success($"Saved {_entry.Name}", "It's in your skin library.");
            return _entry;
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't save the skin", ex.Message);
            return null;
        }
    }

    [RelayCommand]
    private async Task SaveAndWearAsync()
    {
        if (_services.Accounts.Active is not { } account) return;
        // A rule in effect would undo the wearing: say so (saving to the library goes ahead either way).
        if (!await _services.Wear.ConfirmManualChangeAsync(Core.Skins.WearTarget.Skin, account, to: BlockArt.Head(Document.ToPng())))
        {
            SaveToLibrary(toast: true);
            return;
        }
        if (SaveToLibrary(toast: false) is not { } entry) return;
        IsBusy = true;
        try
        {
            await _services.SkinService.UploadSkinAsync(account, Document.ToPng(), Model, CancellationToken.None);
            _services.Toasts.Success($"You're now wearing {entry.Name}", "It shows in game the next time you join a world.");
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Saved, but couldn't change your skin", ex is HttpRequestException
                ? "Check your internet connection and try again." : ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        var storage = _services.MainWindow?.StorageProvider;
        if (storage is null) return;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export skin",
            SuggestedFileName = Name + ".png",
            DefaultExtension = "png",
            FileTypeChoices = new[] { new FilePickerFileType("PNG image") { Patterns = new[] { "*.png" } } },
        });
        if (file is null) return;
        await using var stream = await file.OpenWriteAsync();
        var png = Document.ToPng();
        await stream.WriteAsync(png);
        _services.Toasts.Success("Skin exported", file.Name);
    }

    public override bool HasUnsavedChanges => IsDirty;

    public override async Task<bool> DiscardChangesAsync()
    {
        var leave = await ConfirmViewModel.ShowAsync(_services, "Leave without saving?",
            "Your changes to this skin will be lost.", "Discard changes", danger: true, picture: new(ConfirmAct.Shed, BlockArt.Head(Document.ToPng())));
        if (leave) IsDirty = false;
        return leave;
    }

    [RelayCommand]
    private async Task BackAsync()
    {
        if (IsDirty && !await DiscardChangesAsync()) return;
        Document.Changed -= OnDocumentChanged;
        _services.Navigator?.OpenSkins();
    }
}
