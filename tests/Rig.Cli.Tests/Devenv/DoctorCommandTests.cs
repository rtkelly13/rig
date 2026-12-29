using System.CommandLine;
using Rig.Cli.Devenv;
using Rig.Core.Devenv;
using Rig.Core.Storage;
using Rig.Core.Tests;
using Rig.Core.Tests.Fakes;

namespace Rig.Cli.Tests.Devenv;

/// <summary>
/// <c>rig doctor</c>, over a root of recording stand-ins for the <c>--check</c> lines it runs, a fake process runner
/// and a temp home. Ported from <c>tests/devenv/test_doctor.py</c>.
/// </summary>
public sealed class DoctorCommandTests : IDisposable
{
    private static readonly string[] Stubbed = ["tools", "terminal", "git", "gh", "fonts", "claude", "agents"];

    private readonly TempDir _home = new();
    private readonly List<string> _ran = [];
    private readonly Dictionary<string, int> _exits = new(StringComparer.Ordinal);
    private readonly FakeProc _proc = new();

    public void Dispose() => _home.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Command Recorder(string name)
    {
        var command = new Command(name) { TreatUnmatchedTokensAsErrors = false };
        command.SetAction(parsed =>
        {
            _ran.Add(string.Join(' ', parsed.Tokens.Skip(1).Select(token => token.Value)));
            return _exits.GetValueOrDefault(name);
        });
        return command;
    }

    private async Task<(int Code, string Out)> RunAsync(bool windows = false, Func<string, string?>? find = null, string? workingDirectory = null, bool role = true, string? roleDb = null, Func<string, string>? readFile = null)
    {
        if (role)
        {
            Directory.CreateDirectory(Path.Join(_home.Path, ".workspace"));
            await File.WriteAllTextAsync(Path.Join(_home.Path, ".workspace", "config.json"), """{"role":"personal"}""", Token);
        }

        using var output = new StringWriter();
        var host = new DevenvHost(_home.Path, "/none.json", windows, "/rig", Path.Join(_home.Path, "code"), "/bin/zsh", find ?? (_ => null), WorkingDirectory: workingDirectory ?? _home.Path, RoleDb: roleDb, ReadFile: readFile);
        var devenv = new Command("devenv");
        foreach (var name in Stubbed)
        {
            devenv.Subcommands.Add(Recorder(name));
        }

        var root = new RootCommand { devenv, new DoctorCommand(host, _proc, TimeProvider.System, output).Build() };
        var code = await root.Parse(["doctor"]).InvokeAsync(new InvocationConfiguration { Output = output, Error = output }, Token);
        return (code, output.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task A_healthy_machine_runs_each_check_and_exits_0()
    {
        var (code, output) = await RunAsync();

        Assert.Equal(0, code);
        Assert.Equal(["tools --check", "git --check", "gh --check", "fonts --check", "claude --check", "agents"], _ran);
        Assert.Contains("=== Development Environment Doctor (linux) ===", output, StringComparison.Ordinal);
        Assert.Contains("Machine role         ✓ personal", output, StringComparison.Ordinal);
        Assert.Contains("Repository Folder    - Local/non-GitHub   No remote origin URL configured or not a git repository", output, StringComparison.Ordinal);
        Assert.Contains("Claude Code Settings - Not seeded", output, StringComparison.Ordinal);
        Assert.EndsWith("✓ All required development components are healthy!\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Required_checks_that_fail_are_counted_and_informational_ones_are_not()
    {
        foreach (var name in new[] { "tools", "terminal", "git", "gh", "claude", "fonts", "agents" })
        {
            _exits[name] = 1;
        }

        var (code, output) = await RunAsync(windows: true);

        Assert.Equal(1, code);
        Assert.Contains("terminal --check", _ran);
        Assert.Contains("Run 'rig devenv gh' to install it.", output, StringComparison.Ordinal);
        Assert.Contains("Run 'rig devenv claude' to install the session-ledger hook.", output, StringComparison.Ordinal);
        Assert.EndsWith("! Found 5 missing required component(s). Run 'rig devenv setup' to resolve.\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_toolchain_reports_each_version_and_what_is_missing()
    {
        _ = _proc.Answer(new(0, ".NET SDK 10.0.100\nmore\n", string.Empty), "dotnet", "--version");
        _ = Directory.CreateDirectory(Path.Join(_home.Path, ".claude"));
        await File.WriteAllTextAsync(Path.Join(_home.Path, ".claude", "settings.json"), "{}", Token);

        var (code, output) = await RunAsync(find: program => program == "dotnet" ? "/usr/bin/dotnet" : null);

        Assert.Equal(0, code);
        Assert.Contains("  .NET SDK             ✓ .NET SDK 10.0.100 (/usr/bin/dotnet)\n", output, StringComparison.Ordinal);
        Assert.Contains("  uv (Python tools)    ✗ Missing\n", output, StringComparison.Ordinal);
        Assert.Contains("Claude Code Settings ✓ Configured", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rig", "rig", 0, "✓ Canonical   rig (matches upstream rtkelly13/rig)")]
    [InlineData("shared-utilities", "shared-utilities", 1, "! Renamed upstream   folder 'shared-utilities' -> canonical 'rig'")]
    [InlineData("tripletail", "rig", 1, "! Mismatch   folder 'tripletail' != upstream 'rig'")]
    [InlineData("rig", "shared-utilities", 1, "! Remote outdated   remote 'shared-utilities' -> canonical 'rig'")]
    public async Task The_repository_folder_is_checked_against_its_github_name(string folder, string remote, int code, string row)
    {
        var clone = _home.Folder(folder);
        _ = _proc
            .Answer(new(0, ".git\n", string.Empty), "git", "rev-parse", "--git-common-dir")
            .Answer(new(0, $"git@github.com:rtkelly13/{remote}.git\n", string.Empty), "git", "config", "--get", "remote.origin.url")
            .Answer(new(0, """{"data": {"r0": {"name": "rig", "nameWithOwner": "rtkelly13/rig", "isArchived": false, "url": ""}}}""", string.Empty), "gh", "api");

        var (exit, output) = await RunAsync(workingDirectory: clone);

        Assert.Equal(code, exit);
        Assert.Contains($"Repository Folder    {row}\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_repository_github_cannot_resolve_is_reported_but_not_counted()
    {
        _ = _proc
            .Answer(new(0, ".git\n", string.Empty), "git", "rev-parse")
            .Answer(new(0, "https://github.com/rtkelly13/gone\n", string.Empty), "git", "config")
            .Answer(new(1, string.Empty, "Could not resolve"), "gh", "api");

        var (code, output) = await RunAsync();

        Assert.Equal(0, code);
        Assert.Contains("- Unresolved   Could not resolve repository 'rtkelly13/gone' on GitHub", output, StringComparison.Ordinal);
        Assert.Contains(_proc.Requests, request => request.Argv.Take(2).SequenceEqual(["gh", "api"]));
        Assert.DoesNotContain(_proc.Requests, request => request.Argv[0] == "uv" || request.Argv[0] == "dotnet");
    }

    [Fact]
    public async Task A_machine_that_has_not_named_its_role_is_counted()
    {
        var (code, output) = await RunAsync(role: false);

        Assert.Equal(1, code);
        Assert.Contains("Machine role         - unset", output, StringComparison.Ordinal);
        Assert.Contains(Path.Join(_home.Path, ".rig", "machine.json"), output, StringComparison.Ordinal);
        Assert.EndsWith("! Found 1 missing required component(s). Run 'rig devenv setup' to resolve.\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_role_in_the_machine_file_is_the_one_doctor_prints()
    {
        Directory.CreateDirectory(Path.Join(_home.Path, ".rig"));
        await File.WriteAllTextAsync(Path.Join(_home.Path, ".rig", "machine.json"), """{"schema":"rig.machine/1","role":"personal"}""", Token);

        var (code, output) = await RunAsync(role: false);

        Assert.Equal(0, code);
        Assert.Contains("Machine role         ✓ personal", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Out_of_sync_and_missing_agent_context_files_fail_doctor_with_fix_commands()
    {
        await File.WriteAllTextAsync(_home.File(".gemini/GEMINI.md"), $"{RigGlobalContext.Begin}\nold block\n{RigGlobalContext.End}\n", Token);
        await File.WriteAllTextAsync(_home.File(".config/opencode/AGENTS.md"), "# User OpenCode notes\n", Token);
        await File.WriteAllTextAsync(_home.File("code/personal/AGENTS.md"), $"{EstateRules.Begin}\nstale estate\n{EstateRules.End}\n", Token);

        static string? Find(string program) => program is "grok" or "codex" ? $"/usr/local/bin/{program}" : null;

        var (code, output) = await RunAsync(find: Find);

        Assert.Equal(1, code);
        Assert.Contains("Claude/Grok Context  ! Missing", output, StringComparison.Ordinal);
        Assert.Contains("Run 'rig devenv claude' to sync.", output, StringComparison.Ordinal);
        Assert.Contains("AGY Context          ! Out of sync", output, StringComparison.Ordinal);
        Assert.Contains("Run 'rig devenv agy' to sync.", output, StringComparison.Ordinal);
        Assert.Contains("Codex Context        ! Missing", output, StringComparison.Ordinal);
        Assert.Contains("Run 'rig devenv codex' to sync.", output, StringComparison.Ordinal);
        Assert.Contains("OpenCode Context     ! Out of sync", output, StringComparison.Ordinal);
        Assert.Contains("Run 'rig devenv opencode' to sync.", output, StringComparison.Ordinal);
        Assert.Contains("Estate Rules         ! Out of sync", output, StringComparison.Ordinal);
        Assert.Contains("Run 'rig devenv estate-rules' to sync.", output, StringComparison.Ordinal);
        Assert.EndsWith("! Found 5 missing required component(s). Run 'rig devenv setup' to resolve.\n", output, StringComparison.Ordinal);

        await File.WriteAllTextAsync(_home.File(".claude/rules/rig.md"), ClaudeRules.Merge(null, MachineRole.Personal).Content, Token);
        await File.WriteAllTextAsync(AgyRules.FilePath(_home.Path), AgyRules.Merge(null, MachineRole.Personal).Content, Token);
        await File.WriteAllTextAsync(_home.File(".codex/AGENTS.md"), RigGlobalContext.Merge(null, RigGlobalContext.HeaderFor("rig devenv codex"), MachineRole.Personal).Content, Token);
        await File.WriteAllTextAsync(_home.File(".config/opencode/AGENTS.md"), RigGlobalContext.Merge("# User OpenCode notes\n", RigGlobalContext.HeaderFor("rig devenv opencode"), MachineRole.Personal).Content, Token);
        await File.WriteAllTextAsync(Path.Join(_home.Path, "code", "personal", "AGENTS.md"), EstateRules.Merge(null, MachineRole.Personal).Content, Token);

        var (afterCode, afterOut) = await RunAsync(find: Find);

        Assert.Equal(0, afterCode);
        Assert.Contains("Claude/Grok Context  ✓ Up to date", afterOut, StringComparison.Ordinal);
        Assert.Contains("AGY Context          ✓ Up to date", afterOut, StringComparison.Ordinal);
        Assert.Contains("Codex Context        ✓ Up to date", afterOut, StringComparison.Ordinal);
        Assert.Contains("OpenCode Context     ✓ Up to date", afterOut, StringComparison.Ordinal);
        Assert.Contains("Estate Rules         ✓ Up to date", afterOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Role_drift_against_rig_db_is_reported_out_of_sync_until_resynced()
    {
        var dbPath = _home.File("app-data/rig.db");
        LocalMachine.SetRole(dbPath, MachineRole.Personal, TimeProvider.System);

        // Files rendered before the machine role was set (MachineRole.Unset) lack the personal GitHub identity line.
        await File.WriteAllTextAsync(_home.File(".claude/rules/rig.md"), ClaudeRules.Merge(null, MachineRole.Unset).Content, Token);
        await File.WriteAllTextAsync(_home.File(".gemini/GEMINI.md"), AgyRules.Merge(null, MachineRole.Unset).Content, Token);
        await File.WriteAllTextAsync(_home.File(".codex/AGENTS.md"), RigGlobalContext.Merge(null, RigGlobalContext.HeaderFor("rig devenv codex"), MachineRole.Unset).Content, Token);
        await File.WriteAllTextAsync(_home.File(".config/opencode/AGENTS.md"), RigGlobalContext.Merge(null, RigGlobalContext.HeaderFor("rig devenv opencode"), MachineRole.Unset).Content, Token);
        await File.WriteAllTextAsync(_home.File("code/personal/AGENTS.md"), EstateRules.Merge(null, MachineRole.Unset).Content, Token);

        var (code, output) = await RunAsync(role: false, roleDb: dbPath);

        Assert.Equal(1, code);
        Assert.Contains("Machine role         ✓ personal", output, StringComparison.Ordinal);
        Assert.Contains("Claude/Grok Context  ! Out of sync", output, StringComparison.Ordinal);
        Assert.Contains("AGY Context          ! Out of sync", output, StringComparison.Ordinal);
        Assert.Contains("Codex Context        ! Out of sync", output, StringComparison.Ordinal);
        Assert.Contains("OpenCode Context     ! Out of sync", output, StringComparison.Ordinal);
        Assert.Contains("Estate Rules         ! Out of sync", output, StringComparison.Ordinal);

        await File.WriteAllTextAsync(_home.File(".claude/rules/rig.md"), ClaudeRules.Merge(null, MachineRole.Personal).Content, Token);
        await File.WriteAllTextAsync(_home.File(".gemini/GEMINI.md"), AgyRules.Merge(null, MachineRole.Personal).Content, Token);
        await File.WriteAllTextAsync(_home.File(".codex/AGENTS.md"), RigGlobalContext.Merge(null, RigGlobalContext.HeaderFor("rig devenv codex"), MachineRole.Personal).Content, Token);
        await File.WriteAllTextAsync(_home.File(".config/opencode/AGENTS.md"), RigGlobalContext.Merge(null, RigGlobalContext.HeaderFor("rig devenv opencode"), MachineRole.Personal).Content, Token);
        await File.WriteAllTextAsync(_home.File("code/personal/AGENTS.md"), EstateRules.Merge(null, MachineRole.Personal).Content, Token);

        var (afterCode, afterOut) = await RunAsync(role: false, roleDb: dbPath);

        Assert.Equal(0, afterCode);
        Assert.Contains("Claude/Grok Context  ✓ Up to date", afterOut, StringComparison.Ordinal);
        Assert.Contains("AGY Context          ✓ Up to date", afterOut, StringComparison.Ordinal);
        Assert.Contains("Codex Context        ✓ Up to date", afterOut, StringComparison.Ordinal);
        Assert.Contains("OpenCode Context     ✓ Up to date", afterOut, StringComparison.Ordinal);
        Assert.Contains("Estate Rules         ✓ Up to date", afterOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unreadable_context_files_are_counted_without_aborting_remaining_doctor_checks()
    {
        var agyPath = _home.File(".gemini/GEMINI.md");
        var claudePath = _home.File(".claude/rules/rig.md");
        var estatePath = _home.File("code/personal/AGENTS.md");
        await File.WriteAllTextAsync(agyPath, AgyRules.Merge(null, MachineRole.Personal).Content, Token);
        await File.WriteAllTextAsync(claudePath, ClaudeRules.Merge(null, MachineRole.Personal).Content, Token);
        await File.WriteAllTextAsync(estatePath, EstateRules.Merge(null, MachineRole.Personal).Content, Token);

        string Reader(string path) =>
            path == agyPath ? throw new IOException("disk read error") :
            path == estatePath ? throw new UnauthorizedAccessException("access denied") :
            File.ReadAllText(path);

        var (code, output) = await RunAsync(readFile: Reader);

        Assert.Equal(1, code);
        Assert.Contains("Claude/Grok Context  ✓ Up to date", output, StringComparison.Ordinal);
        Assert.Contains($"AGY Context          ✗ Unreadable ({agyPath}): disk read error", output, StringComparison.Ordinal);
        Assert.Contains($"Estate Rules         ✗ Unreadable ({estatePath}): access denied", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Run 'rig devenv agy' to sync.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Run 'rig devenv estate-rules' to sync.", output, StringComparison.Ordinal);
        Assert.Contains("agents", _ran);
        Assert.EndsWith("! Found 2 missing required component(s). Run 'rig devenv setup' to resolve.\n", output, StringComparison.Ordinal);
    }
}
