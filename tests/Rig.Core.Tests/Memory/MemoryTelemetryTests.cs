using System.Text.Json.Nodes;
using Rig.Core.Memory;
using Rig.Core.Tests.Fakes;

namespace Rig.Core.Tests.Memory;

/// <summary><see cref="MemoryTelemetry"/>: the OTLP/JSON one sample becomes.</summary>
public sealed class MemoryTelemetryTests
{
    private const long Second = 1_000_000_000L;

    private static readonly DateTimeOffset At = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly SamplerCost Cost = new(TimeSpan.FromMilliseconds(40), TimeSpan.FromMilliseconds(90));

    [Fact]
    public void A_first_sample_carries_memory_and_the_samplers_cost_but_no_rates()
    {
        var (snapshot, report) = Sample(previous: null);

        var metrics = Metrics(MemoryTelemetry.Metrics(report, report.Families, snapshot.Counters, null, At, Cost));

        Assert.Equal("8589934592", (string?)metrics["system.memory.limit"]["gauge"]!["dataPoints"]![0]!["asInt"]);
        Assert.Equal(0.09, (double)metrics["rig.sampler.cpu_time"]["gauge"]!["dataPoints"]![0]!["asDouble"]!, 9);
        Assert.Equal("Claude Code", (string?)metrics["rig.family.memory.footprint"]["gauge"]!["dataPoints"]![0]!["attributes"]![0]!["value"]!["stringValue"]);
        Assert.Equal("1795176000000000000", (string?)metrics["system.memory.limit"]["gauge"]!["dataPoints"]![0]!["timeUnixNano"]);
        Assert.False(metrics.ContainsKey("system.cpu.utilization"));
        Assert.False(metrics.ContainsKey("system.paging.operations"));
    }

    [Fact]
    public void A_later_sample_carries_cpu_shares_and_paging_deltas_since_the_previous_one()
    {
        var previous = new CpuBaseline(
            At.AddMinutes(-5),
            new MachineCounters(100 * Second, new CpuTicks(1000, 500, 8000, 0), new PagingCounters(7, 10, 100, 50)),
            new Dictionary<ProcessKey, long> { [new ProcessKey(10, Second)] = 0 });
        var (snapshot, report) = Sample(previous);

        var metrics = Metrics(MemoryTelemetry.Metrics(report, report.Families, snapshot.Counters, previous, At, Cost));

        var cpu = metrics["system.cpu.utilization"]["gauge"]!["dataPoints"]!.AsArray();
        Assert.Equal([0.3, 0.1, 0.6], cpu.Select(point => Math.Round((double)point!["asDouble"]!, 9)));
        Assert.Equal(0.2, (double)metrics["rig.family.cpu.utilization"]["gauge"]!["dataPoints"]![0]!["asDouble"]!, 9);
        var paging = metrics["system.paging.operations"]["sum"]!;
        Assert.Equal(["2", "5"], paging["dataPoints"]!.AsArray().Select(point => (string?)point!["asInt"]));
        Assert.Equal(1, (int)paging["aggregationTemporality"]!);
        Assert.Equal("1795175700000000000", (string?)paging["dataPoints"]![0]!["startTimeUnixNano"]);

        var log = JsonNode.Parse(MemoryTelemetry.Log(report, "recorded", At))!;
        var busy = log["resourceLogs"]![0]!["scopeLogs"]![0]!["logRecords"]![0]!["attributes"]!.AsArray()
            .Single(attribute => (string?)attribute!["key"] == "cpu.busy")!;
        Assert.Equal(0.4, (double)busy["value"]!["doubleValue"]!, 9);
    }

    [Fact]
    public void The_log_record_is_the_summary_with_its_headline_figures()
    {
        var (_, report) = Sample(previous: null);

        var log = JsonNode.Parse(MemoryTelemetry.Log(report, "recorded: pressure normal", At))!;

        var scope = log["resourceLogs"]![0]!["scopeLogs"]![0]!;
        Assert.Equal(MemoryTelemetry.Scope, (string?)scope["scope"]!["name"]);
        Assert.Equal("recorded: pressure normal", (string?)scope["logRecords"]![0]!["body"]!["stringValue"]);
        Assert.Equal("rig", (string?)log["resourceLogs"]![0]!["resource"]!["attributes"]![0]!["value"]!["stringValue"]);
    }

    private static (MemorySnapshot Snapshot, MemoryReport Report) Sample(CpuBaseline? previous)
    {
        var probe = new FakeMemoryProbe
        {
            System = new SystemMemory(8L << 30, 1L << 30, 1L << 29, 0, 2L << 30, PressureLevel.Normal, "macOS 27.2.1"),
            Counters = new MachineCounters(110 * Second, new CpuTicks(1300, 600, 8600, 0), new PagingCounters(9, 15, 120, 60)),
        };
        probe.Add(10, 1, "/Users/me/.local/share/claude/versions/2.1.332", 500, cpuSeconds: 2, startedSeconds: 1);
        var snapshot = probe.Read();
        return (snapshot, MemoryAttribution.Attribute(snapshot, MemoryRules.Default(), previous));
    }

    private static Dictionary<string, JsonNode> Metrics(string body) =>
        JsonNode.Parse(body)!["resourceMetrics"]![0]!["scopeMetrics"]![0]!["metrics"]!.AsArray()
            .ToDictionary(metric => (string)metric!["name"]!, metric => metric!);
}
