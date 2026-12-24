using Microsoft.AspNetCore.Routing;
using Rig.Core.Chrome;
using Rig.Core.Chrome.Extension;
using Rig.Core.Chrome.MacOS;
using Rig.Core.Processes;
using Rig.Core.ReviewQueue;
using Rig.Core.Vault;
using Rig.Web.Ops;

namespace Rig.Web;

/// <summary>
/// The ops routes: the triage inbox, Chrome tab triage, the estate's ops answers, and telemetry.
/// </summary>
public sealed class OpsRoutes : IDisposable
{
    /// <summary>Groups the route sources; each is injectable for tests.</summary>
    /// <param name="triage">The persistent triage queue.</param>
    /// <param name="estate">The decisions feed, disk usage and trim cache.</param>
    /// <param name="telemetry">The trace store and explorers.</param>
    /// <param name="tabs">Optional Chrome tab triage service; null disables the tab triage endpoints.</param>
    public OpsRoutes(TriageInbox triage, EstateOps estate, Telemetry telemetry, TabTriageService? tabs = null)
    {
        ArgumentNullException.ThrowIfNull(triage);
        ArgumentNullException.ThrowIfNull(estate);
        ArgumentNullException.ThrowIfNull(telemetry);
        Triage = triage;
        Estate = estate;
        Telemetry = telemetry;
        Tabs = tabs;
    }

    /// <summary>The persistent triage queue.</summary>
    public TriageInbox Triage { get; }

    /// <summary>The Chrome tab triage service, when wired.</summary>
    public TabTriageService? Tabs { get; }

    /// <summary>The estate's ops answers.</summary>
    public EstateOps Estate { get; }

    /// <summary>The trace store and explorers.</summary>
    public Telemetry Telemetry { get; }

    /// <summary>
    /// The real sources for a host serving <paramref name="settings"/>: SQLite and <c>gh</c> for triage, live Chrome
    /// and the Obsidian vault for tab triage, git and the decision feed for the estate, ClickHouse and the day files
    /// for telemetry.
    /// </summary>
    /// <param name="settings">The host's paths, registry and trace folders.</param>
    /// <param name="cancellationToken">Cancels the git origin lookup the wrap-up scanner makes.</param>
    public static async Task<OpsRoutes> ForSettingsAsync(WebHostSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var proc = new SystemProc();
        var github = new GhApi(proc);
        var git = new Git(proc, settings.EstateRoot);
        var signals = await AgentSignals
            .ForEstateAsync(settings.RegistryFile, settings.EstateRoot, git, settings.RegistryOverlayFile, cancellationToken)
            .ConfigureAwait(false);
        var triage = new TriageInbox(settings.DbPath, new QueueGitHub(github, () => settings.RegistryOverlayFile), settings.QueuePath, signals);
        var tabs = BuildTabTriage(settings, proc, github);
        return new(triage, EstateOps.ForSettings(settings), Telemetry.ForTraces(settings.TracesDir), tabs);
    }

    /// <summary>Maps every route group onto <paramref name="routes"/>.</summary>
    /// <param name="routes">Where the endpoints go.</param>
    /// <param name="registry">The managed-projects registry a triage refresh reads.</param>
    public void Map(IEndpointRouteBuilder routes, string registry)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentException.ThrowIfNullOrEmpty(registry);
        if (Tabs is not null)
        {
            TabTriageRoutes.Map(routes, Tabs);
        }

        TriageRoutes.Map(routes, Triage, registry);
        EstateOpsRoutes.Map(routes, Estate);
        TelemetryRoutes.Map(routes, Telemetry);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Triage.Dispose();
        Estate.Dispose();
        Telemetry.Dispose();
    }

    private static TabTriageService BuildTabTriage(WebHostSettings settings, IProc proc, IGitHubApi github)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Func<string, string?> env = Environment.GetEnvironmentVariable;
        Func<ChromeSession>? openChrome = OperatingSystem.IsMacOS()
            ? () => OperatingSystem.IsMacOS() ? OpenMacChrome(proc, home) : throw new PlatformNotSupportedException("macOS Chrome driver only runs on macOS.")
            : OperatingSystem.IsLinux()
                ? () => OpenLinuxChrome(env, home)
                : null;
        var feedPath = TabTriageFeed.DefaultPath(home, env("RIG_FEEDS_DIR"));
        var ledgerPath = Path.Join(
            Path.GetDirectoryName(settings.QueuePath) ?? settings.WorkingDirectory,
            "chrome-vault-candidates.tsv");
        var vaultRoot = ResolveVaultPath(env, home, settings.EstateRoot);
        var ports = new TabTriagePorts(
            openChrome,
            github,
            () =>
            {
                var index = VaultUrlIndex.Read(vaultRoot);
                return new TabVaultContext(index.SavedUrls, index.StarredUrls);
            },
            (profileDir, urls) => ChromeHistory.VisitsByUrl(
                ChromeHistory.ProfileFilePath(env, home, profileDir, "History"),
                urls),
            profileDir => ChromeBookmarks.ReadByUrl(
                ChromeHistory.ProfileFilePath(env, home, profileDir, "Bookmarks")),
            ledgerPath,
            TimeProvider.System,
            feedPath);
        return new TabTriageService(new TabTriageStore(settings.DbPath, TimeProvider.System), ports);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private static ChromeSession OpenMacChrome(IProc proc, string home)
    {
        var chrome = new ChromeMac(
            new ChromeJxa(proc),
            static () => new NativeAxApi(),
            () => ChromeProfiles.Read(home),
            TimeProvider.System);
        return new ChromeSession(
            chrome.ListWindows,
            chrome,
            chrome,
            chrome,
            new NoChromeDesktops(),
            chrome.ForegroundWindow,
            new MacPresence(),
            static (_, _) => new Dictionary<string, string>(),
            chrome.PlanWindows);
    }

    private static ChromeSession OpenLinuxChrome(Func<string, string?> environment, string home)
    {
        var bridge = new SocketExtensionBridge(ExtensionPlaces.SocketFolder(environment, home), TimeSpan.FromSeconds(30));
        var chrome = new ChromeExtension(
            bridge,
            folder => ChromeProfiles.ReadFile(Path.Join(home, ".config", folder, "Local State")),
            TimeProvider.System);
        return new ChromeSession(
            chrome.ListWindows,
            chrome,
            chrome,
            chrome,
            new NoChromeDesktops(),
            chrome.ForegroundWindow,
            new AwayPresence(TimeProvider.System),
            static (_, _) => new Dictionary<string, string>());
    }

    private static string ResolveVaultPath(Func<string, string?> environment, string home, string personal)
    {
        foreach (var variable in new[] { "VAULT_PATH", "TVS_VAULT_PATH" })
        {
            var value = environment(variable);
            if (!string.IsNullOrEmpty(value))
            {
                return value.StartsWith("~/", StringComparison.Ordinal) || value.StartsWith("~\\", StringComparison.Ordinal)
                    ? Path.Combine(home, value[2..])
                    : value;
            }
        }

        return Path.Combine(personal, "obsidian-vault", "Vault");
    }
}
