using Rig.Core.Memory;
using Rig.Core.Tests.Fakes;
using Rig.Core.Text;
using Rig.Core.Workspace;

namespace Rig.Core.Tests.Memory;

/// <summary>
/// <see cref="BuildGate"/>: builds share a fixed number of slots, taken by running build processes and fresh grants,
/// served in the order agents asked; anything else passes.
/// </summary>
public sealed class BuildGateTests
{
    private const string Dotnet = "/usr/local/share/dotnet/dotnet";

    private readonly FakeMemoryProbe _probe = new();
    private readonly Clock _clock = new();

    private BuildGate Gate(int slots = 1) => new(BuildGateRules.Default(), slots, _probe, _clock);

    private static GateRequest Ask(string ticket, string command = "dotnet build rig.slnx -m:2") => new(ticket, $"session-{ticket}", command);

    [Theory]
    [InlineData("git status")]
    [InlineData("ls src/Rig.Core/Memory")]
    [InlineData("echo dotnet")]
    [InlineData("grep -rn 'dotnet build' docs")]
    [InlineData("git commit -m \"run dotnet test first\"")]
    [InlineData("dotnet --info")]
    [InlineData("rg 'dotnet build|dotnet test' docs")]
    [InlineData("echo \"note; dotnet build\"")]
    [InlineData("git commit -m 'fix: dotnet test && cargo build'")]
    [InlineData("echo \"unbalanced; dotnet build")]
    [InlineData("bash -lc 'echo dotnet build'")]
    [InlineData("echo done\\; dotnet build")]
    [InlineData("echo \"say \\\"hi\\\"; dotnet build\"")]
    [InlineData("uv run --project tools ruff check .")]
    public void Commands_that_are_not_builds_pass_without_a_slot(string command)
    {
        _ = _probe.Add(10, 1, Dotnet, 900, "build other.slnx");

        Assert.Equal(GateVerdict.Pass, Gate().Ask(Ask("a", command)).Verdict);
    }

    [Theory]
    [InlineData("dotnet build rig.slnx -m:2")]
    [InlineData("cd src && dotnet test --project tests/Rig.Core.Tests")]
    [InlineData("dotnet run --project src/Rig.Cli -- status --tests")]
    [InlineData("uv run pytest")]
    [InlineData("pnpm run build")]
    [InlineData("npm test")]
    [InlineData("cargo build --release")]
    [InlineData("FOO=1 nice -n 10 dotnet build")]
    [InlineData("git pull; dotnet build")]
    [InlineData("(cd tools/image-drift && uv sync && uv run ruff check . && uv run pytest)")]
    [InlineData("uv run --frozen python -m pytest -q")]
    [InlineData("rig status --tests")]
    [InlineData("bash -lc \"cd x && dotnet test\"")]
    [InlineData("/bin/zsh -c 'uv run pytest -q'")]
    [InlineData("bash -lc cd x && dotnet test")]
    [InlineData("echo \"$(dotnet build)\"")]
    [InlineData("echo \"built: `cargo build`\"")]
    [InlineData("x=$(dotnet test)")]
    [InlineData("echo \"$( (dotnet build) )\"")]
    [InlineData("echo \"say \\\"hi\\\"\"; dotnet build")]
    [InlineData("if true; then dotnet build; fi")]
    [InlineData("echo 'a' && dotnet build")]
    [InlineData("uv run --project tools pytest")]
    [InlineData("uv run --directory=tools/image-drift --frozen pytest -q")]
    [InlineData("uv run -p 3.12 --with pytest-xdist python -m pytest")]
    public void Builds_and_test_runs_are_heavy(string command) => Assert.True(BuildGateRules.Default().IsHeavy(command));

    [Fact]
    public void A_free_slot_is_granted_and_held_through_the_grace_period()
    {
        var gate = Gate();

        Assert.Equal(GateVerdict.Granted, gate.Ask(Ask("a")).Verdict);
        var second = gate.Ask(Ask("b"));
        Assert.Equal(GateVerdict.Wait, second.Verdict);
        Assert.Contains("just granted to session session-a", second.Reason, StringComparison.Ordinal);

        _clock.Advance(TimeSpan.FromSeconds(BuildGateRules.Default().GraceSeconds));

        Assert.Equal(GateVerdict.Granted, gate.Ask(Ask("b")).Verdict);
    }

    [Fact]
    public void A_running_build_takes_a_slot_until_it_exits()
    {
        _ = _probe.Add(10, 1, "/bin/zsh", 5, "-c dotnet test").Add(11, 10, Dotnet, 900, "test --project tests/Rig.Core.Tests");
        var gate = Gate();

        var answer = gate.Ask(Ask("a"));

        Assert.Equal(GateVerdict.Wait, answer.Verdict);
        Assert.Equal(1, answer.Running);
        Assert.Contains("pid 11 (", answer.Reason, StringComparison.Ordinal);

        _probe.Processes.Clear();
        _clock.Advance(TimeSpan.FromSeconds(3));

        Assert.Equal(GateVerdict.Granted, gate.Ask(Ask("a")).Verdict);
    }

    [Fact]
    public void Build_servers_left_behind_do_not_take_a_slot()
    {
        _ = _probe.Add(20, 1, Dotnet, 400, "/usr/local/share/dotnet/sdk/10.0.100/MSBuild.dll /nodemode:1 /nodeReuse:true")
            .Add(21, 1, Dotnet, 300, "/usr/local/share/dotnet/sdk/10.0.100/Roslyn/bincore/VBCSCompiler.dll");

        Assert.Equal(GateVerdict.Granted, Gate().Ask(Ask("a")).Verdict);
    }

    [Fact]
    public void A_build_and_the_processes_under_it_count_once()
    {
        _ = _probe.Add(30, 1, "/opt/homebrew/bin/uv", 20, "run pytest").Add(31, 30, "/usr/bin/python3", 200, "-m pytest");

        Assert.Equal(1, Gate(slots: 2).Ask(Ask("a")).Running);
    }

    [Fact]
    public void A_build_started_under_a_test_host_counts_with_the_test_run_that_started_it()
    {
        _ = _probe.Add(40, 1, Dotnet, 100, "test --project tests/Rig.Core.Tests")
            .Add(41, 40, "/repo/bin/testhost", 300, "--port 5000")
            .Add(42, 41, Dotnet, 200, "build fixture.csproj")
            .Add(50, 1, Dotnet, 100, "build other.csproj");

        Assert.Equal(2, Gate(slots: 3).Ask(Ask("a")).Running);
    }

    [Fact]
    public void A_loop_in_parent_links_ends_the_walk()
    {
        _ = _probe.Add(60, 61, Dotnet, 100, "build a.csproj").Add(61, 60, "/bin/sh", 10, "");

        Assert.Equal(1, Gate(slots: 3).Ask(Ask("a")).Running);
    }

    [Theory]
    [InlineData("/opt/homebrew/bin/node", "/usr/local/bin/claude --resume run pytest then dotnet build")]
    [InlineData("/bin/zsh", "-c uv run pytest")]
    [InlineData("/usr/bin/grep", "-rn cargo build docs")]
    public void Processes_that_only_mention_a_build_do_not_take_a_slot(string path, string arguments)
    {
        _ = _probe.Add(40, 1, path, 300, arguments);

        Assert.Equal(GateVerdict.Granted, Gate().Ask(Ask("a")).Verdict);
    }

    [Theory]
    [InlineData("dotnet", "build rig.slnx")]
    [InlineData("/Users/me/repo/.venv/bin/python3", "/Users/me/repo/.venv/bin/pytest -q")]
    [InlineData("/usr/local/bin/node", "/repo/node_modules/.bin/vitest run")]
    [InlineData("/Users/me/.cargo/bin/cargo", "test --release")]
    [InlineData("dotnet.exe", "test --project tests/Rig.Core.Tests")]
    [InlineData("C:\\Program Files\\dotnet\\dotnet.exe", "build rig.slnx -m:2")]
    [InlineData("C:\\Users\\me\\.cargo\\bin\\cargo.exe", "test")]
    public void Build_processes_are_recognised_by_their_executable(string path, string arguments) =>
        Assert.True(BuildGateRules.Default().IsBuild(new ProcessUsage(1, 0, path, arguments, 0)));

    [Fact]
    public void A_machine_with_more_slots_runs_builds_side_by_side()
    {
        var gate = Gate(slots: 2);

        Assert.Equal(GateVerdict.Granted, gate.Ask(Ask("a")).Verdict);
        Assert.Equal(GateVerdict.Granted, gate.Ask(Ask("b")).Verdict);
        Assert.Equal(GateVerdict.Wait, gate.Ask(Ask("c")).Verdict);
    }

    [Fact]
    public void Waiters_are_served_in_the_order_they_first_asked()
    {
        var gate = Gate();
        _ = gate.Ask(Ask("a"));
        _ = gate.Ask(Ask("b"));
        _clock.Advance(TimeSpan.FromSeconds(1));

        // Both keep asking every five seconds, the later one first, until the grant to a lapses.
        var answers = Enumerable.Range(0, 10)
            .Select(_ =>
            {
                _clock.Advance(TimeSpan.FromSeconds(5));
                return (C: gate.Ask(Ask("c")), B: gate.Ask(Ask("b")));
            })
            .ToList();

        var turn = answers.First(pair => pair.B.Verdict == GateVerdict.Granted);
        Assert.Equal(GateVerdict.Wait, turn.C.Verdict);
        Assert.Contains("1 ahead in the queue", turn.C.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_grant_ends_when_its_build_appears_so_the_build_is_not_counted_twice()
    {
        _ = _probe.Add(10, 1, Dotnet, 900, "build other.slnx");
        var gate = Gate(slots: 3);
        _ = gate.Ask(Ask("a"));
        Assert.Equal((1, 1), (gate.Status().Running, gate.Status().Starting));

        _ = _probe.Add(11, 1, Dotnet, 900, "build rig.slnx -m:2");
        _clock.Advance(TimeSpan.FromSeconds(3));
        var status = gate.Status();

        Assert.Equal((2, 0), (status.Running, status.Starting));
        Assert.Equal(GateVerdict.Granted, gate.Ask(Ask("b")).Verdict);
    }

    [Fact]
    public void One_new_build_ends_only_the_oldest_grant()
    {
        var gate = Gate(slots: 2);
        _ = gate.Ask(Ask("a"));
        _ = gate.Ask(Ask("b"));

        _ = _probe.Add(11, 1, Dotnet, 900, "build rig.slnx -m:2");
        _clock.Advance(TimeSpan.FromSeconds(3));
        var status = gate.Status();

        Assert.Equal((1, 1), (status.Running, status.Starting));
        Assert.Contains("session-b", status.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("session-a", status.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_waiter_that_stops_asking_loses_its_place()
    {
        var gate = Gate();
        _ = gate.Ask(Ask("a"));
        _ = gate.Ask(Ask("b"));
        _clock.Advance(TimeSpan.FromSeconds(BuildGateRules.Default().GraceSeconds));

        Assert.Equal(GateVerdict.Granted, gate.Ask(Ask("c")).Verdict);
    }

    [Fact]
    public void Asking_again_after_a_grant_is_still_granted()
    {
        var gate = Gate();
        _ = gate.Ask(Ask("a"));

        Assert.Equal(GateVerdict.Granted, gate.Ask(Ask("a")).Verdict);
    }

    [Fact]
    public void Critical_pressure_holds_every_build()
    {
        _probe.System = _probe.System with { Pressure = PressureLevel.Critical };

        var answer = Gate(slots: 4).Ask(Ask("a"));

        Assert.Equal(GateVerdict.Wait, answer.Verdict);
        Assert.Contains("memory pressure is critical", answer.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Status_names_what_holds_the_slots_without_queueing()
    {
        var gate = Gate();
        _ = gate.Ask(Ask("a"));

        var status = gate.Status();

        Assert.Equal((GateVerdict.None, 0, 1, 1, 0), (status.Verdict, status.Running, status.Starting, status.Slots, status.Queued));
        Assert.Contains("session-a", status.Reason, StringComparison.Ordinal);
    }

    private const string Valid = """
        {
          "build_slots": 1,
          "grace_seconds": 45,
          "wrappers": ["nice"],
          "heavy_commands": ["dotnet\\s+build", "pytest"],
          "build_processes": ["^dotnet build"]
        }
        """;

    [Fact]
    public void Valid_rules_parse() => Assert.True(BuildGateRules.Parse("build-gate.json", Valid).IsHeavy("nice dotnet build"));

    [Theory]
    [InlineData("\"build_slots\": 1", "\"build_slots\": 0", "$.build_slots")]
    [InlineData("\"grace_seconds\": 45", "\"grace_seconds\": 0", "$.grace_seconds")]
    [InlineData("\"grace_seconds\": 45", "\"grace_seconds\": 45, \"extra\": 1", "$.extra")]
    [InlineData("\"pytest\"", "\"(\"", "$.heavy_commands[1]")]
    [InlineData("\"pytest\"", "\"\"", "$.heavy_commands[1]")]
    public void Invalid_rules_name_the_file_and_path(string from, string to, string path)
    {
        var failure = Assert.Throws<JsonInputException>(() => BuildGateRules.Parse("build-gate.json", Valid.Replace(from, to, StringComparison.Ordinal)));

        Assert.Contains("build-gate.json", failure.Message, StringComparison.Ordinal);
        Assert.Contains(path, failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"tools":{"gate":{"build_slots":3}}}""", 3)]
    [InlineData("""{"tools":{"gate":{"build_slots":0}}}""", null)]
    [InlineData("""{"tools":{"gate":{"build_slots":"3"}}}""", null)]
    [InlineData("""{"tools":{}}""", null)]
    [InlineData("not json", null)]
    public void A_machine_sets_its_own_slots(string config, int? slots)
    {
        using var dir = new TempDir();
        var path = dir.File("config.json");
        File.WriteAllText(path, config);

        Assert.Equal(slots, MachineConfig.BuildSlots(path));
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 30, 11, 32, 0, TimeSpan.Zero);

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
