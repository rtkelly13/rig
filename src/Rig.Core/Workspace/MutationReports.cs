using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rig.Core.Processes;
using Rig.Core.Text;

namespace Rig.Core.Workspace;

/// <summary>The newest mutation result for one area of a repository's code.</summary>
/// <param name="Repo">The managed project's name.</param>
/// <param name="Area">The area, as <c>project/area</c>.</param>
/// <param name="Undetected">The percentage of mutants no test noticed, unreached ones included.</param>
/// <param name="NotReached">The percentage of mutants no test ran.</param>
/// <param name="RunId">The workflow run that measured it.</param>
/// <param name="Measured">When.</param>
public sealed record MutationArea(string Repo, string Area, double Undetected, double NotReached, long RunId, DateTimeOffset Measured)
{
    /// <summary>The percentage of mutants that tests ran and did not notice: what line coverage cannot show.</summary>
    public double Unchecked => Undetected - NotReached;
}

/// <summary>What was read for one repository, and the reason when something could not be.</summary>
/// <param name="Areas">Each measured area once, at its newest result.</param>
/// <param name="Problem">What went wrong, or null.</param>
public sealed record MutationRead(IReadOnlyList<MutationArea> Areas, string? Problem);

/// <summary>
/// Mutation results across the estate, from the <c>mutation-report</c> artifacts that foundations' reusable workflow
/// uploads. Only runs on the default branch count: a pull request measures its own lines, not an area.
/// </summary>
/// <param name="github">The GitHub REST seam.</param>
/// <param name="proc">Runs <c>gh run download</c>, which unpacks an artifact.</param>
public sealed class MutationReports(IGitHubApi github, IProc proc)
{
    private const string Artifact = "mutation-report";
    private const string Methodology = "stryker-mutation-v1";

    /// <summary>The newest result for each area of <paramref name="slug"/> whose report GitHub still keeps.</summary>
    public async Task<MutationRead> ReadAsync(string repo, string slug, CancellationToken cancellationToken = default)
    {
        var (listing, problem) = await GetAsync($"repos/{slug}/actions/artifacts?name={Artifact}&per_page=100", cancellationToken).ConfigureAwait(false);
        if (listing is null)
        {
            return new([], problem);
        }

        var reports = Reports(listing);
        if (reports.Count == 0)
        {
            return new([], null);
        }

        var (repository, unreadable) = await GetAsync($"repos/{slug}", cancellationToken).ConfigureAwait(false);
        if (repository is null || JsonShape.FieldText(repository, "default_branch") is not { } main)
        {
            return new([], unreadable ?? "its default branch could not be read");
        }

        var newest = new Dictionary<string, MutationArea>(StringComparer.Ordinal);
        foreach (var report in reports.Where(report => report.Branch == main).OrderByDescending(report => report.Created))
        {
            var folder = Directory.CreateTempSubdirectory("rig-mutation-");
            try
            {
                var ran = await proc.RunAsync(
                    new ProcRequest(["gh", "run", "download", report.RunId.ToString(CultureInfo.InvariantCulture), "--repo", slug, "--name", Artifact, "--dir", folder.FullName]),
                    cancellationToken).ConfigureAwait(false);
                if (!ran.Ok)
                {
                    problem = $"run {report.RunId} could not be downloaded: {ran.Err.Trim()}";
                    continue;
                }

                foreach (var path in folder.EnumerateFiles("payload-*.json"))
                {
                    if (Area(repo, await File.ReadAllTextAsync(path.FullName, cancellationToken).ConfigureAwait(false), report.RunId, report.Created) is { } area)
                    {
                        _ = newest.TryAdd(area.Area, area);
                    }
                    else
                    {
                        problem = $"run {report.RunId} has a report this version of rig cannot read";
                    }
                }
            }
            finally
            {
                folder.Delete(recursive: true);
            }
        }

        return new([.. newest.Values.OrderByDescending(area => area.Undetected).ThenBy(area => area.Area, StringComparer.Ordinal)], problem);
    }

    // The scope is `<repository>/<project>/<area>`.
    private static MutationArea? Area(string repo, string json, long runId, DateTimeOffset measured)
    {
        try
        {
            return JsonNode.Parse(json) is JsonObject payload
                && JsonShape.FieldText(payload, "methodology") == Methodology
                && JsonShape.FieldText(payload, "scope")?.Split('/') is { Length: >= 2 } scope
                && Percent(payload, "undetected") is { } undetected
                && Percent(payload, "notReached") is { } notReached
                ? new(repo, string.Join('/', scope[^2..]), undetected, notReached, runId, measured)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A metric's value is text, in hundredths of a percent.
    private static double? Percent(JsonObject payload, string metric) =>
        payload["metrics"] is JsonObject metrics && metrics[metric] is JsonObject measure
        && JsonShape.FieldText(measure, "unit") == "basis-points"
        && double.TryParse(JsonShape.FieldText(measure, "value"), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value / 100
            : null;

    private static List<(long RunId, string Branch, DateTimeOffset Created)> Reports(JsonObject listing) =>
        [.. (JsonShape.AsArray(listing["artifacts"]) ?? []).OfType<JsonObject>()
            .Where(artifact => artifact["expired"]?.GetValueKind() != JsonValueKind.True)
            .Select(artifact => (Run: artifact["workflow_run"] as JsonObject, Created: JsonShape.FieldText(artifact, "created_at")))
            .Where(artifact => artifact.Run is not null && JsonShape.FieldInteger(artifact.Run, "id") is not null)
            .Select(artifact => (
                JsonShape.FieldInteger(artifact.Run!, "id")!.Value,
                JsonShape.FieldText(artifact.Run!, "head_branch") ?? string.Empty,
                DateTimeOffset.TryParse(artifact.Created, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var created) ? created : DateTimeOffset.MinValue))];

    private async Task<(JsonObject? Found, string? Problem)> GetAsync(string route, CancellationToken cancellationToken)
    {
        var ran = await github.CallAsync(ApiRequest.Get(route), cancellationToken).ConfigureAwait(false);
        if (!ran.Ok)
        {
            return (null, ran.Err.Trim());
        }

        try
        {
            return JsonNode.Parse(ran.Out) is JsonObject found ? (found, null) : (null, $"GitHub's answer to {route} is not an object");
        }
        catch (JsonException)
        {
            return (null, $"GitHub's answer to {route} is not JSON");
        }
    }
}
