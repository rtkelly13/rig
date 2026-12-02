using System.Globalization;
using System.Text.Json.Nodes;

namespace Rig.Core.Memory;

/// <summary>What the sampler cost itself, so the detector can be watched for being expensive.</summary>
/// <param name="Duration">The wall time from reading to stored.</param>
/// <param name="ProcessCpu">The CPU this process had used by then, startup and JIT included.</param>
public sealed record SamplerCost(TimeSpan Duration, TimeSpan ProcessCpu);

/// <summary>
/// One sample as OTLP/JSON for the local collector: machine memory, swap, pressure and CPU as gauges, swap and compressor
/// activity since the previous sample as delta sums, and each recorded family's footprint and CPU. Built from
/// <see cref="JsonNode"/>s, so nothing is serialised by reflection.
/// </summary>
public static class MemoryTelemetry
{
    /// <summary>The instrumentation scope the records are written under.</summary>
    public const string Scope = "rig.memory";

    private const int Delta = 1; // AGGREGATION_TEMPORALITY_DELTA
    private const int Info = 9; // SEVERITY_NUMBER_INFO

    /// <summary>The <c>/v1/metrics</c> body for one sample.</summary>
    /// <param name="report">The sample.</param>
    /// <param name="families">The families recorded with it.</param>
    /// <param name="now">This sample's counters, if any.</param>
    /// <param name="previous">The previous sample's baseline, which the paging deltas run from.</param>
    /// <param name="at">When the sample was read.</param>
    /// <param name="cost">What the sampler cost.</param>
    public static string Metrics(
        MemoryReport report,
        IReadOnlyList<FamilyUsage> families,
        MachineCounters? now,
        CpuBaseline? previous,
        DateTimeOffset at,
        SamplerCost cost)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(families);
        ArgumentNullException.ThrowIfNull(cost);
        var time = Nanos(at);
        var system = report.System;
        var metrics = new JsonArray
        {
            Gauge("system.memory.limit", "By", time, Point(system.TotalBytes)),
            Gauge("system.memory.usage", "By", time, Point(system.FreeBytes, ("state", "free")), Point(system.CompressedBytes, ("state", "compressed"))),
            Gauge("system.paging.usage", "By", time, Point(system.SwapUsedBytes, ("state", "used")), Point(system.SwapTotalBytes - system.SwapUsedBytes, ("state", "free"))),
            Gauge("rig.memory.pressure", "1", time, Point((int)system.Pressure, ("level", system.Pressure.ToString().ToLowerInvariant()))),
            Gauge("rig.memory.measured", "By", time, Point(report.MeasuredBytes)),
            Gauge("rig.family.memory.footprint", "By", time, [.. families.Select(family => Point(family.FootprintBytes, ("family", family.Name)))]),
            Gauge("rig.family.processes", "{process}", time, [.. families.Select(family => Point(family.Processes, ("family", family.Name)))]),
            Gauge("rig.sampler.duration", "s", time, Point(cost.Duration.TotalSeconds)),
            Gauge("rig.sampler.cpu_time", "s", time, Point(cost.ProcessCpu.TotalSeconds)),
        };
        if (report.Cpu is { } cpu)
        {
            metrics.Add(Gauge(
                "system.cpu.utilization",
                "1",
                time,
                Point(cpu.User, ("state", "user")),
                Point(cpu.System, ("state", "system")),
                Point(1 - cpu.Busy, ("state", "idle"))));
            metrics.Add(Gauge(
                "rig.family.cpu.utilization",
                "{core}",
                time,
                [.. families.Where(family => family.CpuCores is not null).Select(family => Point(family.CpuCores!.Value, ("family", family.Name)))]));
        }

        if (now?.Paging is { } paging && previous?.Counters.Paging is { } before && CpuRates.Interval(now, previous) is not null)
        {
            var start = Nanos(previous.At);
            metrics.Add(Sum(
                "system.paging.operations",
                "{page}",
                start,
                time,
                Point(paging.SwapIns - before.SwapIns, ("direction", "in")),
                Point(paging.SwapOuts - before.SwapOuts, ("direction", "out"))));
            metrics.Add(Sum(
                "rig.memory.compressor.operations",
                "{page}",
                start,
                time,
                Point(paging.Compressions - before.Compressions, ("direction", "compress")),
                Point(paging.Decompressions - before.Decompressions, ("direction", "decompress"))));
        }

        return Envelope("resourceMetrics", "metrics", metrics).ToJsonString();
    }

    /// <summary>The <c>/v1/logs</c> body: the sample's one-line summary, with its headline figures as attributes.</summary>
    public static string Log(MemoryReport report, string summary, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(report);
        var attributes = new JsonArray
        {
            Attribute("memory.pressure", report.System.Pressure.ToString().ToLowerInvariant()),
            Attribute("memory.swap_used_bytes", report.System.SwapUsedBytes),
            Attribute("memory.compressed_bytes", report.System.CompressedBytes),
            Attribute("memory.findings", report.Findings.Count),
        };
        if (report.Cpu is { } cpu)
        {
            attributes.Add(Attribute("cpu.busy", cpu.Busy));
        }

        var record = new JsonObject
        {
            ["timeUnixNano"] = Nanos(at),
            ["severityNumber"] = Info,
            ["severityText"] = "INFO",
            ["body"] = new JsonObject { ["stringValue"] = summary },
            ["attributes"] = attributes,
        };
        return Envelope("resourceLogs", "logRecords", [record], "scopeLogs").ToJsonString();
    }

    private static JsonObject Envelope(string resourceKey, string itemsKey, JsonArray items, string scopeKey = "scopeMetrics") =>
        new()
        {
            [resourceKey] = new JsonArray
            {
                new JsonObject
                {
                    ["resource"] = new JsonObject { ["attributes"] = new JsonArray { Attribute("service.name", "rig") } },
                    [scopeKey] = new JsonArray { new JsonObject { ["scope"] = new JsonObject { ["name"] = Scope }, [itemsKey] = items } },
                },
            },
        };

    private static JsonObject Gauge(string name, string unit, string time, params JsonObject[] points) =>
        new()
        {
            ["name"] = name,
            ["unit"] = unit,
            ["gauge"] = new JsonObject { ["dataPoints"] = Stamped(points, time, start: null) },
        };

    private static JsonObject Sum(string name, string unit, string start, string time, params JsonObject[] points) =>
        new()
        {
            ["name"] = name,
            ["unit"] = unit,
            ["sum"] = new JsonObject
            {
                ["dataPoints"] = Stamped(points, time, start),
                ["aggregationTemporality"] = Delta,
                ["isMonotonic"] = true,
            },
        };

    private static JsonArray Stamped(JsonObject[] points, string time, string? start) =>
        [.. points.Select(point =>
        {
            point["timeUnixNano"] = time;
            if (start is not null)
            {
                point["startTimeUnixNano"] = start;
            }

            return (JsonNode)point;
        })];

    private static JsonObject Point(long value, params (string Key, string Value)[] attributes) =>
        new() { ["asInt"] = value.ToString(CultureInfo.InvariantCulture), ["attributes"] = Attributes(attributes) };

    private static JsonObject Point(double value, params (string Key, string Value)[] attributes) =>
        new() { ["asDouble"] = value, ["attributes"] = Attributes(attributes) };

    private static JsonArray Attributes((string Key, string Value)[] attributes) =>
        [.. attributes.Select(attribute => (JsonNode)Attribute(attribute.Key, attribute.Value))];

    private static JsonObject Attribute(string key, string value) =>
        new() { ["key"] = key, ["value"] = new JsonObject { ["stringValue"] = value } };

    private static JsonObject Attribute(string key, long value) =>
        new() { ["key"] = key, ["value"] = new JsonObject { ["intValue"] = value.ToString(CultureInfo.InvariantCulture) } };

    private static JsonObject Attribute(string key, double value) =>
        new() { ["key"] = key, ["value"] = new JsonObject { ["doubleValue"] = value } };

    // OTLP/JSON carries 64-bit integers as strings.
    private static string Nanos(DateTimeOffset at) =>
        ((at.ToUnixTimeMilliseconds() * 1_000_000L) + (at.Ticks % TimeSpan.TicksPerMillisecond * 100)).ToString(CultureInfo.InvariantCulture);
}
