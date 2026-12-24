using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Import;
using Modal.Core.Loaders;
using Modal.Services;

namespace Modal.ViewModels;

/// <summary>
/// Prism Launcher's instances to pick from, in the pop-up and in the welcome tour: what each one is, how much there is to
/// copy, and what can't come along. The ones Modal doesn't have yet are picked to begin with, when there's room for them.
/// </summary>
public sealed partial class PrismPickerViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _services;
    private readonly CancellationTokenSource _gone = new();

    /// <summary>What can go on the disk, in bytes; null while (or when) that isn't known.</summary>
    private long? _room;

    /// <summary>What the ones Modal doesn't have need, when that's more than there's room for (so none are picked).</summary>
    private long? _tooMuch;

    /// <summary>The player has picked, so nothing is picked or left out for them anymore.</summary>
    private bool _isTheirs;
    private bool _isPickingMany;

    /// <param name="before">The list as it was before some of them were imported: what's left of the ones picked stays picked.</param>
    public PrismPickerViewModel(AppServices services, PrismLibrary library, PrismPickerViewModel? before = null)
    {
        _services = services;
        Library = library;
        var twins = library.Instances.GroupBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
        // The one played last first; the ones that are here already come after, and the ones that can't come at all last
        Rows = library.Instances.Select(i => new PrismRow(this, i, services.Prism.IsImported(i), twins.Contains(i)))
            .OrderBy(r => !r.CanPick ? 2 : r.IsImported ? 1 : 0).ToList();
        _isTheirs = before is not null;
        Pick(New.Where(r => before is null || before.Picked.Any(p => p.From == r.From)).ToList(), true);
        Looked = LookAsync();
    }

    public PrismLibrary Library { get; }

    public IReadOnlyList<PrismRow> Rows { get; }

    /// <summary>The ones Modal can take and doesn't have.</summary>
    private IEnumerable<PrismRow> New => Rows.Where(r => r is { CanPick: true, IsImported: false });

    public bool HasNew => New.Any();

    /// <summary>Ends once each has been looked at: some can turn out to be impossible, even all of them.</summary>
    public Task Looked { get; }

    private List<PrismRow> Picked => Rows.Where(r => r.IsPicked).ToList();

    // ------------------------------------------------------------ picking

    public bool CanPickAll => New.Skip(1).Any();

    /// <summary>All of the new ones, some of them (null), or none. One that's in Modal already is only ever picked by itself.</summary>
    public bool? IsAllPicked => New.All(r => r.IsPicked) ? true : New.Any(r => r.IsPicked) ? null : false;

    [RelayCommand]
    private void PickAll()
    {
        _isTheirs = true;
        Pick(New.ToList(), IsAllPicked != true);
    }

    private void Pick(IReadOnlyList<PrismRow> rows, bool isPicked)
    {
        _isPickingMany = true;
        foreach (var row in rows) row.IsPicked = isPicked;
        _isPickingMany = false;
        Update();
    }

    internal void OnPicked()
    {
        if (_isPickingMany) return;
        _isTheirs = true;
        Update();
    }

    private void Update()
    {
        // Two with one name get different ones in Modal
        var taken = _services.InstanceStore.All.Select(i => i.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        foreach (var row in Rows)
        {
            if (!row.IsPicked)
            {
                row.NewName = null;
                continue;
            }
            var name = row.Name;
            for (var n = 2; !taken.Add(name); n++) name = $"{row.Name} ({n})";
            row.NewName = name;
        }
        Problem = null;
        OnPropertyChanged(nameof(IsAllPicked));
        UpdateRoom();
    }

    // ------------------------------------------------------------ looking at them

    /// <summary>Their pictures and sizes come in as they're read, which takes a while on a slow disk.</summary>
    private async Task LookAsync()
    {
        try
        {
            _room = await _services.Prism.RoomAsync();
            await _services.Prism.CheckAsync(Library);
            foreach (var row in Rows) row.Refresh();
            foreach (var row in Rows) row.Picture = await Task.Run(row.ReadPicture, _gone.Token);
            foreach (var row in Rows.Where(r => r.CanPick))
            {
                row.Size = await Task.Run(() => row.From.Measure(_gone.Token), _gone.Token);
                row.Refresh();
                UpdateRoom();
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        // The ones that turned out to be impossible aren't picked, nor is everything when it doesn't fit
        Pick(Rows.Where(r => !r.CanPick).ToList(), false);
        var all = New.Sum(r => r.Size?.OnDisk ?? 0);
        if (all > _room && !_isTheirs)
        {
            _tooMuch = all;
            Pick(New.ToList(), false);
        }
        OnPropertyChanged(nameof(CanPickAll));
    }

    public void Dispose() => _gone.Cancel();

    // ------------------------------------------------------------ room for them

    private bool IsMeasured => Picked.All(r => r.Size is not null);

    private long Needed => Picked.Sum(r => r.Size?.OnDisk ?? 0);

    /// <summary>There's no room for the ones picked.</summary>
    public bool IsTooMuch => Needed > _room;

    /// <summary>How much space the ones picked need, and how much there is.</summary>
    public string RoomText
    {
        get
        {
            var picked = Picked.Count;
            if (!IsMeasured) return "Working out how much space they need";
            var room = _room is { } left ? left < 1024 * 1024 ? "the disk is full" : $"there's room for {Formatting.Bytes(left)}" : null;
            if (picked == 0) return room is null ? "" : _tooMuch is { } all ? $"All of them need {Formatting.Bytes(all)}, and {room}. Pick the ones you want." : $"{char.ToUpperInvariant(room[0])}{room[1..]}.";
            var need = $"{(picked == 1 ? "It needs" : "They need")} {Formatting.Bytes(Needed)}";
            if (IsTooMuch) return $"{need}, and {room}. {(picked == 1 ? "Free up some space first." : "Pick fewer, or free up some space first.")}";
            return room is null ? $"{need}." : $"{need}, and {room}.";
        }
    }

    private void UpdateRoom()
    {
        OnPropertyChanged(nameof(IsTooMuch));
        OnPropertyChanged(nameof(RoomText));
        OnPropertyChanged(nameof(ImportText));
        OnPropertyChanged(nameof(CanImport));
    }

    // ------------------------------------------------------------ importing them

    public string ImportText => Picked.Count switch
    {
        0 => "Import",
        1 => "Import 1 instance",
        var many => $"Import {many} instances",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanImport))]
    private bool _isStarting;

    public bool CanImport => !IsStarting && Picked.Count > 0 && IsMeasured && !IsTooMuch;

    /// <summary>What's in the way of importing them now (a world that's open in the game).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    private string? _problem;

    public bool HasProblem => Problem is not null;

    /// <summary>Starts copying the ones picked. Null when something's in the way, which it then shows.</summary>
    /// <param name="isQuiet">See <see cref="PrismImport.IsQuiet"/>.</param>
    public async Task<PrismImport?> StartAsync(bool isQuiet = false)
    {
        if (!CanImport) return null;
        IsStarting = true;
        try
        {
            var picks = Picked.Select(r => new PrismPick(r.From, r.NewName ?? r.Name, r.Size!.Bytes)).ToList();
            _room = await _services.Prism.RoomAsync(); // it may have been open for a while
            UpdateRoom();
            if (IsTooMuch) return null;
            foreach (var pick in picks)
            {
                if (await Task.Run(pick.From.OpenWorld) is not { } world) continue;
                Problem = $"The world {world} in {pick.From.Name} is open in the game. Close the game{(picks.Count > 1 ? $", or leave {pick.From.Name} out" : " first")}.";
                return null;
            }
            return _services.Prism.Start(picks, isQuiet);
        }
        finally
        {
            IsStarting = false;
        }
    }
}

/// <summary>One of Prism Launcher's instances in the list.</summary>
public sealed partial class PrismRow : ObservableObject
{
    private readonly PrismPickerViewModel _picker;

    internal PrismRow(PrismPickerViewModel picker, PrismInstance from, bool isImported, bool hasTwin)
    {
        _picker = picker;
        From = from;
        IsImported = isImported;
        var version = from.GameVersion.Length == 0 ? null : from.Loader == LoaderType.Vanilla ? $"Minecraft {from.GameVersion}" : $"{LoaderInfo.DisplayName(from.Loader)} · {from.GameVersion}";
        var played = from.LastPlayed is { } last ? "Played " + Formatting.Relative(last) : "Never played";
        // Of two with the same name, the folder tells which is which. Where the line breaks, it does between the parts
        Detail = string.Join("\u00A0· ", new[] { version, played, hasTwin ? $"{Say("Folder")} {from.Id}" : null }.OfType<string>().Select(part => Say(part).Replace(' ', '\u00A0')));
    }

    /// <summary>In Modal's language. The parts of a line are put in it one by one, as the whole line is never one of its texts.</summary>
    private static string Say(string text) => Translation.Text(text) ?? text;

    public PrismInstance From { get; }
    public string Name => From.Name;
    public LoaderType Loader => From.Loader;
    public string Detail { get; }

    /// <summary>There's a copy of it in Modal. Another one is made when it's picked all the same.</summary>
    public bool IsImported { get; }

    public bool CanPick => From.Problem is null;

    [ObservableProperty] private bool _isPicked;

    partial void OnIsPickedChanged(bool value) => _picker.OnPicked();

    /// <summary>What it's going to be called, while it's picked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Note), nameof(HasNote))]
    private string? _newName;

    [ObservableProperty] private Bitmap? _picture;

    internal Bitmap? ReadPicture()
    {
        if (From.ReadIcon() is not { } icon) return null;
        try
        {
            using var stream = new MemoryStream(icon.Bytes);
            return Bitmap.DecodeToWidth(stream, 64);
        }
        catch (Exception)
        {
            return null; // one that can't be shown: its letter it is
        }
    }

    /// <summary>How big it is, once it's been measured.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeText))]
    private GameFolderSize? _size;

    public string SizeText => CanPick && Size is { OnDisk: > 0 } size ? Formatting.Bytes(size.OnDisk) : "";

    /// <summary>Why it can't come, or what to know when it does.</summary>
    public string Note
    {
        get
        {
            if (From.Problem is { } problem) return Say(problem);
            var notes = new List<string>();
            if (IsImported) notes.Add(Say("Already in Modal."));
            if (NewName is { } name && (IsImported || name != Name)) notes.Add(Say(IsImported ? $"The new copy is named {name}." : $"It's named {name} in Modal."));
            if (From.NoteWith(Size, Say) is { } leftOut) notes.Add(leftOut);
            return string.Join(" ", notes);
        }
    }

    public bool HasNote => Note.Length > 0;

    /// <summary>More is known about the instance itself.</summary>
    internal void Refresh()
    {
        OnPropertyChanged(nameof(CanPick));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(HasNote));
        OnPropertyChanged(nameof(SizeText));
    }
}
