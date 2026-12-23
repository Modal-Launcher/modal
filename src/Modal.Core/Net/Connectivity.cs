namespace Modal.Core.Net;

/// <summary>
/// Whether this computer can reach the internet: any answer at all (whatever its status) from any of a few unrelated
/// places counts, so one site being down, or blocked, doesn't make Modal think it's offline. Offline accounts
/// (Auth.AccountStore) are only for when it isn't.
/// </summary>
public static class Connectivity
{
    private static readonly string[] Probes =
    {
        "https://api.minecraftservices.com/",
        "https://login.live.com/",
        "https://www.google.com/generate_204",
        "https://1.1.1.1/",
        "http://www.msftconnecttest.com/connecttest.txt",
    };

    public static async Task<bool> IsOnlineAsync(CancellationToken ct)
    {
        // No network at all (Wi-Fi off, cable out): no need to wait for the probes to fail.
        if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()) return false;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(6));
        var probes = Probes.Select(url => ReachesAsync(url, limit.Token)).ToList();
        while (probes.Count > 0)
        {
            var done = await Task.WhenAny(probes);
            probes.Remove(done);
            if (await done)
            {
                limit.Cancel();
                return true;
            }
        }
        ct.ThrowIfCancellationRequested();
        return false;
    }

    private static async Task<bool> ReachesAsync(string url, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await ModalHttp.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
