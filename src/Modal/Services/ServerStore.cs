using System.Collections.ObjectModel;
using Modal.Core.Servers;
using Modal.ViewModels;

namespace Modal.Services;

/// <summary>All servers on this PC, most recently started first, as live view models.</summary>
public sealed class ServerStore
{
    private readonly AppServices _services;

    public ServerStore(AppServices services)
    {
        _services = services;
        foreach (var server in services.ServerManager.LoadAll())
            All.Add(new ServerViewModel(services, server));
    }

    public ObservableCollection<ServerViewModel> All { get; } = new();

    public ServerViewModel Add(ManagedServer server)
    {
        var vm = new ServerViewModel(_services, server);
        All.Insert(0, vm);
        return vm;
    }

    public void Remove(ServerViewModel vm) => All.Remove(vm);

    public void Save(ServerViewModel vm)
    {
        try
        {
            _services.ServerManager.Save(vm.Model);
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't save the server's settings", ex.Message);
        }
    }

    /// <summary>
    /// When Modal closes: every running server is told to save and stop, so worlds aren't left half-written. Waits a
    /// little while for them, then ends whatever is still running. The wait is asynchronous: the UI thread stays free
    /// to show links handed over while Modal is closing.
    /// </summary>
    public async Task StopAllAsync()
    {
        var running = All.Where(s => s.Process.IsAlive).ToList();
        if (running.Count == 0) return;
        var stops = running.Select(async s =>
        {
            try { await s.Process.StopAsync(TimeSpan.FromSeconds(20)); }
            catch { /* closing anyway */ }
        }).ToArray();
        try
        {
            await Task.WhenAll(stops).WaitAsync(TimeSpan.FromSeconds(25));
        }
        catch
        {
            // closing anyway
        }
        foreach (var s in running)
        {
            try { if (s.Process.IsAlive) s.Process.Kill(); }
            catch { /* already gone */ }
        }
    }
}
