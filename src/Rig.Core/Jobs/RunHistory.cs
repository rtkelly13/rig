using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Rig.Core.Roots;
using Rig.Core.Storage;
using Rig.Core.Text;

namespace Rig.Core.Jobs;

/// <summary>One job run, as one line of <c>runs.ndjson</c> keeps it.</summary>
/// <param name="Job">The job's name.</param>
/// <param name="RunId">The coordinator run that took it.</param>
/// <param name="Started">When it started.</param>
/// <param name="Seconds">How long it took.</param>
/// <param name="ReturnCode">Its exit code; null when it never exited on its own.</param>
/// <param name="Trigger">The run's trigger.</param>
/// <param name="Error">Why it did not run to an exit code.</param>
/// <param name="Output">Its saved output, relative to the jobs folder; empty when nothing was captured.</param>
/// <param name="TraceId">The trace its <c>job &lt;name&gt;</c> span belongs to; empty when nothing traced it.</param>
/// <param name="SpanId">That span; empty when nothing traced it.</param>
/// <remarks><see cref="CpuSeconds"/> is written only when known, so lines from before it and from Windows have none.</remarks>
public sealed record JobRun(
    string Job,
    string RunId,
    string Started,
    double Seconds,
    long? ReturnCode,
    string Trigger,
    string? Error,
    string Output,
    string TraceId = "",
    string SpanId = "")
{
    /// <summary>The CPU seconds, user plus system, the job and the children it waited for spent; null when not measured.</summary>
    public double? CpuSeconds { get; init; }
}

/// <summary>
/// Every job run the coordinator made: one <see cref="JobRun"/> line in <c>runs.ndjson</c> and the run's slice of the
/// job log as <c>runs/&lt;job&gt;/&lt;run id&gt;.log</c>. Write failures are swallowed: the history never gates a run.
/// </summary>
public static partial class RunHistory
{
    /// <summary>The history file's name in the jobs folder.</summary>
    public const string HistoryName = "runs.ndjson";

    /// <summary>The newest lines kept once the file is trimmed.</summary>
    public const int KeepRuns = 2000;

    /// <summary>How far past <see cref="KeepRuns"/> the file grows before it is trimmed.</summary>
    public const int TrimSlack = 500;

    /// <summary>The output files each job keeps.</summary>
    public const int KeepOutputsPerJob = 50;

    /// <summary>An output is cut to its last this many bytes.</summary>
    public const int OutputLimitBytes = 256 * 1024;

    /// <summary>Whether <paramref name="value"/> has a coordinator run's shape, such as <c>logon-20261011-080201</c>.</summary>
    public static bool IsRunId(string value) => RunIdPattern().IsMatch(value);

    /// <summary>The file one job run's output is saved to, relative to the jobs directory.</summary>
    public static string OutputPath(string directory, string job, string runId) => Path.Join(directory, "runs", job, $"{runId}.log");

    /// <summary>
    /// The newest <paramref name="limit"/> runs recorded under <paramref name="directory"/>, newest first, optionally of
    /// one job. A line that is not a complete, correctly typed record is skipped, and <paramref name="problem"/> hears
    /// <c>path:line: $.json.path: expected X, found Y</c> for it.
    /// </summary>
    public static IReadOnlyList<JobRun> ReadRuns(string directory, string? job = null, int limit = 200, Action<string>? problem = null)
    {
        var file = Path.Join(directory, HistoryName);
        string text;
        try
        {
            text = File.ReadAllText(file, Encoding.UTF8);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        var found = new List<JobRun>();
        var lines = UnicodeText.SplitLines(text);
        for (var index = lines.Count - 1; index >= 0; index--)
        {
            if (lines[index].Trim().Length == 0)
            {
                continue;
            }

            JobRun run;
            try
            {
                run = JsonProblem.Run($"{file}:{index + 1}", () => ReadRun(lines[index]));
            }
            catch (JsonInputException e)
            {
                problem?.Invoke(e.Message);
                continue;
            }

            if (job is not null && run.Job != job)
            {
                continue;
            }

            found.Add(run);
            if (found.Count >= limit)
            {
                break;
            }
        }

        return found;
    }

    /// <summary>The newest recorded run of <paramref name="job"/> with <paramref name="runId"/>; null when the history has none.</summary>
    public static JobRun? FindRun(string directory, string job, string runId) =>
        ReadRuns(directory, job, KeepRuns + TrimSlack).FirstOrDefault(run => run.RunId == runId);

    /// <summary>
    /// The output <paramref name="record"/> captured; null when it saved none, the file has been pruned, or the path
    /// would leave the runs folder.
    /// </summary>
    public static string? ReadOutput(string directory, JobRun record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.Output.Length == 0)
        {
            return null;
        }

        var runs = PathResolution.Resolve(Path.Join(directory, "runs"));
        var path = PathResolution.Resolve(Path.Join(directory, record.Output));
        if (!PathResolution.IsUnder(path, runs))
        {
            return null;
        }

        return FileGuard.Try(() => File.ReadAllText(path, Encoding.UTF8), null);
    }

    /// <summary>
    /// Saves one run's output under <paramref name="directory"/>, keeping its end, and deletes the job's oldest past
    /// <see cref="KeepOutputsPerJob"/>. The path relative to <paramref name="directory"/>, or empty when nothing was saved.
    /// </summary>
    public static string SaveOutput(string directory, string job, string runId, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length == 0 || !RunIdPattern().IsMatch(runId))
        {
            return string.Empty;
        }

        var path = OutputPath(directory, job, runId);
        var folder = Path.GetDirectoryName(path)!;
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(path, data.Length > OutputLimitBytes ? data[^OutputLimitBytes..] : data);
            var outputs = Directory.GetFiles(folder, "*.log").OrderBy(TimeOf, StringComparer.Ordinal).ToList();
            foreach (var stale in outputs.Take(outputs.Count - KeepOutputsPerJob))
            {
                File.Delete(stale);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }

        return $"runs/{job}/{runId}.log";
    }

    /// <summary>Appends <paramref name="run"/>, trimming to the newest <see cref="KeepRuns"/> once past the slack.</summary>
    public static void Append(string directory, JobRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var path = Path.Join(directory, HistoryName);
        try
        {
            Directory.CreateDirectory(directory);
            File.AppendAllText(path, Line(run) + Environment.NewLine, new UTF8Encoding(false));
            var lines = File.ReadAllLines(path, Encoding.UTF8);
            if (lines.Length > KeepRuns + TrimSlack)
            {
                var temporary = Path.ChangeExtension(path, ".tmp");
                File.WriteAllText(temporary, string.Join(Environment.NewLine, lines[^KeepRuns..]) + Environment.NewLine, new UTF8Encoding(false));
                File.Move(temporary, path, overwrite: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The history is a convenience; the run goes on.
        }
    }

    /// <summary>
    /// <paramref name="run"/> as the history keeps a <c>JobRun</c>: compact, fields in order, non-ASCII kept.
    /// </summary>
    public static string Line(JobRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var text = new StringBuilder("{");
        text.Append("\"job\":").Append(Quote(run.Job))
            .Append(",\"run_id\":").Append(Quote(run.RunId))
            .Append(",\"started\":").Append(Quote(run.Started))
            .Append(",\"seconds\":").Append(JsonOutput.Number(run.Seconds))
            .Append(",\"returncode\":").Append(run.ReturnCode?.ToString(CultureInfo.InvariantCulture) ?? "null")
            .Append(",\"trigger\":").Append(Quote(run.Trigger))
            .Append(",\"error\":").Append(run.Error is null ? "null" : Quote(run.Error))
            .Append(",\"output\":").Append(Quote(run.Output))
            .Append(",\"trace_id\":").Append(Quote(run.TraceId))
            .Append(",\"span_id\":").Append(Quote(run.SpanId));
        if (run.CpuSeconds is { } cpu)
        {
            text.Append(",\"cpu_seconds\":").Append(JsonOutput.Number(cpu));
        }

        text.Append('}');
        return text.ToString();
    }

    // A stored run: job, run_id, started, seconds and trigger must be there and typed; returncode, error, output and the trace ids may
    // be absent or null, and are otherwise a whole number or a string. Fields nothing reads are ignored.
    private static JobRun ReadRun(string line)
    {
        using var document = JsonDocument.Parse(line);
        var stored = document.RootElement;
        if (stored.ValueKind != JsonValueKind.Object)
        {
            throw JsonProblem.Expected("$", "an object", JsonProblem.Describe(stored));
        }

        return new JobRun(
            RequiredText(stored, "job"),
            RequiredText(stored, "run_id"),
            RequiredText(stored, "started"),
            Seconds(stored),
            Present(stored, "returncode") is null ? null : JsonProblem.WholeNumber(stored, "returncode", "$"),
            RequiredText(stored, "trigger"),
            Present(stored, "error") is null ? null : JsonProblem.OptionalString(stored, "error", "$"),
            OptionalText(stored, "output") ?? string.Empty)
        {
            TraceId = OptionalText(stored, "trace_id") ?? string.Empty,
            SpanId = OptionalText(stored, "span_id") ?? string.Empty,
            CpuSeconds = Present(stored, "cpu_seconds") is null ? null : Number(stored, "cpu_seconds"),
        };
    }

    private static JsonElement? Present(JsonElement stored, string key) =>
        stored.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    private static string RequiredText(JsonElement stored, string key) =>
        JsonProblem.OptionalString(stored, key, "$") ?? throw JsonProblem.Expected(JsonProblem.Child("$", key), "a string", "nothing");

    private static string? OptionalText(JsonElement stored, string key) =>
        Present(stored, key) is null ? null : JsonProblem.OptionalString(stored, key, "$");

    private static double Number(JsonElement stored, string key) =>
        stored.GetProperty(key) is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out var number)
            ? number
            : throw JsonProblem.Expected(JsonProblem.Child("$", key), "a number", JsonProblem.Describe(stored.GetProperty(key)));

    private static double Seconds(JsonElement stored) =>
        Present(stored, "seconds") is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out var seconds)
            ? seconds
            : throw JsonProblem.Expected(JsonProblem.Child("$", "seconds"), "a number", stored.TryGetProperty("seconds", out var found) ? JsonProblem.Describe(found) : "nothing");

    // serde_json's escaping: the quote, the backslash and control characters; everything else as itself.
    private static string Quote(string value)
    {
        var text = new StringBuilder("\"");
        foreach (var c in value)
        {
            _ = c switch
            {
                '"' => text.Append("\\\""),
                '\\' => text.Append("\\\\"),
                '\n' => text.Append("\\n"),
                '\r' => text.Append("\\r"),
                '\t' => text.Append("\\t"),
                '\b' => text.Append("\\b"),
                '\f' => text.Append("\\f"),
                < ' ' => text.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:x4}"),
                _ => text.Append(c),
            };
        }

        return text.Append('"').ToString();
    }

    // tick-20261011-080201.log -> 20261011-080201, so outputs sort by time whatever their trigger.
    private static string TimeOf(string path)
    {
        var stem = Path.GetFileNameWithoutExtension(path);
        var dash = stem.IndexOf('-', StringComparison.Ordinal);
        return dash < 0 ? string.Empty : stem[(dash + 1)..];
    }

    [GeneratedRegex(@"^[a-z]+-\d{8}-\d{6}\z", RegexOptions.CultureInvariant)]
    private static partial Regex RunIdPattern();
}
