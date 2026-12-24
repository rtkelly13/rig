using Rig.Core.Runtime;

namespace Rig.Cli.Runtime;

/// <summary>Asks a local rig web host which copy it runs, through <c>GET /api/status</c>.</summary>
/// <param name="http">The client to ask with; its timeout bounds a host that accepts but never answers.</param>
/// <param name="port">The host's port.</param>
internal sealed class WebStatusProbe(HttpClient http, int port)
{
    /// <summary>What the host answered; null when nothing answers on the port, or the answer is not a status.</summary>
    public async Task<RunningWeb?> ReadAsync(CancellationToken cancellationToken)
    {
        var address = $"http://127.0.0.1:{port}";
        try
        {
            using var response = await http.GetAsync(new Uri($"{address}/api/status"), cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? RunningWeb.Parse(address, await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false))
                : null;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }
}
