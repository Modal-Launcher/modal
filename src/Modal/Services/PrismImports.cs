using CommunityToolkit.Mvvm.ComponentModel;
using Modal.Core.Import;
using Modal.Core.Instances;
using Modal.Core.Launch;
using Modal.Core.Settings;
using Modal.ViewModels;

namespace Modal.Services;

/// <summary>One of Prism Launcher's instances that was picked: its name in Modal, and how much there is to copy.</summary>
public sealed record PrismPick(PrismInstance From, string Name, long Bytes);

/// <summary>
/// Copies Prism Launcher's instances into Modal (see <see cref="PrismImporter"/>). Each is in the library straight away,
/// like a modpack that's installing: its progress shows wherever it does, with Cancel. One is copied after the other, in
/// the order they were picked. One that's cancelled or fails goes again. UI thread only.
/// </summary>
public sealed class PrismImports
{
    private readonly AppServices _services;
    private readonly PrismImporter _importer;

    /// <summary>Two copies at once only get in each other's way.</summary>
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    public PrismImports(AppServices services)
    {
        _services = services;
        _importer = new PrismImporter(services.Paths, services.Instances);
    }

    // ------------------------------------------------------------ finding them

    /// <summary>Prism Launcher's instances, when it's here and has any.</summary>
    public Task<PrismLibrary?> FindAsync() => Task.Run(PrismLauncher.Find);

    /// <summary>The instances in a folder the player picked (Prism Launcher's, its instances' or one instance's), or null when there are none.</summary>
    public Task<PrismLibrary?> OpenAsync(string path) =>
        Task.Run(() => PrismLauncher.Open(path) is { } folder && PrismLauncher.Read(folder) is { Instances.Count: > 0 } library ? library : null);

    /// <summary>
    /// Marks the ones on a Minecraft version that Modal can't get. The list of versions is Mojang's: it's waited for a
    /// moment only, and without it none are marked.
    /// </summary>
    public async Task CheckAsync(PrismLibrary library)
    {
        try
        {
            var list = await Task.Run(() => _services.Manifest.GetAsync()).WaitAsync(TimeSpan.FromSeconds(2));
            var versions = list.Versions.Select(v => v.Id).ToHashSet();
            foreach (var instance in library.Instances) instance.Check(versions);
        }
        catch (Exception)
        {
            // Offline: starting one says so then
        }
    }

    public bool IsImported(PrismInstance instance) => _services.InstanceStore.All.Any(i => PrismImporter.IsCopyOf(i.Model, instance));

    /// <summary>How much can go on the disk Modal is on, or null when that isn't known.</summary>
    public Task<long?> RoomAsync() => Task.Run(_importer.Room);

    // ------------------------------------------------------------ copying them

    /// <param name="isQuiet">Whoever started it shows how it's going, so no messages for now (see <see cref="PrismImport.IsQuiet"/>).</param>
    public PrismImport Start(IReadOnlyList<PrismPick> picks, bool isQuiet = false)
    {
        var import = new PrismImport(picks, Tell) { IsQuiet = isQuiet };
        UsageLog.Note("import", $"{picks.Count} from Prism Launcher");
        _ = RunAsync(import);
        return import;
    }

    private async Task RunAsync(PrismImport import)
    {
        // Their folders and pictures. The last one first, as each new one goes on top of the library
        await Task.Run(() =>
        {
            foreach (var item in import.Items.Reverse())
            {
                try
                {
                    item.Draft = _importer.Begin(item.Pick.From, item.Pick.Name);
                }
                catch (Exception ex)
                {
                    item.Error = ex;
                }
            }
        });

        var made = new List<InstanceCategory>();
        try
        {
            foreach (var item in import.Items)
            {
                if (item is not { Draft: { } draft, Pick.From.Group: { } group }) continue;
                item.Category = CategoryOf(group, made);
                draft.Instance.Config.Category = item.Category.Id;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Modal's settings can't be saved now: the rest come without a category
            UsageLog.Note("import", "couldn't make a category: " + ex.Message);
        }
        foreach (var item in import.Items.Reverse())
        {
            if (item.Draft is not { } draft) continue;
            var vm = item.Shown = _services.InstanceStore.Add(draft.Instance);
            vm.PrepareCancellation = item.Cancellation;
            vm.State = InstanceState.Preparing;
            vm.Report(new LaunchProgress("Waiting to be copied", 0));
        }

        await Task.WhenAll(import.Items.Select(item => CopyAsync(import, item)));

        // A category made for ones that didn't come goes with them
        try
        {
            foreach (var category in made)
                if (!import.Items.Any(i => i.IsWhole && i.Category == category) && !_services.InstanceStore.All.Any(i => _services.Categories.Of(i) == category))
                    _services.Categories.Delete(category);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            UsageLog.Note("import", "couldn't take back a category: " + ex.Message);
        }
        UsageLog.Note("import", $"{import.Imported.Count} of {import.Count} copied, {import.Failed.Count} failed");
        import.End();
    }

    private async Task CopyAsync(PrismImport import, PrismImport.Item item)
    {
        if (item is not { Draft: { } draft, Shown: { } vm }) return;
        var ct = item.Cancellation.Token;
        try
        {
            await _oneAtATime.WaitAsync(ct);
            try
            {
                import.Now = vm.Name;
                var bytes = item.Pick.Bytes;
                void Show(double fraction)
                {
                    vm.Report(new LaunchProgress("Copying files", fraction, bytes > 0 ? PrismImport.BytesOf(bytes * fraction, bytes) : null));
                    import.Report(item, fraction);
                }
                Show(0);
                var progress = new Progress<double>(fraction =>
                {
                    if (vm.IsPreparing) Show(fraction); // (the last ones can come after its end)
                });
                await Task.Run(() => _importer.Fill(draft, item.Pick.From, progress, ct));
            }
            finally
            {
                _oneAtATime.Release();
            }
            vm.State = InstanceState.Idle;
            vm.Refresh();
            vm.NotifyContentChanged(Array.Empty<(string, string)>()); // its page may be open
            item.IsWhole = true;
            import.Report(item, 1);
            _services.InstanceStore.NotifyChanged();
        }
        catch (Exception ex)
        {
            item.Error = ex;
            vm.State = InstanceState.Idle;
            _services.InstanceStore.Remove(vm);
            import.Report(item, 1);
        }
        finally
        {
            vm.PrepareCancellation = null;
            await Task.Run(draft.Dispose); // takes back what was copied, when it isn't whole
        }
    }

    /// <summary>The category for a group of Prism Launcher's: the one of that name, or a new one.</summary>
    private InstanceCategory CategoryOf(PrismGroup group, List<InstanceCategory> made)
    {
        var store = _services.Categories;
        if (store.All.FirstOrDefault(c => string.Equals(c.Name, group.Name, StringComparison.CurrentCultureIgnoreCase)) is { } have) return have;
        var category = store.Create(group.Name);
        store.SetOpen(category, group.IsOpen);
        made.Add(category);
        return category;
    }

    // ------------------------------------------------------------ how it went

    private void Tell(PrismImport import)
    {
        if (import.Failed is { Count: > 0 } failed)
            _services.Toasts.Error(failed.Count == 1 ? $"Couldn't import {failed[0].Name}" : $"Couldn't import {failed.Count} instances", failed.Count == 1 ? failed[0].Why : import.FailedText);
        if (import.Imported is [var only])
            _services.Toasts.Show(ToastKind.Success, $"Imported {only.Name}", $"{only.Subtitle}. Ready to play.", "Play", () => _ = only.PlayCommand.ExecuteAsync(null));
        else if (import.Imported.Count > 0)
            _services.Toasts.Success($"Imported {import.Imported.Count} instances", "They're ready to play.");
        else if (import.Failed.Count == 0)
            _services.Toasts.Info(import.Count == 1 ? $"Stopped importing {import.Items[0].Pick.Name}" : "Stopped importing");
    }
}

/// <summary>Some instances being copied from Prism Launcher.</summary>
public sealed partial class PrismImport : ObservableObject
{
    internal sealed class Item(PrismPick pick)
    {
        public PrismPick Pick { get; } = pick;
        public CancellationTokenSource Cancellation { get; } = new();
        public InstanceDraft? Draft { get; set; }
        public InstanceCategory? Category { get; set; }

        /// <summary>It in the library, from the start of the copy on.</summary>
        public InstanceViewModel? Shown { get; set; }

        /// <summary>How much of it is there, from 0 to 1.</summary>
        public double Fraction { get; set; }
        public bool IsWhole { get; set; }

        /// <summary>Why it didn't come (cancelled, too).</summary>
        public Exception? Error { get; set; }
    }

    private readonly Action<PrismImport> _tell;
    private bool _isQuiet, _told;

    internal PrismImport(IReadOnlyList<PrismPick> picks, Action<PrismImport> tell)
    {
        Items = picks.Select(p => new Item(p)).ToList();
        _tell = tell;
    }

    internal IReadOnlyList<Item> Items { get; }

    public int Count => Items.Count;

    /// <summary>Until each is copied, or gone again.</summary>
    [ObservableProperty] private bool _isRunning = true;

    /// <summary>The one being copied now.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    private string? _now;

    /// <summary>How much of all of them is copied, from 0 to 100.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Detail))]
    private double _progress;

    public string Title => Now is { } name ? $"Copying {name}" : "Getting ready to copy";

    public string Detail
    {
        get
        {
            var total = Items.Sum(i => i.Pick.Bytes);
            var bytes = BytesOf(total * Progress / 100, total);
            return Count == 1 ? bytes : $"{Say($"{Items.Count(i => i.IsWhole)} of {Count} copied")}, {bytes}";
        }
    }

    internal static string BytesOf(double done, long all) => $"{Formatting.Bytes((long)done)}{Say(" of ")}{Formatting.Bytes(all)}";

    /// <summary>The ones that are in Modal now, whole.</summary>
    public IReadOnlyList<InstanceViewModel> Imported => Items.Where(i => i.IsWhole).Select(i => i.Shown!).ToList();

    /// <summary>The ones that couldn't be copied, and why.</summary>
    public IReadOnlyList<(string Name, string Why)> Failed =>
        Items.Where(i => i.Error is not (null or OperationCanceledException)).Select(i => (i.Pick.Name, i.Error!.Message)).ToList();

    /// <summary>Which couldn't, those with the same reason together.</summary>
    public string FailedText => string.Join("\n", Failed.GroupBy(f => f.Why).Select(g =>
    {
        var names = g.Select(f => f.Name).ToList();
        var last = names.Count > 4 ? Say($"{names.Count - 3} more") : names[^1];
        var others = names.Take(names.Count > 4 ? 3 : names.Count - 1).ToList();
        var which = others.Count > 0 ? $"{string.Join(", ", others)}{Say(" and ")}{last}" : last;
        return $"{Say($"{which} couldn't be copied.")} {Say(g.Key)}";
    }));

    /// <summary>In Modal's language, part by part: there's no telling how many names are in it.</summary>
    private static string Say(string text) => Translation.Text(text) ?? text;

    /// <summary>
    /// Something else shows how it's going (the welcome tour, which is over everything), so it says nothing at its end.
    /// Turned off after that, it does so then.
    /// </summary>
    public bool IsQuiet
    {
        get => _isQuiet;
        set
        {
            _isQuiet = value;
            TellOnce();
        }
    }

    /// <summary>Stops it: the ones that aren't whole yet go again.</summary>
    public void Cancel()
    {
        foreach (var item in Items) item.Cancellation.Cancel();
    }

    internal void Report(Item item, double fraction)
    {
        item.Fraction = fraction;
        var bytes = Items.Sum(i => i.Pick.Bytes);
        Progress = 100 * (bytes > 0 ? Items.Sum(i => i.Pick.Bytes * i.Fraction) / bytes : Items.Average(i => i.Fraction));
    }

    internal void End()
    {
        IsRunning = false;
        TellOnce();
    }

    private void TellOnce()
    {
        if (IsQuiet || IsRunning || _told) return;
        _told = true;
        _tell(this);
    }
}
