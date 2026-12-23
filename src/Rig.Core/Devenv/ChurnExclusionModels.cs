using Rig.Core.Reconciliation;

namespace Rig.Core.Devenv;

/// <summary>The operating system whose churn exclusions are audited or configured.</summary>
public enum ExclusionPlatform
{
    /// <summary>macOS (Spotlight, Time Machine, Gatekeeper Developer Tools).</summary>
    MacOs,

    /// <summary>Windows (Microsoft Defender folder and optional process exclusions).</summary>
    Windows,

    /// <summary>Linux (inotify sysctl limits and active file indexers).</summary>
    Linux,
}

/// <summary>Which OS subsystem an exclusion row belongs to.</summary>
public enum ExclusionCategory
{
    /// <summary>macOS Spotlight <c>.metadata_never_index</c> marker.</summary>
    Spotlight,

    /// <summary>macOS Time Machine exclusion via <c>tmutil</c>.</summary>
    TimeMachine,

    /// <summary>macOS Gatekeeper Developer Tools (<c>spctl developer-mode</c>).</summary>
    Gatekeeper,

    /// <summary>Windows Defender folder exclusion (<c>ExclusionPath</c>).</summary>
    DefenderPath,

    /// <summary>Windows Defender process exclusion (<c>ExclusionProcess</c>).</summary>
    DefenderProcess,

    /// <summary>Linux kernel inotify sysctl threshold.</summary>
    Inotify,

    /// <summary>Linux <c>plocate</c>/<c>updatedb</c> exclusion in <c>/etc/updatedb.conf</c>.</summary>
    Plocate,

    /// <summary>KDE Baloo file indexer exclusion.</summary>
    Baloo,

    /// <summary>GNOME Tracker3 / LocalSearch file indexer exclusion.</summary>
    Tracker3,
}

/// <summary>The concrete mutation an exclusion change performs when applied.</summary>
public enum ExclusionActionKind
{
    /// <summary>Nothing to execute (already aligned, skipped, or failed observation).</summary>
    None,

    /// <summary>Create an empty <c>.metadata_never_index</c> marker inside the directory.</summary>
    CreateSpotlightMarker,

    /// <summary>Run <c>tmutil addexclusion &lt;path&gt;</c>.</summary>
    AddTimeMachineExclusion,

    /// <summary>Run <c>Add-MpPreference -ExclusionPath &lt;path&gt;</c> (requires Administrator).</summary>
    AddDefenderPath,

    /// <summary>Run <c>Add-MpPreference -ExclusionProcess &lt;name&gt;</c> (requires Administrator).</summary>
    AddDefenderProcess,

    /// <summary>Write <c>/etc/sysctl.d/99-rig-inotify.conf</c> and reload sysctl (requires root).</summary>
    ConfigureInotify,

    /// <summary>Run <c>balooctl config add excludeFolders &lt;path&gt;</c>.</summary>
    AddBalooExclusion,

    /// <summary>Create an empty <c>.trackerignore</c> marker inside the directory.</summary>
    CreateTrackerIgnore,

    /// <summary>Requires a manual or interactive system step; never applied automatically.</summary>
    ManualOnly,
}

/// <summary>What <c>rig devenv exclusions</c> targets on a machine.</summary>
/// <param name="Platform">The OS platform to plan for.</param>
/// <param name="Home">The user's home folder.</param>
/// <param name="CodeRoot">The estate code root (<c>&lt;codeRoot&gt;</c>).</param>
/// <param name="LocalAppData"><c>LOCALAPPDATA</c> override, when set.</param>
/// <param name="XdgDataHome"><c>XDG_DATA_HOME</c> override, when set.</param>
/// <param name="XdgCacheHome"><c>XDG_CACHE_HOME</c> override, when set.</param>
/// <param name="IncludeProcesses">Windows only: also include compiler and build-tool process exclusions.</param>
public sealed record ExclusionTarget(
    ExclusionPlatform Platform,
    string Home,
    string CodeRoot,
    string? LocalAppData = null,
    string? XdgDataHome = null,
    string? XdgCacheHome = null,
    bool IncludeProcesses = false);

/// <summary>The desired exclusion state derived purely from an <see cref="ExclusionTarget"/>.</summary>
/// <param name="Platform">The target OS platform.</param>
/// <param name="ChurnRoots">The ordered, deduplicated churn directories for this platform.</param>
/// <param name="WindowsProcesses">Optional Windows Defender process names to exclude.</param>
/// <param name="MinInotifyWatches">Minimum <c>fs.inotify.max_user_watches</c> on Linux.</param>
/// <param name="MinInotifyInstances">Minimum <c>fs.inotify.max_user_instances</c> on Linux.</param>
/// <param name="CheckGatekeeper">Whether to audit macOS Gatekeeper Developer Tools.</param>
public sealed record DesiredExclusions(
    ExclusionPlatform Platform,
    IReadOnlyList<string> ChurnRoots,
    IReadOnlyList<string> WindowsProcesses,
    int MinInotifyWatches,
    int MinInotifyInstances,
    bool CheckGatekeeper);

/// <summary>Observed Spotlight and Time Machine state for one macOS churn root.</summary>
/// <param name="Path">The root path.</param>
/// <param name="Exists">Whether the directory exists on disk.</param>
/// <param name="HasSpotlightMarker">Whether <c>.metadata_never_index</c> exists inside <paramref name="Path"/>.</param>
/// <param name="TimeMachineExcluded">True when excluded, false when included, null when <c>tmutil</c> could not answer.</param>
/// <param name="TimeMachineError">The error from <c>tmutil isexcluded</c>, when <paramref name="TimeMachineExcluded"/> is null.</param>
public sealed record MacRootObservation(
    string Path,
    bool Exists,
    bool HasSpotlightMarker,
    bool? TimeMachineExcluded,
    string? TimeMachineError = null);

/// <summary>Observed macOS Gatekeeper Developer Tools status.</summary>
/// <param name="Enabled">True when enabled, false when disabled, null when <c>spctl</c> could not determine status.</param>
/// <param name="Detail">Raw status output or failure reason.</param>
public sealed record GatekeeperObservation(bool? Enabled, string Detail);

/// <summary>Observed Windows Defender exclusion lists.</summary>
/// <param name="Available">Whether <c>Get-MpPreference</c> succeeded.</param>
/// <param name="ExclusionPaths">Configured <c>ExclusionPath</c> entries.</param>
/// <param name="ExclusionProcesses">Configured <c>ExclusionProcess</c> entries.</param>
/// <param name="Error">Error message when <paramref name="Available"/> is false.</param>
public sealed record DefenderObservation(
    bool Available,
    IReadOnlyList<string> ExclusionPaths,
    IReadOnlyList<string> ExclusionProcesses,
    string? Error = null);

/// <summary>Observed Linux <c>plocate</c>/<c>updatedb</c> configuration.</summary>
/// <param name="Active">Whether <c>plocate</c> or <c>updatedb</c> is installed/active.</param>
/// <param name="ConfigPath">Path to <c>updatedb.conf</c>.</param>
/// <param name="PrunePaths">Entries parsed from <c>PRUNEPATHS</c>.</param>
/// <param name="PruneNames">Entries parsed from <c>PRUNENAMES</c>.</param>
/// <param name="Error">Optional read error.</param>
public sealed record PlocateObservation(
    bool Active,
    string ConfigPath,
    IReadOnlyList<string> PrunePaths,
    IReadOnlyList<string> PruneNames,
    string? Error = null);

/// <summary>Observed KDE Baloo file indexer state.</summary>
/// <param name="Active">Whether Baloo is installed and running/enabled.</param>
/// <param name="Command">The CLI name (<c>balooctl6</c> or <c>balooctl</c>), when available.</param>
/// <param name="ExcludedFolders">Expanded folders already in <c>exclude folders</c>.</param>
/// <param name="Error">Optional read error.</param>
public sealed record BalooObservation(
    bool Active,
    string? Command,
    IReadOnlyList<string> ExcludedFolders,
    string? Error = null);

/// <summary>Observed GNOME Tracker3 / LocalSearch state.</summary>
/// <param name="Active">Whether Tracker3 is installed and actively indexing directories.</param>
/// <param name="IndexedDirectories">Resolved directories listed in <c>index-recursive-directories</c>.</param>
/// <param name="IgnoredDirectoryNames">Directory names listed in <c>ignored-directories</c>.</param>
/// <param name="IgnoredMarkerFiles">Marker filenames listed in <c>ignored-directories-with-content</c>.</param>
/// <param name="RootsWithMarker">Churn roots that already contain a recognised ignore marker (e.g. <c>.trackerignore</c>).</param>
/// <param name="Error">Optional read error.</param>
public sealed record Tracker3Observation(
    bool Active,
    IReadOnlyList<string> IndexedDirectories,
    IReadOnlyList<string> IgnoredDirectoryNames,
    IReadOnlyList<string> IgnoredMarkerFiles,
    IReadOnlyList<string> RootsWithMarker,
    string? Error = null);

/// <summary>Observed Linux sysctl limits, existing churn roots, and active indexers.</summary>
/// <param name="MaxUserWatches">Current <c>fs.inotify.max_user_watches</c>, or null when unreadable.</param>
/// <param name="MaxUserInstances">Current <c>fs.inotify.max_user_instances</c>, or null when unreadable.</param>
/// <param name="InotifyError">Error reading <c>/proc/sys/fs/inotify/*</c>, if any.</param>
/// <param name="ExistingRoots">Churn roots that exist on disk.</param>
/// <param name="Plocate">Observed <c>plocate</c>/<c>updatedb</c> state.</param>
/// <param name="Baloo">Observed KDE Baloo state.</param>
/// <param name="Tracker3">Observed GNOME Tracker3 state.</param>
public sealed record LinuxObservation(
    int? MaxUserWatches,
    int? MaxUserInstances,
    string? InotifyError,
    IReadOnlyList<string> ExistingRoots,
    PlocateObservation Plocate,
    BalooObservation Baloo,
    Tracker3Observation Tracker3);

/// <summary>Everything observed from the machine through <see cref="IChurnExclusionPort"/>.</summary>
/// <param name="Platform">The observed platform.</param>
/// <param name="IsAdmin">Whether the process is elevated (Administrator on Windows, root on Unix).</param>
/// <param name="MacRoots">Observed macOS roots (macOS only).</param>
/// <param name="Gatekeeper">Observed Gatekeeper status (macOS only).</param>
/// <param name="Defender">Observed Windows Defender preferences (Windows only).</param>
/// <param name="Linux">Observed Linux sysctl and indexer state (Linux only).</param>
public sealed record ObservedExclusions(
    ExclusionPlatform Platform,
    bool IsAdmin,
    IReadOnlyList<MacRootObservation>? MacRoots = null,
    GatekeeperObservation? Gatekeeper = null,
    DefenderObservation? Defender = null,
    LinuxObservation? Linux = null);

/// <summary>One typed row in an <see cref="ExclusionPlan"/>.</summary>
/// <param name="Category">The OS subsystem this row covers.</param>
/// <param name="Subject">The path, process name, or sysctl key being checked.</param>
/// <param name="Kind">Whether observed state is aligned, would change, changed, refused, or errored.</param>
/// <param name="Detail">Human-readable explanation of the state or planned action.</param>
/// <param name="Action">The concrete action <see cref="IChurnExclusionPort.ApplyAsync"/> executes when applied.</param>
/// <param name="RequiresElevation">True when applying requires Administrator or root privileges.</param>
/// <param name="ManualCommand">The exact command a user can run manually (or elevated) for this row.</param>
/// <param name="TargetValue">Optional target value (for example, the desired sysctl integer threshold).</param>
public sealed record ExclusionChange(
    ExclusionCategory Category,
    string Subject,
    ChangeKind Kind,
    string Detail,
    ExclusionActionKind Action = ExclusionActionKind.None,
    bool RequiresElevation = false,
    string? ManualCommand = null,
    string? TargetValue = null) : IChange;

/// <summary>Outcome of applying a single <see cref="ExclusionChange"/> through <see cref="IChurnExclusionPort"/>.</summary>
/// <param name="Succeeded">True when the mutation succeeded.</param>
/// <param name="Detail">Summary of what was done, or the failure message.</param>
public sealed record ApplyOutcome(bool Succeeded, string Detail);

/// <summary>The full plan produced by <see cref="ChurnExclusionPlanner"/> and updated by <see cref="ChurnExclusionReconciler"/>.</summary>
/// <param name="Platform">The target OS platform.</param>
/// <param name="IsAdmin">Whether the current process has elevated privileges.</param>
/// <param name="Changes">Every evaluated exclusion row in deterministic order.</param>
/// <param name="ElevatedCommands">Copy-pasteable elevated commands (PowerShell on Windows, sudo on Linux) when drift requires elevation.</param>
/// <param name="Hints">Actionable advisory hints (for example, macOS Gatekeeper Developer Tools).</param>
/// <param name="Errors">Errors raised while observing state or applying changes.</param>
public sealed record ExclusionPlan(
    ExclusionPlatform Platform,
    bool IsAdmin,
    IReadOnlyList<ExclusionChange> Changes,
    IReadOnlyList<string> ElevatedCommands,
    IReadOnlyList<string> Hints,
    IReadOnlyList<string> Errors) : IPlan<ExclusionChange>
{
    /// <summary>True when at least one row still needs a change or manual/elevated step.</summary>
    public bool HasPendingDrift => Changes.Any(c => c.Kind is ChangeKind.WouldChange or ChangeKind.Refused);

    /// <summary>True when at least one row would change or did change observed state.</summary>
    public bool HasDrift => Changes.Any(c => c.Kind is ChangeKind.WouldChange or ChangeKind.Changed or ChangeKind.Refused);

    /// <summary>
    /// The exit code for this plan: 2 on error, 1 when unapplied or manual drift remains, 0 when everything is aligned or applied.
    /// </summary>
    public ExitCode ComputeExitCode() =>
        Errors.Count > 0 || Changes.Any(c => c.Kind == ChangeKind.Error)
            ? ExitCode.Error
            : HasPendingDrift
                ? ExitCode.Drift
                : ExitCode.Clean;
}
