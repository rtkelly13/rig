using System.Diagnostics.CodeAnalysis;
using System.Net;
using Rig.Cli.Agent;
using Rig.Cli.Bots;
using Rig.Cli.Browser;
using Rig.Cli.C4;
using Rig.Cli.Chrome;
using Rig.Cli.Desktop;
using Rig.Cli.Devenv;
using Rig.Cli.Estate;
using Rig.Cli.Exploration;
using Rig.Cli.Factory;
using Rig.Cli.Flags;
using Rig.Cli.Forwarding;
using Rig.Cli.Governance;
using Rig.Cli.Image;
using Rig.Cli.Jobs;
using Rig.Cli.Latex;
using Rig.Cli.Mail;
using Rig.Cli.Models;
using Rig.Cli.Otel;
using Rig.Cli.Policy;
using Rig.Cli.Rendering;
using Rig.Cli.ReviewQueue;
using Rig.Cli.Runtime;
using Rig.Cli.Skills;
using Rig.Cli.Status;
using Rig.Cli.Tools;
using Rig.Cli.Traces;
using Rig.Cli.Vault;
using Rig.Cli.Web;
using Rig.Cli.Work;
using Rig.Cli.Workspace;
using Rig.Core.Browser;
using Rig.Core.Chrome.Extension;
using Rig.Core.Devenv;
using Rig.Core.Estate;
using Rig.Core.Exploration;
using Rig.Core.Flags;
using Rig.Core.Jobs;
using Rig.Core.Layout;
using Rig.Core.Orca;
using Rig.Core.Otel;
using Rig.Core.Processes;
using Rig.Core.ReviewQueue;
using Rig.Core.Roots;
using Rig.Core.Services;
using Rig.Core.Skills;
using Rig.Core.Storage;
using Rig.Core.Text;
using Rig.Core.Tools;
using Rig.Core.Vault;
using Rig.Core.WorkItems;
using Rig.Core.Workspace;
using Rig.Core.Worktrees;
using Rig.Core.Wrapups;
using Rig.Image;
using Rig.Web.Mcp;

namespace Rig.Cli;

/// <summary>The composition root: real processes, the real console and this machine's rig checkout.</summary>
[ExcludeFromCodeCoverage(Justification = "Wiring only; RigApp carries the behaviour and is tested.")]
internal static class Program
{
    internal static Task<int> Main(string[] args) => Run(ScheduledLaunch.Apply(ChromeExtensionCommand.HostArguments(args)));

    private static async Task<int> Run(string[] args)
    {
        var exportTree = args.Length > 0 && args[0] == "--export-command-tree";
        var exportWindowsTree = exportTree && args.Contains("windows", StringComparer.Ordinal);
        var exportMacTree = exportTree && args.Contains("macos", StringComparer.Ordinal);
        var exportLinuxTree = exportTree && !exportWindowsTree && !exportMacTree;
        var linux = exportTree ? exportLinuxTree : OperatingSystem.IsLinux();
        // The code root and the checkout, resolved once; everything below derives its paths from this layout.
        var layout = EstateLayout.Current();
        var codeRoot = layout.CodeRoot;
        var checkout = layout.Checkout;
        // The root command and every process it runs are traced, so a failure says which folder and line caused it.
        var scopes = new Dictionary<string, string>
        {
            [RigApp.Source.Name] = "rig.cli",
            [SystemProc.Source.Name] = "rig.proc",
        };
        using var traces = new TraceFileWriter("rig", scopes, Environment.GetEnvironmentVariable, Path.Join(checkout, "temp", "traces", "sdk"), TimeProvider.System);
        var proc = new SystemProc();
        var git = new Git(proc, codeRoot);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var macOs = exportTree ? exportMacTree : OperatingSystem.IsMacOS();
        // The package registries (npm, NuGet), read by `workspace packages`. NuGet's registration resource is served gzipped.
        using var registryHandler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All, CheckCertificateRevocationList = true };
        using var registries = new HttpClient(registryHandler) { Timeout = TimeSpan.FromSeconds(30) };
        var workspace = new WorkspaceCommand(
            new WorkspaceHost(
                layout.Personal,
                layout.ScopesFile,
                home,
                ManagedProjects.RegistryFile(checkout, Environment.CurrentDirectory),
                AgentHost.ConfigUnder(Environment.GetEnvironmentVariable("WORKSPACE_HOME"), home),
                Path.Join(AppData.Current(), "rig.db"),
                layout.ConfigOverlay),
            proc,
            TimeProvider.System,
            Console.Out,
            registries);
        // Created per command; HttpClient opens no connection until the health probe asks for one. Redirects are not
        // followed, so only a 200 from the health endpoint itself counts as healthy.
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, CheckCertificateRevocationList = true };
        using var http = new HttpClient(handler);
        // otel-stack's clients, each with its own timeout: downloads 120 s to the headers, ClickHouse and the sender 30 s.
        // Obsidian plugin downloads share the downloads client.
        using var downloads = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        using var clickhouseHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var otlp = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var exploreSyncHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        // The Vercel API, read by `repo-governance vercel-gating` and `vercel-projects`; the token is resolved on first use.
        using var vercelHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        // The factory GitHub App. Redirects are off so the app JWT is not sent on to another host.
        using var factoryHandler = new HttpClientHandler { AllowAutoRedirect = false, CheckCertificateRevocationList = true };
        using var factoryHttp = new HttpClient(factoryHandler) { Timeout = TimeSpan.FromSeconds(60) };
        var vercel = new Rig.Core.Governance.VercelApi(vercelHttp, new Rig.Core.Governance.VercelToken(Environment.GetEnvironmentVariable, home, proc, TimeProvider.System).ResolveAsync);
        var otelPaths = new OtelPaths(AppData.Current());
        var detached = OperatingSystem.IsWindows() ? (IDetachedStart)new WindowsDetachedStart() : new UnixDetachedStart(proc);
        var signals = new ProcessSignals();
        var probe = new TcpPortProbe();
        var otelRuntime = new CollectorRuntime(otelPaths, proc, detached, OperatingSystem.IsWindows());
        var devenvHost = new DevenvHost(
            home,
            layout.Config("cli-allowlists.json"),
            OperatingSystem.IsWindows(),
            checkout,
            codeRoot,
            Environment.GetEnvironmentVariable("SHELL"),
            ProgramPath.Find,
            Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"),
            macOs,
            Environment.CurrentDirectory,
            Environment.GetEnvironmentVariable("LOCALAPPDATA"),
            Console.In,
            layout.ForHome,
            AgentHost.ConfigUnder(Environment.GetEnvironmentVariable("WORKSPACE_HOME"), home),
            Path.Join(AppData.Current(), "rig.db"));
        var github = new GhApi(proc);
        Gh.OriginReader origin = async _ => RepoSlug.FromRemote(await git.OutAsync(null, "remote", "get-url", "origin").ConfigureAwait(false));
        var servicePlatform = exportWindowsTree || (!exportTree && OperatingSystem.IsWindows())
            ? ServicePlatform.Windows
            : macOs ? ServicePlatform.MacOS : ServicePlatform.Linux;
        var tools = new ToolsCommand(
            new ServiceHost(
                home,
                Environment.CurrentDirectory,
                Rig.Core.Runtime.RuntimeManager.AgentCommand(
                    SelfArgv(),
                    Rig.Core.Runtime.RuntimeManager.RuntimeRoot(AppData.Current()),
                    servicePlatform == ServicePlatform.MacOS,
                    File.Exists),
                servicePlatform,
                proc,
                probe,
                TimeProvider.System,
                Task.Delay,
                async ct => Launchd.GuiDomain(await KnowledgeServerCommand.UserIdAsync(proc, ct).ConfigureAwait(false)),
                Environment.GetEnvironmentVariable("PATH"),
                WindowsUserId(),
                Path.Join(JobState.JobsDir(AppData.Current()), "temp"),
                async ct => await JobsInstallTarget.ManagedPythonwAsync(proc, AppData.Current(), ct).ConfigureAwait(false)),
            new DatabaseToolHost(Path.Join(AppData.Current(), "rig.db"), Path.Join(AppData.Current(), "backups"), TimeProvider.System),
            Console.Out,
            Console.Error);
        var runtimeCheckout = Rig.Cli.Runtime.RuntimeCommand.FindCheckout(AppContext.BaseDirectory)
            ?? Rig.Cli.Runtime.RuntimeCommand.FindCheckout(Environment.CurrentDirectory)
            ?? checkout;
        var app = new RigApp(
            github,
            origin,
            Console.Out,
            Console.Error,
            [
                () => ImageHandler.Build(
                    new ImageHost(
                        checkout,
                        Path.Join(checkout, "temp", "image"),
                        async executable => await ChromiumRenderer.LaunchAsync(executable, Path.Join(checkout, "temp", "image")).ConfigureAwait(false),
                        () => new SvgSkiaRenderer(),
                        new VtracerTool(proc, Path.Join(checkout, "temp", "tools"), VtracerTool.Fetch)),
                    Console.Out,
                    Console.Error),
                () => LatexHandler.Build(
                    proc,
                    new LatexHost(ProgramPath.Find, Environment.GetEnvironmentVariable("PATH") ?? string.Empty, codeRoot, Environment.CurrentDirectory),
                    Console.Out,
                    Console.Error),
                new MdLintCommand(
                    proc,
                    new MdLintHost(Environment.GetEnvironmentVariable, home, layout.Personal),
                    Console.Error).Build,
                new VaultCommand(
                    proc,
                    new VaultHost(Environment.GetEnvironmentVariable, home, layout.Personal),
                    new KnowledgeServerCommand(
                        proc,
                        async ct => new KnowledgeServer(
                            proc,
                            new Launchd(proc, Launchd.AgentsDirUnder(home), Launchd.GuiDomain(macOs ? await KnowledgeServerCommand.UserIdAsync(proc, ct).ConfigureAwait(false) : 0)),
                            new KnowledgeServerPlaces(home, AppData.Current(), layout.Personal),
                            ProgramPath.Find,
                            http),
                        macOs,
                        ProgramPath.Find,
                        Console.Out,
                        Console.Error),
                    Console.Out,
                    Console.Error).Build,
                new ChromeTabsCommand(
                    Environment.GetEnvironmentVariable,
                    home,
                    TimeProvider.System,
                    TimeZoneInfo.Local,
                    Console.Out,
                    (exportTree ? exportWindowsTree : OperatingSystem.IsWindowsVersionAtLeast(8, 1)) ? new ChromeTabsDriver(
                            () => OperatingSystem.IsWindowsVersionAtLeast(8, 1) ? WindowsChrome.Open() : throw new PlatformNotSupportedException("Inspection never opens a native driver."),
                            new GhApi(proc),
                            () => ChromeTabsDriver.LoadOwners(ManagedProjects.RegistryFile(checkout, Environment.CurrentDirectory), layout.Overlay(ManagedProjects.FileName)))
                        : (exportTree ? exportMacTree : OperatingSystem.IsMacOS()) ? new ChromeTabsDriver(
#pragma warning disable CA1416 // The macOS composition is exported for inspection on any host; inspection never opens it.
                            () => OperatingSystem.IsMacOS() || exportMacTree ? MacOSChrome.Open(home) : throw new PlatformNotSupportedException("Inspection never opens a native driver."),
#pragma warning restore CA1416
                            new GhApi(proc),
                            () => ChromeTabsDriver.LoadOwners(ManagedProjects.RegistryFile(checkout, Environment.CurrentDirectory), layout.Overlay(ManagedProjects.FileName)))
                        : linux ? new ChromeTabsDriver(
                            () => OperatingSystem.IsLinux() ? LinuxChrome.Open(Environment.GetEnvironmentVariable, home) : throw new PlatformNotSupportedException("Inspection never opens a native driver."),
                            new GhApi(proc),
                            () => ChromeTabsDriver.LoadOwners(ManagedProjects.RegistryFile(checkout, Environment.CurrentDirectory), layout.Overlay(ManagedProjects.FileName)))
                        : null,
                    exportTree ? exportWindowsTree : OperatingSystem.IsWindowsVersionAtLeast(8, 1),
                    extension: linux
                        ? new ChromeExtensionCommand(
                            new ExtensionInstaller(home, ProgramPath.Find("rig") ?? Environment.ProcessPath ?? "rig"),
                            LinuxChrome.Bridge(Environment.GetEnvironmentVariable, home),
                            Path.Join(AppContext.BaseDirectory, "chrome-extension"),
                            ExtensionPlaces.SocketFolder(Environment.GetEnvironmentVariable, home),
                            Console.Out).Build
                        : null,
                    pressure: OperatingSystem.IsMacOS() ? MacPressure : null).Build,
                () => BotsHandler.Build(
                    new BotsHost(
                        File.Exists(Path.Join(Environment.CurrentDirectory, "docs", "factory", "machines.md"))
                            ? Path.Join(Environment.CurrentDirectory, "docs", "factory", "machines.md")
                            : Path.Join(checkout, "docs", "factory", "machines.md"),
                        File.Exists(Path.Join(Environment.CurrentDirectory, "config", "bots.json"))
                            ? Path.Join(Environment.CurrentDirectory, "config", "bots.json")
                            : layout.Config("bots.json"),
                        Path.Join(AppData.Current(), "rig.db"),
                        Path.Join(codeRoot, "rtkelly-labs", "estate-memory"),
                        proc,
                        TimeProvider.System,
                        FindExecutable: ProgramPath.Find),
                    Console.Out,
                    Console.Error),
                () => FlagsHandler.Build(new FlagStore(Path.Join(AppData.Current(), "rig.db")), Console.Out, Console.Error),
                () => ExploreHandler.Build(
                    new ExploreHost(
                        Path.Join(AppData.Current(), "rig.db"),
                        layout.Config("exploration-sources.json"),
                        () =>
                        {
                            var vaultRoot = VaultPath.Resolve(Environment.GetEnvironmentVariable, home, layout.Personal);
                            var index = VaultUrlIndex.Read(vaultRoot);
                            return new ExplorationVaultContext(index.SavedUrls, index.StarredUrls);
                        },
                        TimeProvider.System,
                        exploreSyncHttp),
                    Console.Out,
                    Console.Error),
                () => Rig.Cli.Memory.MemoryHandler.Build(
                    new Rig.Cli.Memory.MemoryHost(
                        OperatingSystem.IsMacOS() ? new Rig.Core.Memory.MacMemoryProbe() : new Rig.Core.Memory.PortableMemoryProbe(),
                        Rig.Core.Memory.MemoryRules.Default,
                        new Rig.Core.Memory.MemorySampleStore(Path.Join(AppData.Current(), "rig.db"))),
                    Console.Out,
                    Console.Error),
                new C4Command(
                    new C4Host(Path.Join(checkout, "experiments", "c4-okf", "rig"), (directory, arguments) => git.OutAsync(directory, [.. arguments])),
                    Console.Out,
                    Console.Error).Build,
                new DesktopCommand(new DesktopHost(
                    Environment.GetEnvironmentVariable,
                    home,
                    checkout,
                    AppData.Current(),
                    TimeProvider.System,
                    Console.Out,
                    Console.Error,
                    () => DesktopCommand.PlanFlagsFrom(new FlagStore(Path.Join(AppData.Current(), "rig.db")).States()),
                    () =>
                    {
                        if (!OperatingSystem.IsWindows())
                        {
                            return null;
                        }

                        try
                        {
                            return DesktopNative.Open();
                        }
                        catch (Rig.Core.Desktop.DesktopException)
                        {
                            return null;
                        }
                    })).Build,
                () =>
                {
                    var registry = ManagedProjects.RegistryFile(checkout, Environment.CurrentDirectory);
                    var triageDir = Path.Join(Path.GetDirectoryName(Path.GetDirectoryName(registry))!, "temp", "triage");
                    Func<Rig.Core.Chrome.ChromeSession>? openChrome = OperatingSystem.IsWindowsVersionAtLeast(8, 1)
                        ? () => OperatingSystem.IsWindowsVersionAtLeast(8, 1) ? WindowsChrome.Open() : throw new PlatformNotSupportedException("Windows Chrome driver only runs on Windows.")
                        : OperatingSystem.IsMacOS()
                            ? () => OperatingSystem.IsMacOS() ? MacOSChrome.Open(home) : throw new PlatformNotSupportedException("macOS Chrome driver only runs on macOS.")
                            : OperatingSystem.IsLinux()
                                ? () => LinuxChrome.Open(Environment.GetEnvironmentVariable, home)
                                : null;
                    var tabFeedPath = Rig.Core.Chrome.TabTriageFeed.DefaultPath(home, Environment.GetEnvironmentVariable("RIG_FEEDS_DIR"));
                    var tabHost = new TabTriageHost(
                        openChrome,
                        github,
                        vaultOverride =>
                        {
                            var vaultRoot = string.IsNullOrWhiteSpace(vaultOverride)
                                ? VaultPath.Resolve(Environment.GetEnvironmentVariable, home, layout.Personal)
                                : VaultPath.ExpandHome(vaultOverride, home);
                            var index = VaultUrlIndex.Read(vaultRoot);
                            return new Rig.Core.Chrome.TabVaultContext(index.SavedUrls, index.StarredUrls);
                        },
                        (profileDir, urls) => Rig.Core.Chrome.ChromeHistory.VisitsByUrl(
                            Rig.Core.Chrome.ChromeHistory.ProfileFilePath(Environment.GetEnvironmentVariable, home, profileDir, "History"),
                            urls),
                        profileDir => Rig.Core.Chrome.ChromeBookmarks.ReadByUrl(
                            Rig.Core.Chrome.ChromeHistory.ProfileFilePath(Environment.GetEnvironmentVariable, home, profileDir, "Bookmarks")),
                        Path.Join(triageDir, "chrome-vault-candidates.tsv"),
                        TimeProvider.System,
                        FeedPath: tabFeedPath,
                        ReadRules: () => layout.Overlay(Rig.Core.Chrome.TabTriageRules.ConfigName) is { } rulesOverlay && File.Exists(rulesOverlay)
                            ? Rig.Core.Chrome.TabTriageRules.Load(rulesOverlay)
                            : Rig.Core.Chrome.TabTriageRules.Default(checkout),
                        DefaultRulesPath: layout.Overlay(Rig.Core.Chrome.TabTriageRules.ConfigName) ?? Path.Join(checkout, "config", Rig.Core.Chrome.TabTriageRules.ConfigName));
                    return TriageHandler.Build(
                        new TriageHost(Path.Join(AppData.Current(), "rig.db"), Path.Join(triageDir, "queue.md"), registry, tabHost),
                        new QueueGitHub(github, () => layout.Overlay(ManagedProjects.FileName)),
                        Console.Out,
                        Console.Error);
                },
                new JobsCommand(JobsHostFor(layout, home, proc), Console.Out).Build,
                () => WorkHandler.Build(new WorkHost(codeRoot, home), WorkCollectorFor(git, proc, home).CollectAsync, TimeProvider.System, Console.Out, Console.Error),
                new RuntimeCommand(
                    new RuntimeHost(
                        Path.Join(AppData.Current(), Rig.Core.Jobs.JobsSite.RuntimeFolder),
                        runtimeCheckout,
                        home,
                        OperatingSystem.IsWindows(),
                        proc,
                        TimeProvider.System,
                        OperatingSystem.IsMacOS(),
                        OperatingSystem.IsMacOS()
                            ? new RuntimeMac(
                                async ct => new Launchd(proc, Launchd.AgentsDirUnder(home), Launchd.GuiDomain(await KnowledgeServerCommand.UserIdAsync(proc, ct).ConfigureAwait(false))),
                                () => JobsAgentSpecFor(codeRoot, home),
                                new Rig.Core.Runtime.NativeAccessibilityTrust(),
                                TimeSpan.FromSeconds(1),
                                TimeSpan.FromMinutes(2),
                                Launchd.AgentsDirUnder(home),
                                () => !Console.IsInputRedirected && !Console.IsOutputRedirected,
                                Console.In,
                                TimeSpan.FromSeconds(3))
                            : null),
                    Console.Out).Build,
                () => tools.Build(),
                () => MailHandler.Build(
                    new MailHost(Environment.GetEnvironmentVariable, home, layout.Personal, TimeProvider.System),
                    Console.Out,
                    Console.Error),
                new OtelStackCommand(
                    new OtelHost(
                        otelPaths,
                        OtelPins.PlatformKey,
                        macOs,
                        Path.Join(checkout, "temp", "traces", "sdk"),
                        Environment.GetEnvironmentVariable,
                        TimeProvider.System,
                        TimeZoneInfo.Local),
                    new OtelParts(
                        otelRuntime,
                        probe,
                        new OtelInstaller(downloads),
                        async ct => new Launchd(proc, Launchd.AgentsDirUnder(home), Launchd.GuiDomain(await KnowledgeServerCommand.UserIdAsync(proc, ct).ConfigureAwait(false))),
                        new ClickHousePair(otelPaths, signals, detached, probe, otelRuntime, TimeProvider.System, Task.Delay),
                        new ClickHouseClient(clickhouseHttp),
                        new OtlpSender(otlp, new Uri($"http://{ClickHouseConfig.Host}:{ClickHouseConfig.CollectorPort}")),
                        Task.Delay),
                    Console.Out,
                    Console.Error).Build,
                () => StatusHandler.Build(proc, git, Environment.CurrentDirectory, RigConsole.Create(Console.Out)),
                new TracesCommand(
                    Path.Join(checkout, "temp", "traces", "sdk"),
                    Environment.GetEnvironmentVariable,
                    TimeProvider.System,
                    TimeZoneInfo.Local,
                    Console.Out,
                    Console.Error).Build,
                () => new ModelsCommand(new ModelDiscovery(proc, home, ProgramPath.Find), Console.Out).Build(),
                new PolicyCommand(
                    new PolicyHost(layout.Config("cli-allowlists.json"), home, layout.Personal, OperatingSystem.IsWindows(), layout.ForHome),
                    Console.Out,
                    Console.Error).Build,
                new SkillsCommand(
                    new SkillsHost(checkout, home, Environment.CurrentDirectory, Path.Join(codeRoot, "external"), OperatingSystem.IsWindows()),
                    git,
                    new SystemDirectoryLinker(),
                    Console.Out,
                    Console.Error).Build,
                new BrowserCommand(
                    new BrowserHost(
                        home,
                        Environment.GetEnvironmentVariable("SHELL"),
                        OperatingSystem.IsWindows(),
                        Environment.GetEnvironmentVariable,
                        places => OperatingSystem.IsWindows() ? new WindowsUserEnvironment() : new ShellProfileEnvironment(places.ShellProfile)),
                    proc,
                    Console.Out,
                    Console.Error).Build,
                new DevenvCommand(
                    devenvHost,
                    new ObsidianPlugins(downloads),
                    new NerdFonts(downloads),
                    proc,
                    Console.Out,
                    Console.Error).Build,
                new DoctorCommand(devenvHost, proc, TimeProvider.System, Console.Out).Build,
                workspace.Build,
                workspace.BuildSync,
                new FactoryCommand(
                    new FactoryHost(
                        AgentHost.ConfigUnder(Environment.GetEnvironmentVariable("WORKSPACE_HOME"), home),
                        home,
                        Path.Join(AppData.Current(), "rig.db"),
                        ProgramPath.Find,
                        OperatingSystem.IsWindows(),
                        Environment.CurrentDirectory,
                        GitHubRepo: Environment.GetEnvironmentVariable("GH_REPO")),
                    proc,
                    factoryHttp,
                    TimeProvider.System,
                    Console.Out,
                    Console.Error).Build,
                new EstateCommand(
                    new EstateHost(
                        codeRoot,
                        home,
                        Environment.CurrentDirectory,
                        layout.ScopesFile,
                        AgentHost.ConfigUnder(Environment.GetEnvironmentVariable("WORKSPACE_HOME"), home),
                        Environment.GetEnvironmentVariable("LOCALAPPDATA"),
                        ManagedProjects.RegistryFile(checkout, Environment.CurrentDirectory),
                        layout.ConfigOverlay),
                    OrcaHost.Current,
                    proc,
                    new GhApi(proc),
                    TimeProvider.System,
                    Caches.FindTool,
                    Console.Out,
                    Console.Error,
                    new WrapupHost(
                        "rig",
                        new WrapupFollower(AppData.Current(), detached, SelfArgv()),
                        new SystemWrapupClock(TimeProvider.System),
                        WrapupStamps.NewAskId)).Build,
                new GovernanceCommand(new GovernanceHost(codeRoot, Environment.CurrentDirectory, checkout, layout.ConfigOverlay), proc, TimeProvider.System, Console.Out, vercel: vercel).Build,
                new WebCommand(
                    new WebPlaces(
                        checkout,
                        ManagedProjects.RegistryFile(checkout, Environment.CurrentDirectory),
                        Environment.CurrentDirectory,
                        Path.Join(AppData.Current(), "rig.db"),
                        codeRoot,
                        layout.ConfigOverlay),
                    OpenBrowser,
                    Console.Out,
                    Console.Error,
                    RigOps.For(layout),
                    tools.BuildWebAliases()).Build,
            ],
            new AgentLauncher(
                proc,
                new AgentHost(AgentHost.ConfigUnder(Environment.GetEnvironmentVariable("WORKSPACE_HOME"), home), Environment.CurrentDirectory, ProgramPath.Find),
                Console.Out,
                Console.Error),
            [
                new Gh.Pr.PrCommand(
                    new Gh.Pr.LandingGitHub(github, new Gh.Threads.ThreadsGitHub(github)),
                    origin,
                    Gh.Pr.PrCommand.GhMerge(proc),
                    new Gh.Pr.LandingWait(TimeProvider.System, Task.Delay),
                    Console.Out,
                    Console.Error).Build,
            ]);
        if (exportTree || exportWindowsTree)
        {
            await Console.Out.WriteLineAsync(CommandTree.Export(app.BuildRoot(), exportWindowsTree)).ConfigureAwait(false);
            return 0;
        }

        if (app.HandsOver(args))
        {
            // The agent shares this console and handles Ctrl+C itself; rig waits for it and returns its code.
            Console.CancelKeyPress += (_, e) => e.Cancel = true;
        }

        try
        {
            return await app.RunAsync(args, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            // An exception leaves spans open: write them as they stand, then Dispose writes the finished ones.
            traces.Flush(includeOpen: true);
        }
    }

    // What `chrome-tabs relieve` reads: the kernel's free percentage and whether pressure is critical.
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private static Rig.Core.Chrome.PressureReading MacPressure()
    {
        var kernel = Rig.Core.Memory.MacMemoryProbe.Kernel();
        return new(kernel.TotalBytes / 1048576.0, kernel.FreePercent, kernel.Pressure == Rig.Core.Memory.PressureLevel.Critical);
    }

    // The default browser: the shell opens the URL.
    private static void OpenBrowser(Uri page) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true })?.Dispose();

    // The user a scheduled task runs as: DOMAIN\user when the domain is known.
    private static string WindowsUserId() =>
        string.IsNullOrEmpty(Environment.GetEnvironmentVariable("USERDOMAIN")) ? Environment.UserName : $"{Environment.GetEnvironmentVariable("USERDOMAIN")}\\{Environment.UserName}";

    // How to start this same rig again, for the background wrap-up follower.
    private static string[] SelfArgv()
    {
        var process = Environment.ProcessPath ?? "rig";
        var entry = typeof(Program).Assembly.Location;
        return Path.GetFileNameWithoutExtension(process).Equals("dotnet", StringComparison.OrdinalIgnoreCase) && entry.Length > 0 ? [process, entry] : [process];
    }

    // The work list's real sources: git over the estate, gh for pull requests, and Claude's own session files.
    private static WorkCollector WorkCollectorFor(Git git, IProc proc, string home)
    {
        var claude = ClaudeWorkSessions.Home(Environment.GetEnvironmentVariable, home);
        return new WorkCollector(
            new WorkGitFacts(git, new CloneDiscovery(CloneDiscovery.CacheFileUnder(home), TimeProvider.System)),
            new WorkPrSource(new GhApi(proc), WorkPrSource.CacheFileUnder(home)),
            new ClaudeWorkSessions(claude, ClaudeWorkSessions.LedgerDirectory(Environment.GetEnvironmentVariable, claude), ProcessLiveness.IsAlive),
            new FileSystemFolderProbe(cwd => SessionFolders.Resolve(git, cwd)),
            TimeProvider.System);
    }

    // The jobs registry for this checkout: its scripts and the per-user plan.
    private static JobsHost JobsHostFor(EstateLayout layout, string home, IProc proc)
    {
        var (codeRoot, checkout) = (layout.CodeRoot, layout.Checkout);
        var windows = OperatingSystem.IsWindows();
        var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        var machineConfig = AgentHost.ConfigUnder(Environment.GetEnvironmentVariable("WORKSPACE_HOME"), home);
        var site = JobsSite.Locate(
            checkout,
            AppData.Current(),
            JobRegistry.DefaultPlanPath(Environment.GetEnvironmentVariable("APPDATA"), home, windows),
            layout.Personal);
        var environment = new JobsEnvironment(
            Rig.Core.Runtime.RuntimeManager.PublishedFolder(checkout),
            site.Plan,
            MachineConfig.WorkspaceRepo(machineConfig, Path.GetDirectoryName(site.PersonalRoot) ?? codeRoot, home),
            site.PersonalRoot,
            MachineConfig.WorkDirs(machineConfig, codeRoot, home),
            Decisions.DefaultFeedPath(localAppData, home),
            OrcaLocations.Current.EstateUserData(),
            windows);
        return new JobsHost(
            JobState.JobsDir(AppData.Current()),
            () => JobRegistry.Default(environment),
            () => new FlagStore(Path.Join(AppData.Current(), "rig.db")).Effective(),
            TimeProvider.System,
            now => BootTime.At(now, TimeSpan.FromMilliseconds(Environment.TickCount64), windows),
            windows ? new Schtasks(proc, Path.Join(JobState.JobsDir(AppData.Current()), "temp")) : null,
            new ProcessJobExecutor(TimeProvider.System, site.Environment),
            () => OperatingSystem.IsWindowsVersionAtLeast(6, 1) ? Rig.Core.Chrome.Presence.IdleSeconds(new Rig.Core.Chrome.Windows.NativePresence()) : double.PositiveInfinity,
            (path, wait) => RunLock.Hold(path, wait, Thread.Sleep),
            () => new TraceFileWriter(
                "desktop-manager-jobs",
                new Dictionary<string, string> { [JobRunner.Source.Name] = JobRunner.Scope },
                name => Environment.GetEnvironmentVariable(name) ?? site.Environment.GetValueOrDefault(name),
                Path.Join(checkout, "temp", "traces", "sdk"),
                TimeProvider.System),
            ShellWindow.WaitFor,
            Path.Join(AppData.Current(), "traces"),
            (launcher, pythonw, ct) => JobsInstallTarget.ResolveAsync(checkout, AppData.Current(), JobRegistry.DefaultPlanPath(Environment.GetEnvironmentVariable("APPDATA"), home, windows), proc, launcher, pythonw, ct),
            WindowsUserId,
            () => File.Exists(environment.Script("rig")) ? null : environment.Script("rig"),
            JobsAgentFor(home, proc),
            () => JobsAgentSpecFor(codeRoot, home));
    }

    // macOS and Linux schedule the tick themselves; Windows has its Task Scheduler tasks. The launchd domain needs `id -u`,
    // so it is looked up only when the agent is installed or removed, never on a tick.
    private static IJobsAgent? JobsAgentFor(string home, IProc proc) =>
        OperatingSystem.IsMacOS()
            ? new LaunchdJobsAgent(
                async ct => new Launchd(proc, Launchd.AgentsDirUnder(home), Launchd.GuiDomain(await KnowledgeServerCommand.UserIdAsync(proc, ct).ConfigureAwait(false))),
                Launchd.AgentsDirUnder(home))
            : OperatingSystem.IsLinux() ? new SystemdJobsAgent(proc, SystemdJobsAgent.UnitsDir(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"), home)) : null;

    // The agent starts the runtime's rig at a path that never changes: on macOS the signed launch folder, so one
    // Accessibility grant outlives installs; on Linux `current`. The runtime copy sits outside the code tree, so CODE_ROOT
    // is passed explicitly, and launchd's PATH is too bare for git, gh and uv, so the installer's PATH goes with it. The
    // app-data overrides go too, so the tick resolves the same runtime and state folder that install did.
    private static JobsAgentSpec JobsAgentSpecFor(string codeRoot, string home)
    {
        var appData = AppData.Current();
        var runtime = Path.Join(appData, JobsSite.RuntimeFolder);
        var copy = OperatingSystem.IsMacOS() ? Rig.Core.Runtime.RuntimeManager.LaunchFolder(runtime) : Rig.Core.Runtime.RuntimeManager.CurrentLink(runtime);
        var environment = JobsAgentSpec.EnvironmentFor(codeRoot, home, Path.Join(appData, "traces"), Environment.GetEnvironmentVariable);

        return new JobsAgentSpec(Path.Join(copy, JobsSite.PublishFolder, "rig"), copy, JobState.JobsDir(appData), environment);
    }
}
