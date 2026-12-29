using System.Diagnostics.CodeAnalysis;
using System.Formats.Tar;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Rig.Core.Files;
using Rig.Core.Paket;
using Rig.Core.Processes;
using Rig.Core.Roots;
using Rig.Core.Storage;
using Rig.Core.Text;

namespace Rig.Core.Runtime;

/// <summary>The copies runtime uses: the commit in use, the one kept for rollback, and the checkout they came from.</summary>
/// <param name="Current">The short sha of the copy in use.</param>
/// <param name="Previous">The short sha of the copy kept for rollback.</param>
/// <param name="Repo">The checkout the copies were built from.</param>
public sealed record RuntimeState(string? Current = null, string? Previous = null, string? Repo = null);

/// <summary>What a copy's <c>installed.json</c> records.</summary>
/// <param name="Sha">The full commit sha the copy was extracted from.</param>
/// <param name="Ref">The ref it was installed as.</param>
/// <param name="Repo">The checkout it came from.</param>
/// <param name="InstalledAt">When it was installed, in ISO 8601.</param>
public sealed record InstalledInfo(string? Sha = null, string? Ref = null, string? Repo = null, string? InstalledAt = null);

/// <summary>A step of an install or rollback failed; the message says which and why.</summary>
public sealed class RuntimeInstallException : Exception
{
    /// <summary>Creates the exception.</summary>
    public RuntimeInstallException()
    {
    }

    /// <summary>Creates the exception with <paramref name="message"/>.</summary>
    /// <param name="message">What failed and why.</param>
    public RuntimeInstallException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with <paramref name="message"/> and its cause.</summary>
    /// <param name="message">What failed and why.</param>
    /// <param name="innerException">The cause.</param>
    public RuntimeInstallException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>How an install ended.</summary>
/// <param name="Sha">The full commit sha.</param>
/// <param name="Copy">The copy's folder.</param>
/// <param name="Changed">Whether <c>current</c> moved.</param>
/// <param name="Previous">The copy kept for rollback.</param>
/// <param name="Removed">The old copies removed.</param>
/// <param name="SigningProblem">Why the identity, which exists, did not sign the copy; null when it signed or there is none.</param>
/// <param name="KeptLaunch">
/// The sha of the signed launch folder left in place because the new copy could not be signed; null when the launch folder
/// was refreshed or there is none.
/// </param>
public sealed record RuntimeInstallResult(
    string Sha,
    string Copy,
    bool Changed,
    string? Previous,
    IReadOnlyList<string> Removed,
    string? SigningProblem = null,
    string? KeptLaunch = null);

/// <summary>What <c>rig runtime status</c> shows.</summary>
/// <param name="Root">The runtime folder.</param>
/// <param name="Link">The <c>current</c> link.</param>
/// <param name="State">The recorded current and previous copies.</param>
/// <param name="Current">The current copy's metadata, or null when nothing is installed.</param>
/// <param name="Previous">The previous copy's metadata, or null when none is kept.</param>
/// <param name="Behind">How many commits the current copy is behind the compared ref, or null when unknown.</param>
public sealed record RuntimeStatus(string Root, string Link, RuntimeState State, InstalledInfo? Current, InstalledInfo? Previous, int? Behind);

/// <summary>
/// The pinned copy of one commit that the scheduled tasks run from. Each copy is a plain folder under <c>&lt;app data&gt;/runtime/&lt;sha12&gt;</c>,
/// with its published <c>rig</c>, and <c>current</c> is the link the tasks and the PATH shim follow.
/// </summary>
/// <param name="proc">Runs git, dotnet and, on Windows, <c>mklink</c>.</param>
/// <param name="root">The runtime folder, normally <c>&lt;app data&gt;/runtime</c>.</param>
/// <param name="clock">The clock <c>installed.json</c> stamps its time with.</param>
/// <param name="signing">Signs each copy's <c>rig</c> with the local identity before its checks; null leaves the build's ad-hoc signature.</param>
/// <param name="fixedLaunch">
/// Whether to keep <see cref="LaunchFolder"/>, a clone of the current copy at a path that never changes, for macOS: an
/// Accessibility grant is keyed on the executable's resolved path, and <c>current</c> resolves to a new folder every install.
/// </param>
public sealed class RuntimeManager(IProc proc, string root, TimeProvider clock, CodeSigning? signing = null, bool fixedLaunch = false)
{
    /// <summary>The length of a copy's folder name.</summary>
    public const int ShortShaLength = 12;

    /// <summary>The link the tasks and the shim follow.</summary>
    public const string LinkName = "current";

    /// <summary>The fixed-path clone of the current copy that macOS launch agents needing Accessibility start from.</summary>
    public const string LaunchName = "launch";

    /// <summary>The file recording current and previous.</summary>
    public const string StateName = "state.json";

    /// <summary>The file recording what a copy was built from.</summary>
    public const string InstalledName = "installed.json";

    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(300);
    private static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(30);
    private static readonly IReadOnlyDictionary<string, string> NoPrompt = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["GIT_TERMINAL_PROMPT"] = "0",
    };

    /// <summary>The runtime folder under <paramref name="appData"/>.</summary>
    public static string RuntimeRoot(string appData) => Path.Join(appData, "runtime");

    /// <summary>The <c>current</c> link under <paramref name="root"/>.</summary>
    public static string CurrentLink(string root) => Path.Join(root, LinkName);

    /// <summary>The fixed-path clone of the current copy under <paramref name="root"/>.</summary>
    public static string LaunchFolder(string root) => Path.Join(root, LaunchName);

    /// <summary>
    /// The commit of the copy whose <see cref="PublishedFolder"/> is <paramref name="publishedFolder"/>, such as a running
    /// rig's <see cref="AppContext.BaseDirectory"/>; null for a build in a checkout, which has no <c>installed.json</c>.
    /// </summary>
    public static string? CopySha(string publishedFolder) =>
        Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(publishedFolder)) is { } copy ? ReadInstalled(copy).Sha : null;

    /// <summary>Whether <paramref name="path"/> belongs to an installed copy rather than a checkout.</summary>
    public static bool RunningCopy(string path, string root) =>
        PathResolution.IsUnder(PathResolution.Resolve(path), PathResolution.Resolve(root));

    /// <summary>
    /// The command a macOS LaunchAgent starts in place of <paramref name="self"/>: the launch copy's <c>rig</c> when
    /// <paramref name="self"/> is an installed copy's and the launch copy exists, so the agent keeps one signed identity
    /// across installs; otherwise <paramref name="self"/> unchanged (a checkout, <c>dotnet</c> and a DLL, or another OS).
    /// </summary>
    public static IReadOnlyList<string> AgentCommand(IReadOnlyList<string> self, string root, bool macOs, Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(self);
        ArgumentNullException.ThrowIfNull(exists);
        var launch = Path.Join(PublishedFolder(LaunchFolder(root)), "rig");
        return macOs && self is [var executable] && RunningCopy(executable, root) && exists(launch) ? [launch] : self;
    }

    /// <summary>The folder <c>dotnet publish</c> writes a copy's <c>rig</c> into.</summary>
    public static string PublishedFolder(string copy) => Path.Join(copy, "rig");

    /// <summary>The projects published into <see cref="PublishedFolder"/>, <c>rig</c>.</summary>
    public static IReadOnlyList<string> PublishedProjects { get; } = ["Rig.Cli"];

    /// <summary>
    /// The folder the <c>Rig.Paket</c> sidecar is published into: <c>paket</c> under <see cref="PublishedFolder"/>, never the
    /// same folder as rig, so its <c>deps.json</c> and Paket.Core, FSharp.Core and Newtonsoft.Json stay out of rig's.
    /// </summary>
    public static string PublishedSidecarFolder(string copy) => Path.Join(PublishedFolder(copy), PaketSidecar.Folder);

    /// <summary>A copy's published Paket sidecar, as <c>dotnet publish</c> wrote it.</summary>
    public static string PublishedSidecar(string copy, bool windows) => Path.Join(PublishedSidecarFolder(copy), PaketSidecar.FileName(windows));

    /// <summary>A copy's published <c>rig</c>, as <c>dotnet publish</c> wrote it.</summary>
    public static string Published(string copy, string name, bool windows) =>
        Path.Join(PublishedFolder(copy), windows ? $"{name}.exe" : name);

    /// <summary>The folder this manager keeps its copies in.</summary>
    public string Root => root;

    /// <summary>
    /// The checkout the copies under <paramref name="runtimeRoot"/> were built from, as its state file records it;
    /// null when nothing is installed or the state cannot be read.
    /// </summary>
    public static string? RecordedRepo(string runtimeRoot)
    {
        try
        {
            return ReadStateAt(runtimeRoot).Repo is { Length: > 0 } repo ? repo : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>The recorded current and previous copies; empty when nothing is installed.</summary>
    public RuntimeState ReadState() => ReadStateAt(root);

    private static RuntimeState ReadStateAt(string root)
    {
        var path = Path.Join(root, StateName);
        if (!File.Exists(path))
        {
            return new RuntimeState();
        }

        var node = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8))
            ?? throw new InvalidDataException($"{path} is empty.");
        return node is JsonObject state
            ? new RuntimeState(Text(state, "current"), Text(state, "previous"), Text(state, "repo"))
            : throw new InvalidDataException($"{path} is not a JSON object.");
    }

    /// <summary>Writes <paramref name="state"/> as indented JSON, replacing it atomically.</summary>
    /// <param name="state">The state to record.</param>
    public void WriteState(RuntimeState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _ = Directory.CreateDirectory(root);
        WriteJson(
            Path.Join(root, StateName),
            new JsonObject
            {
                ["current"] = state.Current,
                ["previous"] = state.Previous,
                ["repo"] = state.Repo,
            });
    }

    /// <summary>A copy's <c>installed.json</c>, or all-null when the copy has none.</summary>
    /// <param name="copy">The copy's folder.</param>
    public static InstalledInfo ReadInstalled(string copy)
    {
        var path = Path.Join(copy, InstalledName);
        if (!File.Exists(path))
        {
            return new InstalledInfo();
        }

        var node = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8))
            ?? throw new InvalidDataException($"{path} is empty.");
        return node is JsonObject installed
            ? new InstalledInfo(Text(installed, "sha"), Text(installed, "ref"), Text(installed, "repo"), Text(installed, "installed_at"))
            : throw new InvalidDataException($"{path} is not a JSON object.");
    }

    /// <summary>The copy in use, the one kept for rollback, and how far the current one is behind <paramref name="refName"/>.</summary>
    /// <param name="refName">The ref to compare with, as of the repo's last fetch.</param>
    public RuntimeStatus Status(string refName)
    {
        var state = ReadState();
        var current = state.Current is { Length: > 0 } name ? ReadInstalled(Path.Join(root, name)) : null;
        var previous = state.Previous is { Length: > 0 } previousName ? ReadInstalled(Path.Join(root, previousName)) : null;
        var behind = state.Repo is { Length: > 0 } repo && current?.Sha is { Length: > 0 } sha
            ? CommitsBehind(repo, sha, refName)
            : null;
        return new RuntimeStatus(root, CurrentLink(root), state, current, previous, behind);
    }

    /// <summary>
    /// Builds a copy of <paramref name="refName"/> from <paramref name="repo"/>, checks it runs, then makes it current.
    /// The copy it replaces is kept for rollback. Installing the commit already current changes nothing.
    /// </summary>
    /// <param name="repo">The checkout to take the commit from.</param>
    /// <param name="refName">The commit to install.</param>
    /// <param name="fetch">Whether to fetch origin first for an <c>origin/*</c> ref.</param>
    /// <param name="progress">Reports each step.</param>
    public RuntimeInstallResult Install(string repo, string refName, bool fetch = true, Action<string>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(refName);
        _ = Directory.CreateDirectory(root);
        if (!Directory.Exists(repo))
        {
            throw new RuntimeInstallException($"{repo} is not a checkout: no such folder.");
        }

        repo = PathResolution.Resolve(repo);
        var state = ReadState();
        var sha = ResolveCommit(repo, refName, fetch);
        var name = sha[..Math.Min(sha.Length, ShortShaLength)];
        var copy = Path.Join(root, name);
        if (state.Current == name && Path.Exists(CurrentLink(root)))
        {
            if (fixedLaunch && (ReadInstalled(LaunchFolder(root)).Sha != sha || Unsigned(LaunchFolder(root))))
            {
                var refused = Sign(copy, progress);
                var kept = KeepSignedLaunch(refused, progress);
                if (kept is null)
                {
                    RefreshLaunch(copy, progress);
                }

                return new RuntimeInstallResult(sha, copy, Changed: false, state.Previous, [], refused, kept);
            }

            return new RuntimeInstallResult(sha, copy, Changed: false, state.Previous, []);
        }

        if (!File.Exists(Path.Join(copy, InstalledName)))
        {
            var staging = Path.Join(root, name + ".partial");
            TryRemoveTree(staging);
            TryRemoveTree(copy);
            progress?.Invoke($"Extracting {name} from {repo}");
            Extract(repo, sha, staging);
            Directory.Move(staging, copy);
            progress?.Invoke("Publishing rig");
            try
            {
                Publish(copy);
            }
            catch (RuntimeInstallException)
            {
                TryRemoveTree(copy);
                throw;
            }
        }

        var signingProblem = Sign(copy, progress);
        progress?.Invoke("Checking it runs");
        var problems = Check(copy);
        if (problems.Count > 0)
        {
            if (!File.Exists(Path.Join(copy, InstalledName)))
            {
                TryRemoveTree(copy);
            }

            throw new RuntimeInstallException(
                "the new copy failed its checks; current is unchanged:\n- " + string.Join("\n- ", problems));
        }

        WriteInstalled(
            copy,
            new InstalledInfo(sha, refName, repo, clock.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss'+00:00'", CultureInfo.InvariantCulture)));
        PointCurrent(copy);
        var previous = state.Current != name ? state.Current : state.Previous;
        try
        {
            WriteState(new RuntimeState(name, previous, repo));
        }
        catch
        {
            TryRestoreCurrent(state.Current);
            throw;
        }

        var keptLaunch = KeepSignedLaunch(signingProblem, progress);
        if (keptLaunch is null)
        {
            RefreshLaunch(copy, progress);
        }

        var removed = Prune(previous is null ? [name, LaunchName] : [name, previous, LaunchName]);
        return new RuntimeInstallResult(sha, copy, Changed: true, previous, removed, signingProblem, keptLaunch);
    }

    /// <summary>Points <c>current</c> at the copy kept for rollback and makes the copy it replaces the new previous.</summary>
    /// <exception cref="RuntimeInstallException">There is no previous copy to roll back to.</exception>
    /// <param name="progress">Reports a launch folder that could not be refreshed.</param>
    public RuntimeState Rollback(Action<string>? progress = null)
    {
        var state = ReadState();
        if (state.Previous is not { Length: > 0 } previous || !File.Exists(Path.Join(root, previous, InstalledName)))
        {
            throw new RuntimeInstallException("no previous copy to roll back to");
        }

        PointCurrent(Path.Join(root, previous));
        var swapped = new RuntimeState(previous, state.Current, state.Repo);
        try
        {
            WriteState(swapped);
        }
        catch
        {
            TryRestoreCurrent(state.Current);
            throw;
        }

        RefreshLaunch(Path.Join(root, previous), progress);
        return swapped;
    }

    /// <summary>
    /// Repoints <c>current</c> at <paramref name="copy"/>: a directory junction on Windows, a symlink elsewhere, and a
    /// directory copy where neither can be made. A link that cannot be replaced puts the old one back.
    /// </summary>
    /// <param name="copy">The copy to make current.</param>
    public void PointCurrent(string copy)
    {
        var link = CurrentLink(root);
        string? old = null;
        string? backup = null;
        if (IsLink(link))
        {
            old = LinkTarget(link);
            RemoveLink(link);
        }
        else if (Path.Exists(link) || Directory.Exists(link) || File.Exists(link))
        {
            if (!Directory.Exists(link) || !File.Exists(Path.Join(link, InstalledName)))
            {
                throw new RuntimeInstallException($"{link} exists and is not a link; move it aside");
            }

            backup = link + ".backup." + Guid.NewGuid().ToString("N");
            Directory.Move(link, backup);
        }

        try
        {
            try
            {
                MakeLink(link, copy);
            }
            catch (RuntimeInstallException ex) when (HandleWindowsCopyFallback(ex, link, copy, old))
            {
            }

            if (backup is not null && Directory.Exists(backup))
            {
                TryRemoveTree(backup);
            }
        }
        catch
        {
            RestoreBackupOrOldLink(link, old, backup);
            throw;
        }
    }

    [ExcludeFromCodeCoverage(Justification = "Link replacement failure recovery")]
    private void RestoreBackupOrOldLink(string link, string? old, string? backup)
    {
        if (backup is not null && !Path.Exists(link) && Directory.Exists(backup))
        {
            _ = BestEffort.Io(() => Directory.Move(backup, link));
        }
        else if (old is not null && !Path.Exists(link))
        {
            try
            {
                _ = BestEffort.Io(() => MakeLink(link, old));
            }
            catch (RuntimeInstallException)
            {
                // The caller rethrows the install failure; a link that cannot be restored must not replace it.
            }
        }
    }

    [ExcludeFromCodeCoverage(Justification = "Install rollback failure recovery")]
    private void TryRestoreCurrent(string? current)
    {
        if (current is not null && Directory.Exists(Path.Join(root, current)))
        {
            _ = BestEffort.Io(() => PointCurrent(Path.Join(root, current)));
        }
    }

    /// <summary>How many commits <paramref name="refName"/> is ahead of <paramref name="sha"/>, or null when git cannot say.</summary>
    /// <param name="repo">The checkout to ask.</param>
    /// <param name="sha">The installed commit.</param>
    /// <param name="refName">The ref to compare with.</param>
    public int? CommitsBehind(string repo, string sha, string refName)
    {
        var ran = Run(["git", "-C", repo, "rev-list", "--count", $"{sha}..{refName}"], null);
        var output = (ran.Out + ran.Err).Trim();
        return ran.Ok && int.TryParse(output, NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : null;
    }

    private string ResolveCommit(string repo, string refName, bool fetch)
    {
        if (fetch && refName.StartsWith("origin/", StringComparison.Ordinal))
        {
            _ = Must(["git", "-C", repo, "fetch", "--quiet", "origin"], null);
        }

        var resolved = Must(["git", "-C", repo, "rev-parse", "--verify", $"{refName}^{{commit}}"], null).Trim();
        if (resolved.Length == 0)
        {
            throw new RuntimeInstallException($"Could not resolve {refName} in {repo}.");
        }

        return resolved;
    }

    private void Extract(string repo, string sha, string destination)
    {
        var archive = Path.Join(root, $".{sha}.{Guid.NewGuid():N}.tar");
        try
        {
            _ = Must(["git", "-C", repo, "archive", "--format=tar", $"--output={archive}", sha], null);
            _ = Directory.CreateDirectory(destination);
            TarFile.ExtractToDirectory(archive, destination, overwriteFiles: true);
        }
        finally
        {
            File.Delete(archive);
        }
    }

    // rig first: publishing only the launcher leaves out rig.deps.json, so rig cannot find its native libraries (SQLite).
    // Scope to the host RID (--use-current-runtime --no-self-contained) so foreign-OS runtimes/* (~580 MB) are omitted,
    // skip build-time analyzers and XML docs (the commit already passed CI analyze), and remove intermediate src/*/bin
    // and obj folders afterwards so they are not duplicated into previous and macOS's launch copy.
    private void Publish(string copy)
    {
        // Paket's restore targets call the paket local tool, which a fresh account has not restored yet.
        if (File.Exists(Path.Join(copy, ".config", "dotnet-tools.json")))
        {
            _ = Must(["dotnet", "tool", "restore"], copy);
        }

        foreach (var project in PublishedProjects)
        {
            _ = Must(PublishCommand(Path.Join(copy, "src", project), PublishedFolder(copy)), copy);
        }

        if (HasSidecar(copy))
        {
            _ = Must(PublishCommand(Path.Join(copy, "src", "Rig.Paket"), PublishedSidecarFolder(copy)), copy);
        }

        CleanBuildArtifacts(copy);
    }

    private static string[] PublishCommand(string projectPath, string outputFolder) =>
    [
        "dotnet", "publish", projectPath,
        "-c", "Release",
        "--use-current-runtime",
        "--no-self-contained",
        "-o", outputFolder,
        "-m:2",
        "-v", "q",
        "-p:RunAnalyzers=false",
        "-p:GenerateDocumentationFile=false",
    ];

    // Intermediate bin/ and obj/ folders created by dotnet publish are unused once rig/ and rig/paket/ are emitted;
    // keep the rest of src/ (web templates, C4 static assets, and Rig.Paket.csproj for HasSidecar).
    private static void CleanBuildArtifacts(string copy)
    {
        TryRemoveTree(Path.Join(copy, "obj"));
        var src = Path.Join(copy, "src");
        if (!Directory.Exists(src))
        {
            return;
        }

        foreach (var project in Directory.EnumerateDirectories(src))
        {
            TryRemoveTree(Path.Join(project, "bin"));
            TryRemoveTree(Path.Join(project, "obj"));
        }
    }

    /// <summary>Whether the revision being installed has the <c>Rig.Paket</c> sidecar; commits before it install without one.</summary>
    private static bool HasSidecar(string copy) => File.Exists(Path.Join(copy, "src", "Rig.Paket", "Rig.Paket.csproj"));

    private List<string> Check(string copy)
    {
        var windows = OperatingSystem.IsWindows();
        List<IReadOnlyList<string>> commands =
        [
            [Published(copy, "rig", windows), "chrome-tabs", "organise", "--help"],
            [Published(copy, "rig", windows), "jobs", "run", "--help"],
            [Published(copy, "rig", windows), "jobs", "install", "--help"],
        ];
        if (HasSidecar(copy))
        {
            // --check parses a one-line dependencies file: it fails unless Paket.Core published with the sidecar.
            commands.Add([PublishedSidecar(copy, windows), "--check"]);
        }

        var plan = Path.Join(copy, "desktop-manager", "workspace-plan.bundle.json");
        // The desktop plan names Windows folders and placeholders, so it only validates on Windows.
        if (windows && File.Exists(plan))
        {
            commands.Add([Published(copy, "rig", windows), "desktop", "workspace", "validate-plan", "--config", plan]);
        }

        var problems = new List<string>();
        foreach (var command in commands)
        {
            var ran = Run(command, copy);
            if (ran.Ok)
            {
                continue;
            }

            var output = (ran.Out + ran.Err).Trim();
            problems.Add($"{string.Join(' ', command.Skip(1))} exited {ran.Code}: {Tail(output, 2000)}");
        }

        return problems;
    }

    // Signing replaces the apphost's ad-hoc signature, so it runs before the checks: what is checked is what runs. Returns why
    // the identity, which exists, did not sign; null when it signed or there is no identity to sign with.
    private string? Sign(string copy, Action<string>? progress)
    {
        if (signing is null)
        {
            return null;
        }

        var executable = Published(copy, "rig", windows: false);
        if (signing.State() != SigningState.Ready)
        {
            progress?.Invoke("Not signed: no trusted local identity, so macOS treats this build as a new program; rerun `rig runtime install` from a terminal to set one up");
            return null;
        }

        var failure = signing.Sign(executable);
        if (failure.Length == 0)
        {
            progress?.Invoke($"Signed rig as {CodeSigning.Identifier}");
            return null;
        }

        progress?.Invoke($"Not signed, left ad-hoc: {failure}");
        return failure;
    }

    // An ad-hoc copy in the launch folder would lose the Accessibility grant the signed one holds, so a signing failure keeps
    // a signed launch folder where it is. Returns the kept folder's sha, or null when the launch folder should be refreshed.
    private string? KeepSignedLaunch(string? signingProblem, Action<string>? progress)
    {
        var launch = LaunchFolder(root);
        if (signingProblem is null || !fixedLaunch || !Directory.Exists(launch) || signing?.Stable(Published(launch, "rig", windows: false)) != true)
        {
            return null;
        }

        var kept = ReadInstalled(launch).Sha is { Length: > 0 } sha ? sha[..Math.Min(sha.Length, ShortShaLength)] : "?";
        progress?.Invoke($"Kept the signed launch folder ({kept}) so its Accessibility grant holds: {launch}");
        return kept;
    }

    // A launch folder built before the identity existed: signing it now is what lets a grant survive the next install.
    private bool Unsigned(string copy) =>
        signing is not null && signing.State() == SigningState.Ready && !signing.Stable(Published(copy, "rig", windows: false));

    // Clones the copy beside the old launch folder and renames it into place, so the path is missing only between two renames.
    // A command already running from the old folder may load later files from the new one; the next tick runs whole.
    private void RefreshLaunch(string copy, Action<string>? progress)
    {
        if (!fixedLaunch)
        {
            return;
        }

        var launch = LaunchFolder(root);
        var staging = launch + ".partial";
        var old = launch + ".old";
        try
        {
            TryRemoveTree(staging);
            CopyDirectory(copy, staging);
            TryRemoveTree(old);
            if (Directory.Exists(launch))
            {
                Directory.Move(launch, old);
            }

            Directory.Move(staging, launch);
            TryRemoveTree(old);
            progress?.Invoke($"Launch folder: {launch}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            progress?.Invoke($"Could not refresh {launch}; launch agents keep the copy they had: {error.Message}");
            RestoreLaunch(launch, old, progress);
        }
    }

    // A failed promotion after the old folder moved aside would leave launch agents nothing to start: put it back.
    private static void RestoreLaunch(string launch, string old, Action<string>? progress)
    {
        if (Directory.Exists(launch) || File.Exists(launch) || !Directory.Exists(old))
        {
            return;
        }

        try
        {
            Directory.Move(old, launch);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            progress?.Invoke($"Could not put {old} back at {launch}, so launch agents cannot start until the next install: {error.Message}");
        }
    }

    private static string Tail(string text, int length) => text.Length <= length ? text : text[^length..];

    private static void WriteInstalled(string copy, InstalledInfo installed)
    {
        ArgumentNullException.ThrowIfNull(installed);
        WriteJson(
            Path.Join(copy, InstalledName),
            new JsonObject
            {
                ["sha"] = installed.Sha,
                ["ref"] = installed.Ref,
                ["repo"] = installed.Repo,
                ["installed_at"] = installed.InstalledAt,
            });
    }

    private List<string> Prune(IEnumerable<string> keep)
    {
        var kept = keep.ToHashSet(StringComparer.Ordinal);
        var removed = new List<string>();
        foreach (var entry in Directory.EnumerateFileSystemEntries(root).OrderBy(Path.GetFileName, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(entry);
            if (kept.Contains(name) || name == LinkName || IsLink(entry) || !Directory.Exists(entry))
            {
                continue;
            }

            if (!File.Exists(Path.Join(entry, InstalledName)) && !name.EndsWith(".partial", StringComparison.Ordinal))
            {
                continue;
            }

            TryRemoveTree(entry);
            if (!Path.Exists(entry))
            {
                removed.Add(name);
            }
        }

        return removed;
    }

    [ExcludeFromCodeCoverage(Justification = "Windows directory copy fallback; tested in Windows CI")]
    internal static bool HandleWindowsCopyFallback(RuntimeInstallException ex, string link, string copy, string? old)
    {
        _ = ex;
        if (OperatingSystem.IsWindows() && old is null && Directory.Exists(copy))
        {
            FallbackWindowsDirectoryCopy(link, copy);
            return true;
        }

        return false;
    }

    [ExcludeFromCodeCoverage(Justification = "Platform-specific directory link creation")]
    private void MakeLink(string link, string target)
    {
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateSymbolicLink(link, target);
                return;
            }

            MakeWindowsJunction(link, target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new RuntimeInstallException($"could not link {link} to {target}: {error.Message}", error);
        }
    }

    [ExcludeFromCodeCoverage(Justification = "Windows junction fallback")]
    private void MakeWindowsJunction(string link, string target)
    {
        var ran = Run(["cmd", "/c", "mklink", "/J", link, target], null);
        if (!ran.Ok)
        {
            throw new RuntimeInstallException($"mklink /J {link} failed: {(ran.Err + ran.Out).Trim()}");
        }
    }

    [ExcludeFromCodeCoverage(Justification = "Windows junction fallback")]
    private static void FallbackWindowsDirectoryCopy(string link, string copy)
    {
        var tempDir = link + ".tmpdir." + Guid.NewGuid().ToString("N");
        try
        {
            CopyDirectory(copy, tempDir);
            if (Directory.Exists(link)) { RemoveTree(link); }
            Directory.Move(tempDir, link);
        }
        catch
        {
            if (Directory.Exists(tempDir)) { TryRemoveTree(tempDir); }
            throw;
        }
    }

    internal static string LinkTarget(string link)
    {
        var target = new DirectoryInfo(link).LinkTarget;
        if (string.IsNullOrEmpty(target))
        {
            throw new RuntimeInstallException($"{link} is not a link");
        }

        return Path.IsPathRooted(target) ? target : Path.GetFullPath(Path.Join(Path.GetDirectoryName(link), target));
    }

    internal static bool IsLink(string path)
    {
        return FileGuard.Try(() => new FileInfo(path).LinkTarget is not null || new DirectoryInfo(path).LinkTarget is not null, false);
    }

    [ExcludeFromCodeCoverage(Justification = "Defensive link removal fallback")]
    internal static void RemoveLink(string link)
    {
        try
        {
            if (Directory.Exists(link))
            {
                Directory.Delete(link);
            }
            else
            {
                File.Delete(link);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(link); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            try { Directory.Delete(link); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    // File.Copy clones on APFS, so a copy of a runtime copy costs almost no disk on macOS.
    internal static void CopyDirectory(string source, string destination)
    {
        _ = Directory.CreateDirectory(destination);
        foreach (var folder in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            _ = Directory.CreateDirectory(Path.Join(destination, Path.GetRelativePath(source, folder)));
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Join(destination, Path.GetRelativePath(source, file)), overwrite: true);
        }
    }

    [ExcludeFromCodeCoverage(Justification = "Defensive tree removal fallback")]
    internal static void TryRemoveTree(string path)
    {
        try
        {
            RemoveTree(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The copy stays for a later install.
        }
    }

    internal static void RemoveTree(string path)
    {
        if (!Path.Exists(path) && !IsLink(path))
        {
            return;
        }

        if (IsLink(path))
        {
            RemoveLink(path);
            return;
        }

        if (Directory.Exists(path))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(path))
            {
                RemoveTree(entry);
            }

            Directory.Delete(path);
        }
        else if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static void WriteJson(string path, JsonObject json)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, json.ToJsonString(JsonOutputOptions.IndentedUnicode) + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temporary, path, overwrite: true);
    }

    private static string? Text(JsonObject parent, string name) =>
        JsonShape.Field(parent, name) is { } node
            ? JsonShape.AsText(node) ?? throw new InvalidDataException($"Field '{name}' must be a string or null.")
            : null;

    private string Must(IReadOnlyList<string> command, string? workingDirectory)
    {
        var ran = Run(command, workingDirectory);
        var output = (ran.Out + ran.Err).Trim();
        return ran.Ok ? output : throw new RuntimeInstallException($"{string.Join(' ', command)} failed ({ran.Code}): {output}");
    }

    private Ran Run(IReadOnlyList<string> command, string? workingDirectory) =>
        proc.Run(new ProcRequest(command)
        {
            WorkingDirectory = workingDirectory,
            Timeout = command[0] is "dotnet" ? BuildTimeout : CommandTimeout,
            Environment = NoPrompt,
        });
}
