using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Files;
using Modal.Services;
using Modal.ViewModels.Dialogs;

namespace Modal.ViewModels.Files;

/// <summary>
/// A file open in the app. Text is edited as text; JSON and YAML are shown as settings (switches for true/false, number and text
/// fields, lists one item per line), with its comments as their descriptions, and can be switched to text any time.
/// Nothing is written until Save; Save writes only what changed, the rest of the file staying as it was.
/// </summary>
public sealed partial class FileEditorViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly FileBrowserViewModel _owner;
    private TextFile? _file;
    private IConfigDocument? _config;
    private bool _syncing;

    public FileEditorViewModel(AppServices services, FileBrowserViewModel owner, string path)
    {
        _services = services;
        _owner = owner;
        FilePath = path;
        HasSettings = ConfigDocument.IsSettingsFile(path);
    }

    public string FilePath { get; }
    public string Name => Path.GetFileName(FilePath);
    /// <summary>JSON or YAML: shown as settings, with a switch to the text.</summary>
    public bool HasSettings { get; }

    /// <summary>Why it can't be shown (not text, too big), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShow))]
    private string? _notShownReason;

    public bool CanShow => NotShownReason is null;

    [ObservableProperty] private string _text = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _isDirty;

    [ObservableProperty] private bool _justSaved;

    /// <summary>YAML shown as settings (otherwise as text).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettingsView), nameof(IsTextView))]
    private bool _showAsSettings;

    public bool IsSettingsView => CanShow && ShowAsSettings;
    public bool IsTextView => CanShow && !ShowAsSettings;

    /// <summary>"Settings" or "Text" for the switch above a YAML file.</summary>
    public IReadOnlyList<string> Views { get; } = new[] { "Settings", "Text" };

    public string SelectedView
    {
        get => ShowAsSettings ? Views[0] : Views[1];
        set
        {
            var settings = value == Views[0];
            if (settings == ShowAsSettings || (settings && !HasSettings)) return;
            if (settings && !TryShowSettings()) return;
            ShowAsSettings = settings;
            OnPropertyChanged();
        }
    }

    public ObservableCollection<SettingRowViewModel> Rows { get; } = new();
    private List<SettingRowViewModel> _allRows = new();

    [ObservableProperty] private string _search = "";

    public bool HasNoMatches => Rows.Count == 0 && _allRows.Count > 0;

    /// <summary>Said when the file couldn't be shown as settings (it's empty, or not something this understands).</summary>
    [ObservableProperty] private string? _settingsNote;

    public bool IsReadOnly => _owner.ReadOnlyReason is not null;
    public bool CanEdit => !IsReadOnly;

    public string StatusText => IsDirty ? "Unsaved changes" : "";

    public string LinesText { get; private set; } = "";

    internal void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(IsReadOnly));
        OnPropertyChanged(nameof(CanEdit));
        // Rows read CanEdit from here, but bindings cache the value: tell them too.
        foreach (var row in _allRows) row.NotifyCanEditChanged();
    }

    // ------------------------------------------------------------ loading and saving

    public void Load()
    {
        NotShownReason = TextFile.WhyNotText(_owner.Root, FilePath);
        if (NotShownReason is not null) return;
        try
        {
            _file = TextFile.Read(_owner.Root, FilePath);
        }
        catch (Exception ex)
        {
            NotShownReason = "It can't be read: " + ex.Message;
            return;
        }
        _syncing = true;
        Text = _file.Text;
        _syncing = false;
        IsDirty = false;
        LinesText = $"{_file.Text.Count(c => c == '\n') + 1} lines";
        OnPropertyChanged(nameof(LinesText));
        if (HasSettings && TryShowSettings()) ShowAsSettings = true;
        OnPropertyChanged(nameof(SelectedView));
    }

    /// <summary>Reads the text as YAML settings. False (with a note) when there's nothing to show that way.</summary>
    private bool TryShowSettings()
    {
        try
        {
            _config = ConfigDocument.Parse(Name, Text);
        }
        catch (Exception ex)
        {
            SettingsNote = "This file couldn't be read as settings (" + ex.Message + "). Edit it as text.";
            return false;
        }
        if (!_config.Entries.Any(e => e.Type != ConfigEntryType.Section))
        {
            SettingsNote = "There are no settings in this file to show. Edit it as text.";
            return false;
        }
        SettingsNote = null;
        BuildRows();
        return true;
    }

    private void BuildRows()
    {
        _allRows = _config!.Entries.Select(e => SettingRowViewModel.For(this, e)).ToList();
        ApplySearch();
    }

    partial void OnSearchChanged(string value) => ApplySearch();

    /// <summary>Settings whose name, key or description matches, under their section headings.</summary>
    private void ApplySearch()
    {
        var words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = new HashSet<SettingRowViewModel>();
        for (var i = 0; i < _allRows.Count; i++)
        {
            var row = _allRows[i];
            if (row is SettingSectionRowViewModel || !words.All(row.Matches)) continue;
            shown.Add(row);
            // Its headings, so it's clear where it lives.
            var depth = row.Depth;
            for (var j = i - 1; j >= 0 && depth > 0; j--)
                if (_allRows[j] is SettingSectionRowViewModel section && section.Depth < depth)
                {
                    shown.Add(section);
                    depth = section.Depth;
                }
        }
        var visible = _allRows.Where(shown.Contains).ToList();
        for (var i = 0; i < visible.Count; i++)
        {
            var row = visible[i];
            if (row is SettingSectionRowViewModel section) section.ShowRule = i > 0;
            else row.SpaceAbove = i > 0 && visible[i - 1].Depth > row.Depth;
            // A group ends before a heading and where the next row steps back out of it.
            var next = i + 1 < visible.Count ? visible[i + 1] : null;
            row.EndsGroup = row is SettingSectionRowViewModel || next is SettingSectionRowViewModel || (next is not null && next.Depth < row.Depth);
        }
        Rows.Clear();
        foreach (var row in visible) Rows.Add(row);
        OnPropertyChanged(nameof(HasNoMatches));
    }

    partial void OnTextChanged(string value)
    {
        if (_syncing) return;
        IsDirty = true;
        JustSaved = false;
    }

    /// <summary>A setting changed: written into the YAML at its place, and the text follows.</summary>
    internal void SetValue(ConfigEntry entry, string value)
    {
        if (_config is null || IsReadOnly) return;
        Use(_config.SetValue(entry, value));
        SyncText();
    }

    internal void SetList(ConfigEntry entry, IReadOnlyList<string> items)
    {
        if (_config is null || IsReadOnly) return;
        Use(_config.SetList(entry, items));
        SyncText();
    }

    /// <summary>
    /// After an edit the document may be the file read again (everything after the change moved): the rows take their
    /// entries from it, in the same order. Only a change in what the file holds would rebuild them.
    /// </summary>
    private void Use(IConfigDocument next)
    {
        if (!ReferenceEquals(next, _config))
        {
            if (next.Entries.Count == _allRows.Count)
                for (var i = 0; i < _allRows.Count; i++) _allRows[i].Entry = next.Entries[i];
            else
            {
                _config = next;
                BuildRows();
            }
        }
        _config = next;
    }

    private void SyncText()
    {
        _syncing = true;
        Text = _config!.ToText();
        _syncing = false;
        IsDirty = true;
        JustSaved = false;
    }

    /// <summary>The game or a mod wrote the file since it was opened (or last saved) here.</summary>
    private bool ChangedMeanwhile()
    {
        try
        {
            return File.Exists(FilePath) && TextFile.Read(_owner.Root, FilePath).Text != _file!.Text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // (saving says what's wrong)
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (_file is null || !IsDirty) return;
        if (IsReadOnly)
        {
            _services.Toasts.Info("Can't save right now", _owner.ReadOnlyReason);
            return;
        }
        if (ChangedMeanwhile() && !await ConfirmViewModel.ShowAsync(_services, $"Replace {Name}?",
                "Something else changed this file since you opened it, most likely Minecraft or a mod. Saving puts your version in its place.",
                "Replace", danger: true, picture: new(ConfirmAct.Swap, BlockArt.File, BlockArt.NewFile)))
            return;
        try
        {
            _file.Write(Text);
            _file = TextFile.Read(_owner.Root, FilePath);
            IsDirty = false;
            JustSaved = true;
            // If it was edited as text, the settings show what's in it now.
            if (HasSettings && !ShowAsSettings) _config = null;
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't save " + Name, ex.Message);
        }
    }

    [RelayCommand]
    private void Revert()
    {
        var settings = ShowAsSettings;
        Load();
        if (HasSettings && !settings) ShowAsSettings = false;
        OnPropertyChanged(nameof(SelectedView));
    }

    [RelayCommand]
    private Task CloseAsync() => _owner.CloseEditorAsync();

    [RelayCommand]
    private void ShowAsText() => SelectedView = Views[1];
}

// ------------------------------------------------------------ rows

/// <summary>One setting (or heading) of a JSON or YAML file.</summary>
public abstract partial class SettingRowViewModel(FileEditorViewModel editor, ConfigEntry entry) : ObservableObject, Modal.Controls.ILinesGroupItem, Modal.Controls.ILinesIndented
{
    /// <summary>
    /// No separator under it: a heading (its settings follow directly), or the last setting before the next heading
    /// (spacing divides the groups, not a line). Set as the shown rows change.
    /// </summary>
    public bool EndsGroup { get; set; }

    protected FileEditorViewModel Editor => editor;

    public ConfigEntry Entry { get; set; } = entry;

    public string Key => Entry.Key;
    public string Title => Humanize(Entry.Key);
    public string? Description => Entry.Comment;
    public bool HasDescription => !string.IsNullOrEmpty(Entry.Comment);
    public int Depth => Entry.Depth;

    /// <summary>The first setting after a group (back out at a shallower depth): set apart by space, like a heading.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Indent))]
    private bool _spaceAbove;

    public Thickness Indent => new(Depth * 20, SpaceAbove ? 14 : 0, 0, 0);

    public bool CanEdit => Editor.CanEdit;

    /// <summary>Read-only state changed: refresh the row's cached binding as well as the editor's.</summary>
    internal void NotifyCanEditChanged() => OnPropertyChanged(nameof(CanEdit));

    public bool Matches(string word) =>
        Entry.Path.Contains(word, StringComparison.OrdinalIgnoreCase)
        || Title.Contains(word, StringComparison.OrdinalIgnoreCase)
        || (Entry.Comment?.Contains(word, StringComparison.OrdinalIgnoreCase) ?? false)
        || (Entry.Type == ConfigEntryType.Value && Entry.Value.Contains(word, StringComparison.OrdinalIgnoreCase));

    public static SettingRowViewModel For(FileEditorViewModel editor, ConfigEntry entry) => entry.Type switch
    {
        ConfigEntryType.Section => new SettingSectionRowViewModel(editor, entry),
        ConfigEntryType.List => new SettingListRowViewModel(editor, entry),
        ConfigEntryType.Raw => new SettingRawRowViewModel(editor, entry),
        _ => entry.Kind switch
        {
            ConfigValueKind.Bool => new SettingToggleRowViewModel(editor, entry),
            ConfigValueKind.Integer or ConfigValueKind.Number => new SettingNumberRowViewModel(editor, entry),
            _ => new SettingTextRowViewModel(editor, entry),
        },
    };

    /// <summary>Short words configs use that read better in capitals ("cpu_threads" → "CPU threads").</summary>
    private static readonly HashSet<string> Acronyms = new(StringComparer.OrdinalIgnoreCase)
    {
        "cpu", "gpu", "fps", "ui", "hud", "url", "ip", "id", "api", "rgb", "gl", "uuid", "tps", "mspt", "ram", "json", "yaml", "nbt", "pvp", "xp", "ai", "tnt",
    };

    /// <summary>"view-distance" → "View distance", "maxPlayers" → "Max players", "use-UUIDs" → "Use UUIDs".</summary>
    public static string Humanize(string key)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        void Flush()
        {
            if (current.Length > 0) words.Add(current.ToString());
            current.Clear();
        }
        for (var i = 0; i < key.Length; i++)
        {
            var c = key[i];
            if (c is '-' or '_' or '.' or ' ') { Flush(); continue; }
            if (char.IsUpper(c) && current.Length > 0 && char.IsLower(current[^1])) Flush();
            current.Append(c);
        }
        Flush();
        if (words.Count == 0) return key;
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (Acronyms.Contains(w))
            {
                words[i] = w.ToUpperInvariant();
                continue;
            }
            var acronym = w.Length > 1 && w.All(ch => char.IsUpper(ch) || char.IsDigit(ch));
            words[i] = acronym ? w : (i == 0 ? char.ToUpper(w[0], CultureInfo.InvariantCulture) + w[1..].ToLowerInvariant() : w.ToLowerInvariant());
        }
        return string.Join(" ", words);
    }
}

public sealed partial class SettingSectionRowViewModel(FileEditorViewModel editor, ConfigEntry entry) : SettingRowViewModel(editor, entry)
{
    /// <summary>Top-level headings are bigger.</summary>
    public bool IsTop => Depth == 0;

    /// <summary>Room above each heading but the first shown: groups are set apart by space, not lines.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeadingMargin))]
    private bool _showRule;

    public Thickness HeadingMargin => new(Depth * 20, ShowRule ? (IsTop ? 22 : 12) : 0, 0, 0);
}

public sealed partial class SettingToggleRowViewModel(FileEditorViewModel editor, ConfigEntry entry) : SettingRowViewModel(editor, entry)
{
    public bool IsOn
    {
        get => Entry.Value.Equals("true", StringComparison.OrdinalIgnoreCase);
        set
        {
            if (value == IsOn) return;
            Editor.SetValue(Entry, value ? "true" : "false");
            OnPropertyChanged();
        }
    }
}

public sealed partial class SettingNumberRowViewModel(FileEditorViewModel editor, ConfigEntry entry) : SettingRowViewModel(editor, entry)
{
    private string _text = entry.Value;

    [ObservableProperty] private string? _error;

    public bool IsWhole => Entry.Kind == ConfigValueKind.Integer;

    /// <summary>Written as typed once it's a number (a decimal comma counts as a point).</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (!SetProperty(ref _text, value)) return;
            var typed = value.Trim().Replace(',', '.');
            // Double.TryParse also accepts NaN and Infinity, which aren't JSON numbers.
            var valid = ConfigDocument.IsJsonNumber(typed) && (IsWhole
                ? long.TryParse(typed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)
                : double.TryParse(typed, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number));
            Error = valid ? null : IsWhole ? "A whole number" : "A number";
            if (valid) Editor.SetValue(Entry, typed);
        }
    }
}

public sealed partial class SettingTextRowViewModel(FileEditorViewModel editor, ConfigEntry entry) : SettingRowViewModel(editor, entry)
{
    private string _text = entry.Value;

    public string Placeholder => Entry.Kind == ConfigValueKind.Null ? "Not set" : "";

    public string Text
    {
        get => _text;
        set
        {
            if (!SetProperty(ref _text, value)) return;
            Editor.SetValue(Entry, value);
        }
    }
}

/// <summary>A list of plain values, edited one per line.</summary>
public sealed partial class SettingListRowViewModel(FileEditorViewModel editor, ConfigEntry entry) : SettingRowViewModel(editor, entry)
{
    private string _text = string.Join("\n", entry.Items);

    public string CountText => Entry.Items.Count switch { 0 => "Empty list", 1 => "1 item", var n => $"{n} items" };

    public string Text
    {
        get => _text;
        set
        {
            if (!SetProperty(ref _text, value)) return;
            var items = value.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            if (items.SequenceEqual(Entry.Items)) return;
            Editor.SetList(Entry, items);
            OnPropertyChanged(nameof(CountText));
        }
    }
}

/// <summary>Something only the text view can change (a block of several lines, a list of groups).</summary>
public sealed partial class SettingRawRowViewModel(FileEditorViewModel editor, ConfigEntry entry) : SettingRowViewModel(editor, entry)
{
    public string Preview => Entry.RawValue;

    [RelayCommand]
    private void EditAsText() => Editor.ShowAsTextCommand.Execute(null);
}
