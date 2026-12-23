using System.Collections.Concurrent;
using System.Globalization;
using System.Xml.Linq;
using Rig.Core.Processes;

namespace Rig.Core.Estate;

/// <summary>APFS container capacity and pressure breakdown from <c>diskutil apfs list -plist</c> and <c>tmutil</c>.</summary>
/// <param name="Container">Container reference, e.g. <c>disk3</c>.</param>
/// <param name="Total">Container ceiling in bytes.</param>
/// <param name="Free">Unallocated free bytes in the container.</param>
/// <param name="DataUsed">Bytes consumed by the Data volume (<c>/System/Volumes/Data</c>).</param>
/// <param name="VmUsed">Bytes consumed by the VM swap volume (<c>/System/Volumes/VM</c>).</param>
/// <param name="SystemUsed">Bytes consumed by System, Preboot, and Recovery volumes.</param>
/// <param name="Snapshots">Local APFS snapshots reported by <c>tmutil listlocalsnapshots /</c>.</param>
public sealed record ApfsVolumeSummary(
    string Container,
    long Total,
    long Free,
    long DataUsed,
    long VmUsed,
    long SystemUsed,
    IReadOnlyList<string> Snapshots)
{
    /// <summary>Bytes currently allocated in the APFS container.</summary>
    public long Used => Math.Max(0, Total - Free);
}

/// <summary>A catalogued macOS disk consumer with its lifecycle class.</summary>
/// <param name="Label">Human-readable name.</param>
/// <param name="Pattern">Path pattern (<c>~/...</c> or absolute; optional trailing-segment <c>*</c>).</param>
/// <param name="Remedy">What cleans or trims it.</param>
/// <param name="Safety"><c>safe</c> regenerates or is dead; <c>review</c> needs a human look; <c>never</c> is hands-off.</param>
/// <param name="Lifecycle">
/// <c>superseded</c> (permanent relief — dead versions, updater archives, orphaned data),
/// <c>situational</c> (project-scoped stack/apps/worktrees — drop when finished),
/// <c>history</c> (agent sessions/logs — triage by age or project),
/// or <c>refillable</c> (active working cache — refills on next build).
/// </param>
public sealed record MacHog(string Label, string Pattern, string Remedy, string Safety, string Lifecycle);

/// <summary>A tool directory where updates accumulate old releases beside an active symlink.</summary>
/// <param name="Label">Human-readable name for the superseded entries.</param>
/// <param name="ReleasesPattern">Folder holding one file or directory per installed version.</param>
/// <param name="CurrentLinkPattern">Symlink pointing at the active version; falls back to newest entry when absent.</param>
/// <param name="Remedy">Guidance for removing superseded versions.</param>
public sealed record VersionedStore(string Label, string ReleasesPattern, string CurrentLinkPattern, string Remedy);

/// <summary>One macOS hog with its APFS-aware freeable and shared/cloned bytes.</summary>
/// <param name="Hog">The catalogued hog, its remedy, and its lifecycle class.</param>
/// <param name="Size">Freeable (private) and shared (cloned/hardlinked) bytes.</param>
/// <param name="Paths">Concrete files or directories that matched.</param>
public sealed record MacHogHit(MacHog Hog, TreeSize Size, IReadOnlyList<string> Paths);

/// <summary>One top-level folder on macOS with its APFS-aware freeable and shared/cloned bytes.</summary>
/// <param name="Path">Folder path.</param>
/// <param name="Size">Freeable (private) and shared (cloned/hardlinked) bytes.</param>
public sealed record MacFolderEntry(string Path, TreeSize Size);

/// <summary>Complete macOS volume report: APFS container summary, top folders, and known hogs.</summary>
/// <param name="Container">APFS container summary, or null when <c>diskutil</c> could not be read.</param>
/// <param name="Roots">Top-level folders meeting the floor, sorted by freeable bytes descending.</param>
/// <param name="Hogs">Known macOS hogs meeting the floor, ordered by lifecycle priority then freeable bytes.</param>
public sealed record MacVolumeReport(
    ApfsVolumeSummary? Container,
    IReadOnlyList<MacFolderEntry> Roots,
    IReadOnlyList<MacHogHit> Hogs);

/// <summary>
/// Where a macOS APFS volume's space actually went: container capacity, VM swap, local snapshots, top-level folders,
/// and known macOS developer hogs classified by whether deleting them stays deleted (<c>superseded</c>,
/// <c>situational</c>, <c>history</c>) or refills immediately (<c>refillable</c>).
/// </summary>
/// <param name="proc">Runs <c>diskutil</c> and <c>tmutil</c>.</param>
/// <param name="measure">Measures a path's freeable and shared bytes; <see cref="DiskUsage.WalkSize(string)"/> outside tests.</param>
public sealed class MacVolume(IProc proc, Func<string, TreeSize> measure)
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    // Low-RAM Apple Silicon laptops already under swap pressure thrash when four full-tree walkers run at once.
    private const int ScanParallelism = 2;

    // Virtual cloud-backed directories inside ~/Library share st_dev with /System/Volumes/Data under APFS FileProvider.
    private static readonly string[] ExcludedLibrarySubfolders =
    [
        "CloudStorage",
        "Mobile Documents",
    ];

    /// <summary>
    /// Measures local bytes under <paramref name="path"/> without crossing mounted filesystems or walking
    /// macOS cloud-storage roots (<c>Library/CloudStorage</c>, <c>Library/Mobile Documents</c>).
    /// </summary>
    public static TreeSize MeasureLocal(string path) =>
        DiskUsage.WalkSize(path, IsExcludedCloudPath);

    internal static bool IsExcludedCloudPath(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var name = Path.GetFileName(trimmed);
        if (!ExcludedLibrarySubfolders.Contains(name, StringComparer.Ordinal))
        {
            return false;
        }

        var parent = Path.GetDirectoryName(trimmed);
        return parent is not null && string.Equals(Path.GetFileName(parent), "Library", StringComparison.Ordinal);
    }

    private static readonly string[] TopHomeFolders =
    [
        "Library",
        "orca",
        ".nuget",
        ".gradle",
        ".cache",
        ".codex",
        ".local",
        ".gemini",
        ".claude",
        ".android",
        ".vscode",
        ".dotnet",
        ".npm",
        "Downloads",
        ".Trash",
    ];

    private static readonly string[] TopSystemFolders =
    [
        "/Applications",
        "/opt/homebrew",
        "/usr/local",
        "/Library",
    ];

    /// <summary>Lifecycle display order: permanent wins first, refillable red herrings last.</summary>
    public static int LifecycleRank(string lifecycle) => lifecycle switch
    {
        "superseded" => 0,
        "situational" => 1,
        "history" => 2,
        "refillable" => 3,
        _ => 4,
    };

    /// <summary>Versioned binary stores where auto-updates leave old releases beside the active symlink.</summary>
    public static readonly IReadOnlyList<VersionedStore> VersionedStores =
    [
        new(
            "Old Claude Code binaries",
            "~/.local/share/claude/versions",
            "~/.local/bin/claude",
            "delete superseded binaries (keep active symlink target)"),
        new(
            "Old Codex daemon releases",
            "~/.codex/packages/app-server-daemon/releases",
            "~/.codex/packages/app-server-daemon/current",
            "delete superseded releases (keep `current` target)"),
        new(
            "Old Codex standalone releases",
            "~/.codex/packages/standalone/releases",
            "~/.codex/packages/standalone/current",
            "delete superseded releases (keep `current` target)"),
        new(
            "Old pnpm stores",
            "~/Library/pnpm/store",
            "~/Library/pnpm/store/current",
            "delete superseded pnpm store versions (keep active version from `pnpm store path`)"),
    ];

    /// <summary>The known macOS developer and desktop space hogs, classified by lifecycle and safety.</summary>
    public static readonly IReadOnlyList<MacHog> Catalogue =
    [
        // Superseded / recurring dead artefacts (deleting stays gone until next update/run)
        new(".NET runfile cache", "~/Library/Application Support/dotnet/runfile", "delete cached standalone `dotnet run *.cs` builds", "safe", "superseded"),
        new("Pre-rename shared-utilities", "~/Library/Application Support/shared-utilities", "delete dead pre-rename rig data", "safe", "superseded"),
        new("ShipIt updater caches", "~/Library/Caches/*.ShipIt", "safe to delete downloaded update archives", "safe", "superseded"),
        new("Orca updater cache", "~/Library/Caches/orca-updater", "safe to delete downloaded update archives", "safe", "superseded"),
        new("Warp autoupdate cache", "~/Library/Application Support/dev.warp.Warp-Stable/autoupdate", "safe to delete", "safe", "superseded"),
        new("Google updater cache", "~/Library/Application Support/Google/GoogleUpdater/crx_cache", "safe to delete", "safe", "superseded"),
        new("Codex runtime installers", "~/.cache/codex-runtimes/codex-runtime-install-*", "delete leftover runtime installer temp dirs", "safe", "superseded"),
        new("VS Code cached VSIXs", "~/Library/Application Support/Code/CachedExtensionVSIXs", "safe to delete old extension installers", "safe", "superseded"),
        new("Trash", "~/.Trash", "empty Trash in Finder", "safe", "superseded"),

        // Situational / project-scoped (keep while active on that stack; drop when finished)
        new("Android SDK tools", "/opt/homebrew/share/android-commandlinetools", "drop when finished with Android builds", "review", "situational"),
        new("Android AVD emulators", "~/.android/avd", "remove unused emulator images", "review", "situational"),
        new("Gradle caches", "~/.gradle/caches", "delete when idle from Android/JVM builds", "safe", "situational"),
        new("Playwright browsers", "~/Library/Caches/ms-playwright*", "delete; re-downloads on `playwright install`", "safe", "situational"),
        new("Design-system variant cache", "~/.cache/design-system-samples", "delete stale sample variant checkouts", "review", "situational"),
        new("Claude Desktop VM", "~/Library/Application Support/Claude/vm_bundles", "delete if not using local VM mode", "review", "situational"),
        new("Docker Desktop disk", "~/Library/Containers/com.docker.docker", "docker builder prune -f / resize Docker.raw", "review", "situational"),
        new(".NET SDKs (system)", "/usr/local/share/dotnet", "remove unused major SDK/runtime folders", "review", "situational"),
        new(".NET SDKs (user)", "~/.dotnet", "remove old patch SDK/runtime folders", "review", "situational"),
        new("Homebrew", "/opt/homebrew", "brew cleanup --prune=all; audit unused formulae", "review", "situational"),
        new("Orca workspaces", "~/orca/workspaces", "rig estate orca-worktrees / rig estate trim", "review", "situational"),
        new("Downloads", "~/Downloads", "rig estate downloads", "review", "situational"),
        new("Applications", "/Applications", "rig estate apps", "review", "situational"),
        new("VS Code extensions", "~/.vscode", "uninstall unused extensions", "review", "situational"),
        new("Rig runtime copies", "~/Library/Application Support/rig/runtime", "reinstall current runtime (`rig runtime install`) and prune stale copies", "review", "situational"),
        new("Rig OTel binaries", "~/Library/Application Support/rig/otel/bin", "ClickHouse/collector binaries for `rig otel-stack`", "review", "situational"),

        // History / logs (valuable sessions — triage by age/project rather than blind delete)
        new("Orca app state", "~/Library/Application Support/orca", "triage old Orca session state and caches", "review", "history"),
        new("Gemini / Antigravity state", "~/.gemini/antigravity-cli", "triage old conversations and artifacts by age", "review", "history"),
        new("Claude Code sessions", "~/.claude/projects", "triage old session transcripts by project/age", "review", "history"),
        new("Codex sessions", "~/.codex/sessions", "triage old Codex sessions by age", "review", "history"),
        new("Rig OTel logs", "~/Library/Application Support/rig/otel/data", "review rotated local telemetry files", "review", "history"),

        // Refillable active caches (red herrings — refill on next build/run)
        new("NuGet global packages", "~/.nuget/packages", "refills on next `dotnet build` (also pins APFS-cloned bin/ blocks)", "safe", "refillable"),
        new("Google Chrome cache", "~/Library/Caches/Google", "refills during browsing", "safe", "refillable"),
        new("pnpm store", "~/Library/pnpm/store", "pnpm store prune (drops unreferenced only)", "safe", "refillable"),
        new("Codex cache", "~/Library/Caches/com.openai.codex", "refills on Codex use", "safe", "refillable"),
        new("npm cache", "~/.npm", "npm cache clean --force (refills on install)", "safe", "refillable"),
        new("uv cache", "~/.cache/uv", "uv cache prune (drops unreferenced only)", "safe", "refillable"),
        new("Homebrew cache", "~/Library/Caches/Homebrew", "brew cleanup --prune=all", "safe", "refillable"),
    ];

    /// <summary>Inspects the APFS container, top folders, and known hogs on this macOS machine.</summary>
    public async Task<MacVolumeReport> InspectAsync(
        string home,
        string codeRoot,
        long rootFloor,
        long hogFloor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(codeRoot);
        var container = await ReadContainerAsync(cancellationToken).ConfigureAwait(false);
        var roots = await ScanRootsAsync(home, codeRoot, rootFloor, cancellationToken).ConfigureAwait(false);
        var hogs = await ScanHogsAsync(home, Catalogue, VersionedStores, hogFloor, cancellationToken).ConfigureAwait(false);
        return new MacVolumeReport(container, roots, hogs);
    }

    /// <summary>Reads the boot APFS container and local snapshots via <c>diskutil</c> and <c>tmutil</c>.</summary>
    public async Task<ApfsVolumeSummary?> ReadContainerAsync(CancellationToken cancellationToken = default)
    {
        var apfs = await proc.RunAsync(new ProcRequest(["diskutil", "apfs", "list", "-plist"]) { Timeout = ProbeTimeout }, cancellationToken).ConfigureAwait(false);
        if (!apfs.Ok || string.IsNullOrWhiteSpace(apfs.Out))
        {
            return null;
        }

        var tm = await proc.RunAsync(new ProcRequest(["tmutil", "listlocalsnapshots", "/"]) { Timeout = ProbeTimeout }, cancellationToken).ConfigureAwait(false);
        var snapshots = tm.Ok ? ParseSnapshots(tm.Out) : [];
        return ParseApfsList(apfs.Out, snapshots);
    }

    /// <summary>Parses <c>diskutil apfs list -plist</c> XML into the Data container's capacity breakdown.</summary>
    public static ApfsVolumeSummary? ParseApfsList(string plistXml, IReadOnlyList<string>? snapshots = null)
    {
        ArgumentNullException.ThrowIfNull(plistXml);
        XDocument doc;
        try
        {
            doc = XDocument.Parse(plistXml);
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }

        var rootDict = doc.Root?.Element("dict");
        if (rootDict is null || PlistValue(rootDict, "Containers") is not { Name.LocalName: "array" } containers)
        {
            return null;
        }

        ApfsVolumeSummary? bootData = null;
        ApfsVolumeSummary? roleData = null;
        ApfsVolumeSummary? largest = null;
        foreach (var dict in containers.Elements("dict"))
        {
            var reference = PlistString(dict, "ContainerReference") ?? string.Empty;
            var total = PlistLong(dict, "CapacityCeiling") ?? 0;
            var free = PlistLong(dict, "CapacityFree") ?? 0;
            long dataUsed = 0, vmUsed = 0, systemUsed = 0;
            var hasBootDataMount = false;
            var hasDataRole = false;
            if (PlistValue(dict, "Volumes") is { Name.LocalName: "array" } volumes)
            {
                foreach (var volume in volumes.Elements("dict"))
                {
                    var used = PlistLong(volume, "CapacityInUse") ?? 0;
                    var mount = PlistString(volume, "MountPoint") ?? string.Empty;
                    var roles = PlistStrings(volume, "Roles");
                    if (string.Equals(mount, "/System/Volumes/Data", StringComparison.Ordinal))
                    {
                        dataUsed += used;
                        hasBootDataMount = true;
                        hasDataRole = true;
                    }
                    else if (roles.Contains("Data", StringComparer.Ordinal))
                    {
                        dataUsed += used;
                        hasDataRole = true;
                    }
                    else if (string.Equals(mount, "/System/Volumes/VM", StringComparison.Ordinal)
                        || roles.Contains("VM", StringComparer.Ordinal))
                    {
                        vmUsed += used;
                    }
                    else if (roles.Contains("System", StringComparer.Ordinal)
                        || roles.Contains("Preboot", StringComparer.Ordinal)
                        || roles.Contains("Recovery", StringComparer.Ordinal))
                    {
                        systemUsed += used;
                    }
                }
            }

            var summary = new ApfsVolumeSummary(reference, total, free, dataUsed, vmUsed, systemUsed, snapshots ?? []);
            if (hasBootDataMount)
            {
                bootData = summary;
                break;
            }

            if (hasDataRole && roleData is null)
            {
                roleData = summary;
            }

            if (largest is null || summary.Total > largest.Total)
            {
                largest = summary;
            }
        }

        return bootData ?? roleData ?? largest;
    }

    /// <summary>Parses snapshot names from <c>tmutil listlocalsnapshots /</c>.</summary>
    public static IReadOnlyList<string> ParseSnapshots(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return [.. output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith("com.", StringComparison.Ordinal))];
    }

    /// <summary>Measures top-level code, home, and system folders meeting <paramref name="floor"/>.</summary>
    public async Task<IReadOnlyList<MacFolderEntry>> ScanRootsAsync(
        string home,
        string codeRoot,
        long floor = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(codeRoot);
        var candidates = new HashSet<string>(StringComparer.Ordinal);
        if (Directory.Exists(codeRoot))
        {
            var addedChildren = false;
            try
            {
                foreach (var child in Directory.EnumerateDirectories(codeRoot))
                {
                    if (new DirectoryInfo(child).LinkTarget is null)
                    {
                        _ = candidates.Add(child);
                        addedChildren = true;
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Fall back to measuring the code root directly.
            }

            if (!addedChildren)
            {
                _ = candidates.Add(codeRoot);
            }
        }

        foreach (var relative in TopHomeFolders)
        {
            var path = Path.Join(home, relative);
            if (Directory.Exists(path) && new DirectoryInfo(path).LinkTarget is null)
            {
                _ = candidates.Add(path);
            }
        }

        foreach (var system in TopSystemFolders)
        {
            if (Directory.Exists(system) && new DirectoryInfo(system).LinkTarget is null)
            {
                _ = candidates.Add(system);
            }
        }

        var results = new ConcurrentBag<MacFolderEntry>();
        await Parallel.ForEachAsync(
            candidates,
            new ParallelOptions { MaxDegreeOfParallelism = ScanParallelism, CancellationToken = cancellationToken },
            (path, _) =>
            {
                var size = measure(path);
                if (size.Total >= floor)
                {
                    results.Add(new MacFolderEntry(path, size));
                }

                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);

        return [.. results.OrderByDescending(entry => entry.Size.Freeable).ThenByDescending(entry => entry.Size.Total)];
    }

    /// <summary>
    /// Measures every hog in <paramref name="catalogue"/> plus any superseded versions in <paramref name="stores"/>,
    /// ordered by lifecycle priority (<c>superseded</c> first, <c>refillable</c> last) then freeable bytes descending.
    /// </summary>
    public async Task<IReadOnlyList<MacHogHit>> ScanHogsAsync(
        string home,
        IEnumerable<MacHog> catalogue,
        IEnumerable<VersionedStore>? stores = null,
        long floor = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(catalogue);
        var items = catalogue
            .Select(hog => (Hog: hog, Paths: ExpandMatches(hog.Pattern, home)))
            .Where(pair => pair.Paths.Count > 0)
            .ToList();

        foreach (var store in stores ?? [])
        {
            var (active, stale) = FindSupersededVersions(store, home);
            if (stale.Count > 0)
            {
                var detail = active is { Length: > 0 }
                    ? $"{stale.Count} old version(s) (active: {active}); {store.Remedy}"
                    : $"{stale.Count} old version(s); {store.Remedy}";
                items.Add((new MacHog(store.Label, store.ReleasesPattern, detail, "safe", "superseded"), stale));
            }
        }

        var found = new ConcurrentBag<MacHogHit>();
        await Parallel.ForEachAsync(
            items,
            new ParallelOptions { MaxDegreeOfParallelism = ScanParallelism, CancellationToken = cancellationToken },
            (item, _) =>
            {
                long freeable = 0, shared = 0;
                foreach (var path in item.Paths)
                {
                    var size = measure(path);
                    freeable += size.Freeable;
                    shared += size.Shared;
                }

                var combined = new TreeSize(freeable, shared);
                if (combined.Total >= floor)
                {
                    found.Add(new MacHogHit(item.Hog, combined, item.Paths));
                }

                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);

        return [.. found
            .OrderBy(hit => LifecycleRank(hit.Hog.Lifecycle))
            .ThenByDescending(hit => hit.Size.Freeable)
            .ThenByDescending(hit => hit.Size.Total)];
    }

    /// <summary>
    /// Finds every version entry under <paramref name="store"/>'s releases directory except the active one named by
    /// its symlink (or the most recently modified entry when no symlink exists).
    /// </summary>
    public static (string? ActiveName, IReadOnlyList<string> SupersededPaths) FindSupersededVersions(VersionedStore store, string home)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(home);
        var releasesDir = ExpandHome(store.ReleasesPattern, home);
        if (!Directory.Exists(releasesDir))
        {
            return (null, []);
        }

        List<FileSystemInfo> entries;
        try
        {
            entries = [.. new DirectoryInfo(releasesDir).EnumerateFileSystemInfos()
                .Where(entry => !entry.Attributes.HasFlag(FileAttributes.ReparsePoint))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, []);
        }

        if (entries.Count <= 1)
        {
            return (entries.Count == 1 ? entries[0].Name : null, []);
        }

        var activePath = ResolveActiveTarget(ExpandHome(store.CurrentLinkPattern, home));
        var active = activePath is not null
            ? entries.FirstOrDefault(entry => string.Equals(Path.GetFullPath(entry.FullName), activePath, StringComparison.Ordinal))
            : null;
        active ??= entries.OrderByDescending(entry => entry.LastWriteTimeUtc).First();

        var stale = entries
            .Where(entry => !string.Equals(entry.FullName, active.FullName, StringComparison.Ordinal))
            .Select(entry => entry.FullName)
            .Order(StringComparer.Ordinal)
            .ToList();
        return (active.Name, stale);
    }

    /// <summary>Expands a <c>~/...</c> or absolute hog pattern, including a trailing-segment <c>*</c> wildcard.</summary>
    public static IReadOnlyList<string> ExpandMatches(string pattern, string home)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(home);
        var expanded = ExpandHome(pattern, home);
        if (!expanded.Contains('*', StringComparison.Ordinal))
        {
            return Directory.Exists(expanded) && new DirectoryInfo(expanded).LinkTarget is null ? [expanded] : [];
        }

        var parent = Path.GetDirectoryName(expanded);
        var glob = Path.GetFileName(expanded);
        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
        {
            return [];
        }

        try
        {
            return [.. Directory.EnumerateDirectories(parent, glob)
                .Where(dir => new DirectoryInfo(dir).LinkTarget is null)
                .Order(StringComparer.Ordinal)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// Sums freeable bytes across <paramref name="hits"/> while excluding any hit whose matched paths are all nested
    /// under another hit's path in the same collection (for example, <c>/opt/homebrew/share/android-commandlinetools</c>
    /// inside <c>/opt/homebrew</c>).
    /// </summary>
    public static long NonOverlappingFreeable(IEnumerable<MacHogHit> hits)
    {
        ArgumentNullException.ThrowIfNull(hits);
        var list = hits.ToList();
        var allPaths = list
            .SelectMany(hit => hit.Paths)
            .Select(NormalizePrefix)
            .ToList();
        long total = 0;
        foreach (var hit in list)
        {
            if (hit.Paths.Count > 0 && hit.Paths.All(path => IsNestedUnderAnother(NormalizePrefix(path), allPaths)))
            {
                continue;
            }

            total += hit.Size.Freeable;
        }

        return total;
    }

    private static string NormalizePrefix(string path) =>
        Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/') + "/";

    private static bool IsNestedUnderAnother(string candidate, List<string> allPaths) =>
        allPaths.Any(other => other.Length < candidate.Length && candidate.StartsWith(other, StringComparison.Ordinal));

    private static string ExpandHome(string pattern, string home)
    {
        var raw = pattern.StartsWith("~/", StringComparison.Ordinal)
            ? Path.Join(home, pattern[2..])
            : pattern == "~"
                ? home
                : pattern;
        return raw.Contains('*', StringComparison.Ordinal)
            ? raw.Replace('/', Path.DirectorySeparatorChar)
            : Path.GetFullPath(raw);
    }

    private static string? ResolveActiveTarget(string linkPath)
    {
        try
        {
            var info = Directory.Exists(linkPath)
                ? (FileSystemInfo)new DirectoryInfo(linkPath)
                : File.Exists(linkPath)
                    ? new FileInfo(linkPath)
                    : null;
            if (info?.LinkTarget is not { Length: > 0 } target)
            {
                return null;
            }

            var resolved = Path.IsPathRooted(target)
                ? target
                : Path.Join(Path.GetDirectoryName(linkPath) ?? string.Empty, target);
            return Path.GetFullPath(resolved);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static XElement? PlistValue(XElement dict, string key)
    {
        var elements = dict.Elements().ToList();
        for (var i = 0; i < elements.Count - 1; i += 2)
        {
            if (elements[i].Name.LocalName == "key" && elements[i].Value == key)
            {
                return elements[i + 1];
            }
        }

        return null;
    }

    private static string? PlistString(XElement dict, string key) =>
        PlistValue(dict, key) is { Name.LocalName: "string" } el ? el.Value : null;

    private static long? PlistLong(XElement dict, string key) =>
        PlistValue(dict, key) is { Name.LocalName: "integer" } el
        && long.TryParse(el.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    private static List<string> PlistStrings(XElement dict, string key) =>
        PlistValue(dict, key) is { Name.LocalName: "array" } arr
            ? [.. arr.Elements("string").Select(el => el.Value)]
            : [];
}
