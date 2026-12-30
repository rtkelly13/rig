using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Rig.Core.Connectivity;
using Rig.Core.Exploration;
using Rig.Core.Paket;
using Rig.Core.Processes;
using Rig.Web.C4;
using Rig.Web.Mcp;

namespace Rig.Web;

/// <summary>
/// The rig web host: one ASP.NET minimal-API server on a loopback port, serving the React app in <c>web/</c> and the
/// JSON routes it calls.
/// </summary>
/// <remarks>
/// Built from the empty builder, so nothing but <see cref="WebHostSettings"/> chooses the address: not
/// <c>ASPNETCORE_URLS</c>, <c>launchSettings.json</c> or an <c>appsettings</c> file.
/// </remarks>
public sealed class RigWebHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly OpsRoutes? _ownedOps;
    private readonly HttpClient? _ownedExploreSyncHttp;
    private readonly HttpClient? _ownedExploreDiscoverHttp;

    private RigWebHost(WebApplication app, OpsRoutes? ownedOps, HttpClient? ownedExploreSyncHttp, HttpClient? ownedExploreDiscoverHttp)
    {
        _app = app;
        _ownedOps = ownedOps;
        _ownedExploreSyncHttp = ownedExploreSyncHttp;
        _ownedExploreDiscoverHttp = ownedExploreDiscoverHttp;
    }

    /// <summary>
    /// Splits a comma-separated host bind list (e.g. <c>127.0.0.1,100.66.13.122</c>), trimming whitespace and
    /// deduplicating entries case-insensitively. Falls back to <c>localhost</c> when empty.
    /// </summary>
    internal static IReadOnlyList<string> ParseBindHosts(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return ["localhost"];
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in host.Split(','))
        {
            var trimmed = raw.Trim();
            if (trimmed.Length > 0 && seen.Add(trimmed))
            {
                result.Add(trimmed);
            }
        }

        return result.Count > 0 ? result : ["localhost"];
    }

    /// <summary>The address the host is bound to; valid once <see cref="StartAsync"/> has returned.</summary>
    public Uri Address
    {
        get
        {
            var bound = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault()
                ?? throw new InvalidOperationException("The web host is not started.");
            return new Uri(bound.Replace("[::]", "localhost", StringComparison.Ordinal), UriKind.Absolute);
        }
    }

    /// <summary>
    /// Builds the host. <paramref name="mcp"/> backs the MCP
    /// tools, and <paramref name="routes"/> supplies the triage, estate and telemetry routes; null builds the real
    /// ones for this machine.
    /// </summary>
    /// <param name="settings">The host's address, preview flag and paths.</param>
    /// <param name="mcp">The MCP tools; null builds the real ones for this checkout.</param>
    /// <param name="routes">The ops routes; null builds the real ones for this machine.</param>
    /// <param name="exploreHttp">Optional HTTP client for exploration sync and source discovery (caller-owned when supplied).</param>
    /// <param name="cancellationToken">Cancels building the real ops routes, including their git origin lookup.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The default RigOps is registered in the service collection, which owns and disposes it.")]
    public static async Task<RigWebHost> CreateAsync(
        WebHostSettings settings,
        RigOps? mcp = null,
        OpsRoutes? routes = null,
        HttpClient? exploreHttp = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(kestrel =>
        {
            foreach (var entry in ParseBindHosts(settings.Host))
            {
                if (IPAddress.TryParse(entry, out var address))
                {
                    kestrel.Listen(address, settings.Port);
                }
                else
                {
                    kestrel.ListenLocalhost(settings.Port);
                }
            }
        });
        builder.Services.AddRoutingCore();
        builder.Services.AddLogging();
        var ops = mcp ?? RigOps.Default();
        _ = builder.Services.AddRigMcp(ops).WithHttpTransport();
        var app = builder.Build();
        var owned = routes is null
            ? await OpsRoutes.ForSettingsAsync(settings, cancellationToken).ConfigureAwait(false)
            : null;
        var ownedExploreSyncHttp = exploreHttp is null ? new HttpClient { Timeout = TimeSpan.FromSeconds(30) } : null;
        var ownedExploreDiscoverHttp = exploreHttp is null ? ExplorationDiscovery.CreateSafeHttpClient() : null;
        var host = new RigWebHost(app, owned, ownedExploreSyncHttp, ownedExploreDiscoverHttp);
        app.UseRouting();
        HostRoutes.Map(app, settings, () => host.Address.Port);
        FrontendRoutes.Map(app, settings);
        _ = app.MapMcp("/api/mcp");
        (routes ?? owned!).Map(app, settings.RegistryFile);
        var codeRoot = settings.EffectiveCodeRoot;
        var proc = new SystemProc();
        var git = new Git(proc, codeRoot);
        ConnectivityRoutes.Map(app, settings, new EstateGraph(git, TimeProvider.System, new PaketSidecar(proc)), Rig.Core.Roots.CodeRoot.Personal(codeRoot));
        JobsRoutes.Map(app, ops);
        var exploreCatalog = Path.Join(
            Path.GetDirectoryName(Path.GetFullPath(settings.RegistryFile)) ?? Path.Join(settings.WorkingDirectory, "config"),
            "exploration-sources.json");
        ExploreRoutes.Map(
            app,
            new ExplorationStore(settings.DbPath, TimeProvider.System),
            exploreCatalog,
            new ExplorationSyncClient(exploreHttp ?? ownedExploreSyncHttp!, TimeProvider.System),
            TimeProvider.System,
            new ExplorationDiscovery(exploreHttp ?? ownedExploreDiscoverHttp!));
        C4Routes.Map(app, settings);
        return host;
    }

    /// <summary>Starts listening.</summary>
    public Task StartAsync(CancellationToken cancellationToken = default) => _app.StartAsync(cancellationToken);

    /// <summary>Stops listening, letting requests in flight finish.</summary>
    public Task StopAsync(CancellationToken cancellationToken = default) => _app.StopAsync(cancellationToken);

    /// <summary>Completes when the host stops: on <paramref name="cancellationToken"/>, or when the process is asked to stop.</summary>
    public Task WaitForShutdownAsync(CancellationToken cancellationToken = default) => _app.WaitForShutdownAsync(cancellationToken);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        _ownedExploreSyncHttp?.Dispose();
        _ownedExploreDiscoverHttp?.Dispose();
        _ownedOps?.Dispose();
        await _app.DisposeAsync().ConfigureAwait(false);
    }
}
