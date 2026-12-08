using System.Text.Json;
using Rig.CommandOwnership;
using Rig.Core.CommandSurface;
using Rig.Core.Processes;
using Rig.Core.Tests;
using Rig.Core.Tests.Fakes;
using OwnershipRules = Rig.Core.CommandSurface.CommandOwnership;

namespace Rig.CommandOwnership.Tests;

public sealed class DiscoveryTests
{
    [Fact]
    public void New_executable_projects_mains_and_file_apps_are_discovered_and_refused()
    {
        using var temp = new TempDir();
        File.WriteAllText(temp.File("src/New/New.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup></Project>");
        File.WriteAllText(temp.File("src/New/Entry.cs"), "class Entry { static int Main(string[] args) => 0; }");
        File.WriteAllText(temp.File("scripts/new.cs"), "#:property PublishAot=false\nSystem.Console.WriteLine(1);");
        var rows = Discovery.Sources(temp.Path, ["src/New/New.csproj", "src/New/Entry.cs", "scripts/new.cs"]).ToArray();
        Assert.Equal(3, rows.Length);
        var errors = OwnershipRules.Check(rows.Select(r => r.Id).ToArray(), new OwnershipLedger([], [], [], []));
        Assert.Equal(3, errors.Length);
        Assert.All(errors, error => Assert.StartsWith("Unregistered executable surface", error, StringComparison.Ordinal));
    }

    [Fact]
    public void Unmounted_csharp_roots_and_node_executables_are_not_silently_ignored()
    {
        using var temp = new TempDir();
        File.WriteAllText(temp.File("src/Extra.cs"), "using Root = System.CommandLine.RootCommand; class Extra { object Build() => new System.CommandLine.RootCommand(); Root Implicit() => new(); Root Field = new(); }");
        File.WriteAllText(temp.File("package.json"), """{"bin":{"extra":"cli.js"},"scripts":{"run":"node cli.js"}}""");
        File.WriteAllText(temp.File("tools/package.json"), """{"bin":"extra.js"}""");
        File.WriteAllText(temp.File("run.cmd"), "@echo hello");
        var rows = Discovery.Sources(temp.Path, ["src/Extra.cs", "package.json", "tools/package.json", "run.cmd", "tests/ignored.cs"]).ToArray();
        Assert.Contains(rows, r => r.Id == "command-root:src/Extra.cs:Build");
        Assert.Contains(rows, r => r.Id == "command-root:src/Extra.cs:Implicit");
        Assert.Contains(rows, r => r.Id == "command-root:src/Extra.cs:top-level");
        Assert.Contains(rows, r => r.Id == "node:package.json:bin:extra=cli.js");
        Assert.Contains(rows, r => r.Id == "node:package.json:scripts:run=node cli.js");
        Assert.Contains(rows, r => r.Id == "node:tools/package.json:bin=extra.js");
        Assert.Contains(rows, r => r.Id.StartsWith("launcher:run.cmd:", StringComparison.Ordinal));
    }

    [Fact]
    public void Unsupported_declarations_and_failed_runtime_exports_fail_closed()
    {
        using var temp = new TempDir();
        File.WriteAllText(temp.File("package.json"), """{"bin":["ambiguous"]}""");
        Assert.Throws<InvalidOperationException>(() => Discovery.Sources(temp.Path, ["package.json"]).ToArray());
        Assert.Throws<InvalidOperationException>(() => Discovery.Capture(new FakeProc(), temp.Path, "unsupported"));
        var proc = new FakeProc().Answer(new Ran(0, "[]", ""), "export");
        Assert.Equal("[]", Discovery.Capture(proc, temp.Path, "export"));
        Assert.Empty(Discovery.Decode<string[]>("[]"));
        Assert.Throws<InvalidOperationException>(() => Discovery.Decode<string[]>("null"));
    }

    [Fact]
    public void Runtime_aliases_resolve_to_their_csharp_owner()
    {
        var command = new Discovery.CsCommand("chrome-tabs traces", true, ["reports"]);
        var tree = new Discovery.CsTree([command], []);
        var rows = Discovery.Commands(new Dictionary<string, Discovery.CsTree> { ["macos"] = tree, ["windows"] = tree }).ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Empty(OwnershipRules.Check(rows.Select(r => r.Id).ToArray(), new OwnershipLedger(rows, [], [], [])));
    }

    [Fact]
    public void Every_job_is_a_surface()
    {
        var tree = new Discovery.CsTree([], ["job=rig triage verify"]);
        var rows = Discovery.Commands(new Dictionary<string, Discovery.CsTree> { ["linux"] = tree }).ToArray();
        Assert.Contains(rows, r => r.Id == "cs-job:linux:job=rig triage verify");
    }

    [Fact]
    public void Two_runtime_csharp_commands_with_the_same_path_are_refused()
    {
        var command = new Discovery.CsCommand("new", true, []);
        var tree = new Discovery.CsTree([command, command], []);
        Assert.Throws<InvalidOperationException>(() => Discovery.Commands(new Dictionary<string, Discovery.CsTree> { ["linux"] = tree }).ToArray());
    }

    [Fact]
    public void The_checked_in_ledger_is_in_generated_form()
    {
        var path = Path.Combine(Checkout(new DirectoryInfo(AppContext.BaseDirectory)), "config", "command-ownership.json");
        var text = File.ReadAllText(path).ReplaceLineEndings("\n");
        var ledger = Discovery.Decode<OwnershipLedger>(text);
        Assert.Equal(text, Discovery.Render(ledger.Commands, ledger));
    }

    [Fact]
    public void Rendering_round_trips_aliases_overlaps_and_empty_sections()
    {
        CommandOwner[] commands =
        [
            new("cs:a <b> & 'c'", "a", "cs:a", ["windows"]),
            new("cs-alias:a2", "a", "cs:a", ["windows"], "cs:a"),
        ];
        var ledger = new OwnershipLedger([], [new("a", "windows", ["cs:a", "cs:b"])], [], ["gone.py"]);
        var text = Discovery.Render(commands, ledger);
        Assert.Contains("""{"Id": "cs:a <b> & 'c'","Capability": "a","Owner": "cs:a","Platforms": ["windows"],"AliasTo": null}""", text, StringComparison.Ordinal);
        Assert.Contains("  \"Retired\": [],\n", text, StringComparison.Ordinal);
        var decoded = Discovery.Decode<OwnershipLedger>(text);
        Assert.Equal(commands.Select(c => (c.Id, c.AliasTo)), decoded.Commands.Select(c => (c.Id, c.AliasTo)));
        Assert.Equal(ledger.Baseline.Select(b => b.Key), decoded.Baseline.Select(b => b.Key));
        Assert.Equal(text, Discovery.Render(decoded.Commands, decoded));
    }

    [Fact]
    public void Full_discovery_evaluates_project_outputs_and_refuses_unknown_or_repeated_surfaces()
    {
        using var temp = new TempDir();
        const string project = "src/Rig.Cli/Rig.Cli.csproj";
        File.WriteAllText(temp.File(project), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        var tree = new Discovery.CsTree([new("one", true, [])], [])
        {
            RawAliases = [new("--one", "one")],
            AgentTargets = ["external=outside"],
        };
        var proc = new FakeProc()
            .Answer(new Ran(0, JsonSerializer.Serialize(tree), ""), "dotnet", "rig.dll")
            .Answer(new Ran(0, project + '\0', ""), "git", "ls-files")
            .Answer(new Ran(0, "100755 abc 0\tscripts/executable\0", ""), "git", "ls-files", "--stage")
            .Answer(new Ran(0, "Exe\n", ""), "dotnet", "msbuild");
        var rows = Discovery.Read(temp.Path, "rig.dll", proc);
        Assert.Equal(6, rows.Length);
        Assert.Contains(rows, row => row.Id == $"executable-project:{project}:Exe");
        Assert.Contains(proc.Requests, request => request.Argv.Contains("macos", StringComparer.Ordinal));
        proc.Answer(new Ran(0, "Library", ""), "dotnet", "msbuild");
        Assert.Equal(5, Discovery.Read(temp.Path, "rig.dll", proc).Length);
        proc.Answer(new Ran(0, "Unsupported", ""), "dotnet", "msbuild");
        Assert.Throws<InvalidOperationException>(() => Discovery.Read(temp.Path, "rig.dll", proc));
        proc.Answer(new Ran(0, "Exe", ""), "dotnet", "msbuild");
        const string unknown = "src/New/New.csproj";
        File.WriteAllText(temp.File(unknown), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        proc.Answer(new Ran(0, unknown + '\0', ""), "git", "ls-files");
        Assert.Contains("Unsupported executable project", Assert.Throws<InvalidOperationException>(() => Discovery.Read(temp.Path, "rig.dll", proc)).Message, StringComparison.Ordinal);
    }

    // The rig.slnx folder above the test output.
    private static string Checkout(DirectoryInfo folder) =>
        File.Exists(Path.Combine(folder.FullName, "rig.slnx")) ? folder.FullName : Checkout(folder.Parent ?? throw new InvalidOperationException("No rig.slnx above the test output"));
}
