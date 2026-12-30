using Rig.Core.Storage;

namespace Rig.Core.Devenv;

/// <summary>What writing a marker-managed rules file would do.</summary>
public enum ManagedRulesAction
{
    /// <summary>There was no file yet; one was created.</summary>
    Created,

    /// <summary>The managed block was added or refreshed.</summary>
    Updated,

    /// <summary>The managed block is already current.</summary>
    Unchanged,
}

/// <summary>The content to write, and what writing it would do.</summary>
/// <param name="Content">The whole file content.</param>
/// <param name="Action">Whether it is new, changed, or the same.</param>
public sealed record ManagedRulesMerge(string Content, ManagedRulesAction Action);

/// <summary>Sync status of one managed agent context or estate-rules file.</summary>
public enum ContextSyncState
{
    /// <summary>The file exists and its managed block matches the current template for the machine role.</summary>
    UpToDate,

    /// <summary>The file exists, but the managed block is stale, missing markers, or rendered for another role.</summary>
    OutOfSync,

    /// <summary>The assistant or estate folder is present, but the managed file has not been created yet.</summary>
    Missing,

    /// <summary>Neither the assistant binary nor its managed file (or estate folder) is present on this machine.</summary>
    NotInstalled,

    /// <summary>The file exists, but could not be read due to an I/O or permission error.</summary>
    ReadError,
}

/// <summary>Result of checking one agent context or estate-rules file against the current managed block.</summary>
/// <param name="Label">Human-readable row label (for example <c>AGY Context</c>).</param>
/// <param name="Path">Resolved file path checked.</param>
/// <param name="State">Whether the file is up to date, out of sync, missing, not installed, or unreadable.</param>
/// <param name="FixCommand">Exact <c>rig devenv</c> command that brings this file back into sync.</param>
/// <param name="Error">Error detail when <paramref name="State"/> is <see cref="ContextSyncState.ReadError"/>; otherwise null.</param>
public sealed record ContextSyncCheck(string Label, string Path, ContextSyncState State, string FixCommand, string? Error = null);

/// <summary>
/// Canonical definitions and merging logic for global rig context injected across agent harnesses.
/// Uses deterministic HTML comment markers so multiple external tools and human editors can interact
/// with context files in parallel without clobbering each other.
/// </summary>
public static class RigGlobalContext
{
    /// <summary>Opens the managed block.</summary>
    public const string Begin = "<!-- rig:global-context:begin -->";

    /// <summary>Closes the managed block.</summary>
    public const string End = "<!-- rig:global-context:end -->";

    /// <summary>The global rig availability context injected across agent harnesses.</summary>
    public const string ManagedBlock = """
        ### Rig Global Tooling
        `rig` CLI is installed globally on PATH across developer machines for estate and PR workflows:
        - **Landing a PR**: `rig gh pr land <PR> --repo owner/name` (or the PR URL in place of `<PR>`) queues squash auto-merge and waits until landed; it never guesses the repo. Never poll `gh pr view` or `gh pr checks --watch`.
        - **Waiting on a PR**: `rig gh pr wait <PR>` waits for an already queued PR with backoff and settle time; detects review threads, merge queue stalls, failed checks.
        - **Review Threads**: `rig gh threads list <PR>` and `rig gh threads resolve <PR> <THREAD_ID> --sha <SHA>` to inspect and resolve review threads truthfully.
        - **Estate & Status**: `rig status` (health overview across estate repos), `rig estate orca-worktrees` (clean finished worktrees).
        - **Discovery**: `rig help` or `rig <group> --help` for on-demand details (adheres to progressive disclosure).
        """;

    /// <summary>
    /// Why a factory machine does not use the <c>gh</c> login, and that it is the machine that runs the bot fleet.
    /// Appended when this machine's role is <see cref="MachineRole.Factory"/>.
    /// </summary>
    public const string FactoryGitHub =
        "This machine is the software factory and it manages the bot fleet. Bots run here and not on a personal machine. "
        + "A bare `gh` command uses the human login stored in `gh auth`, so it acts as a person. "
        + "GitHub calls go through `rig factory gh --account <login> -- …`. The installation token is for that one process, "
        + "is reused while more than five minutes remain, is never printed, and is never written into `gh auth`.";

    /// <summary>
    /// Why a personal machine does not run the fleet. Appended when this machine's role is <see cref="MachineRole.Personal"/>.
    /// An unset role gets neither sentence.
    /// </summary>
    public const string PersonalGitHub =
        "This machine is personal. It does not run or sync the bot fleet, and GitHub stays on the login in `gh auth`.";

    /// <summary>The harness block. Factory and personal machines each get their sentence. An unset role gets <see cref="ManagedBlock"/> alone.</summary>
    public static string Block(MachineRole role) =>
        role switch
        {
            MachineRole.Factory => ManagedBlock.TrimEnd('\n') + "\n- **GitHub identity**: " + FactoryGitHub + "\n",
            MachineRole.Personal => ManagedBlock.TrimEnd('\n') + "\n- **GitHub identity**: " + PersonalGitHub + "\n",
            _ => ManagedBlock,
        };

    /// <summary>
    /// Codex's global instructions under <paramref name="home"/>: <c>~/.codex/AGENTS.md</c>, which Codex loads before
    /// any project <c>AGENTS.md</c> (an <c>AGENTS.override.md</c> beside it would replace it).
    /// </summary>
    public static string CodexPath(string home) => Path.Join(home, ".codex", "AGENTS.md");

    /// <summary>OpenCode's global rules under <paramref name="home"/>: <c>~/.config/opencode/AGENTS.md</c>.</summary>
    public static string OpencodePath(string home) => Path.Join(home, ".config", "opencode", "AGENTS.md");

    /// <summary>The header a new global instructions file starts with, naming the command that manages it.</summary>
    public static string HeaderFor(string command) => $"""
        # Rig Global Rules

        Managed by `{command}`.
        Edit outside the markers — content there is preserved across runs.
        """;

    /// <summary>The managed block for <paramref name="role"/>, marker-wrapped with a trailing newline.</summary>
    public static string Render(MachineRole role = MachineRole.Unset) =>
        $"{Begin}\n{Block(role).ReplaceLineEndings("\n").TrimEnd('\n')}\n{End}\n";

    /// <summary>
    /// Splices the managed block for <paramref name="role"/> into <paramref name="existing"/>, or starts a new file when null
    /// with optional <paramref name="header"/>. Preserves everything outside the markers.
    /// </summary>
    public static ManagedRulesMerge Merge(string? existing, string? header = null, MachineRole role = MachineRole.Unset)
    {
        var block = Render(role);
        if (existing is null)
        {
            var content = string.IsNullOrWhiteSpace(header)
                ? block
                : $"{header.TrimEnd('\n')}\n\n{block}";
            return new ManagedRulesMerge(content, ManagedRulesAction.Created);
        }

        var begin = existing.IndexOf(Begin, StringComparison.Ordinal);
        var end = begin >= 0 ? existing.IndexOf(End, begin + Begin.Length, StringComparison.Ordinal) : -1;
        string merged;
        if (begin >= 0 && end >= 0)
        {
            var tail = existing[(end + End.Length)..].TrimStart('\n');
            merged = existing[..begin] + block + (string.IsNullOrWhiteSpace(tail) ? string.Empty : $"\n{tail}");
        }
        else
        {
            merged = existing.TrimEnd('\n') + $"\n\n{block}";
        }

        return new ManagedRulesMerge(merged, merged == existing ? ManagedRulesAction.Unchanged : ManagedRulesAction.Updated);
    }

    private static readonly string[] ClaudeBinaries = ["claude", "grok"];
    private static readonly string[] AgyBinaries = ["agy"];
    private static readonly string[] CodexBinaries = ["codex"];
    private static readonly string[] OpencodeBinaries = ["opencode"];

    /// <summary>
    /// Checks every known AI assistant global context file and optional estate <c>AGENTS.md</c> for drift against the
    /// current managed blocks for <paramref name="role"/> without writing anything.
    /// </summary>
    /// <param name="home">The home folder containing assistant config directories.</param>
    /// <param name="findProgram">Finds an assistant executable on PATH, or returns null when absent.</param>
    /// <param name="personalRoot">Optional estate <c>personal/</c> folder containing <c>AGENTS.md</c>.</param>
    /// <param name="role">Effective machine role used to render the expected managed block.</param>
    /// <param name="readFile">Reads a file's text (defaults to <see cref="File.ReadAllText(string)"/>).</param>
    public static IReadOnlyList<ContextSyncCheck> CheckTargets(
        string home,
        Func<string, string?> findProgram,
        string? personalRoot = null,
        MachineRole role = MachineRole.Unset,
        Func<string, string>? readFile = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(home);
        ArgumentNullException.ThrowIfNull(findProgram);
        var reader = readFile ?? File.ReadAllText;

        var checks = new List<ContextSyncCheck>
        {
            CheckGlobalFile("Claude/Grok Context", ClaudeRules.FilePath(home), ClaudeRules.Header, ClaudeBinaries, "rig devenv claude", findProgram, role, reader),
            CheckGlobalFile("AGY Context", AgyRules.FilePath(home), header: null, AgyBinaries, "rig devenv agy", findProgram, role, reader),
            CheckGlobalFile("Codex Context", CodexPath(home), HeaderFor("rig devenv codex"), CodexBinaries, "rig devenv codex", findProgram, role, reader),
            CheckGlobalFile("OpenCode Context", OpencodePath(home), HeaderFor("rig devenv opencode"), OpencodeBinaries, "rig devenv opencode", findProgram, role, reader),
        };

        if (!string.IsNullOrWhiteSpace(personalRoot))
        {
            checks.Add(CheckEstateRules(personalRoot, role, reader));
        }

        return checks;
    }

    private static ContextSyncCheck CheckEstateRules(string personalRoot, MachineRole role, Func<string, string> readFile)
    {
        var estatePath = Path.Join(personalRoot, "AGENTS.md");
        if (!File.Exists(estatePath))
        {
            var missingState = Directory.Exists(personalRoot) ? ContextSyncState.Missing : ContextSyncState.NotInstalled;
            return new ContextSyncCheck("Estate Rules", estatePath, missingState, "rig devenv estate-rules");
        }

        var (content, readError) = TryReadLf(estatePath, readFile);
        if (content is null)
        {
            return new ContextSyncCheck("Estate Rules", estatePath, ContextSyncState.ReadError, "rig devenv estate-rules", readError);
        }

        var state = EstateRules.Merge(content, role).Action == EstateRulesAction.Unchanged
            ? ContextSyncState.UpToDate
            : ContextSyncState.OutOfSync;
        return new ContextSyncCheck("Estate Rules", estatePath, state, "rig devenv estate-rules");
    }

    private static ContextSyncCheck CheckGlobalFile(
        string label,
        string path,
        string? header,
        string[] binaries,
        string fixCommand,
        Func<string, string?> findProgram,
        MachineRole role,
        Func<string, string> readFile)
    {
        if (File.Exists(path))
        {
            var (content, readError) = TryReadLf(path, readFile);
            if (content is null)
            {
                return new ContextSyncCheck(label, path, ContextSyncState.ReadError, fixCommand, readError);
            }

            var state = Merge(content, header, role).Action == ManagedRulesAction.Unchanged
                ? ContextSyncState.UpToDate
                : ContextSyncState.OutOfSync;
            return new ContextSyncCheck(label, path, state, fixCommand);
        }

        var installed = Array.Exists(binaries, binary => findProgram(binary) is not null);
        return new ContextSyncCheck(label, path, installed ? ContextSyncState.Missing : ContextSyncState.NotInstalled, fixCommand);
    }

    private static (string? Content, string? Error) TryReadLf(string path, Func<string, string> readFile)
    {
        try
        {
            return (readFile(path).ReplaceLineEndings("\n"), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, ex.Message);
        }
    }

    /// <summary>
    /// Writes <paramref name="content"/> to <paramref name="path"/> through a staging file so a failed write never
    /// truncates or partially writes the target. A symlinked file (e.g. dotfiles) is written through to its target.
    /// </summary>
    public static void Write(string path, string content, bool windows)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(content);
        var full = Path.GetFullPath(path);
        if (new FileInfo(full).LinkTarget is not null)
        {
            full = File.ResolveLinkTarget(full, returnFinalTarget: true)!.FullName;
        }

        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir))
        {
            _ = Directory.CreateDirectory(dir);
        }

        var staging = $"{full}.{Environment.ProcessId}.tmp";
        try
        {
            var text = windows ? content.ReplaceLineEndings("\r\n") : content.ReplaceLineEndings("\n");
            File.WriteAllText(staging, text);
            File.Move(staging, full, overwrite: true);
        }
        catch
        {
            if (File.Exists(staging))
            {
                try
                {
                    File.Delete(staging);
                }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                {
                    // Best-effort cleanup of staging file
                }
            }

            throw;
        }
    }
}
