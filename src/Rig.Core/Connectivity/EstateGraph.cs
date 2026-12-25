using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rig.Core.Config;
using Rig.Core.Files;
using Rig.Core.Paket;
using Rig.Core.Processes;
using Rig.Core.Roots;
using Rig.Core.Text;
using Rig.Core.Workspace;

namespace Rig.Core.Connectivity;

/// <summary>
/// The estate's connectivity graph: which managed repo provides what another consumes, each connection backed by the
/// manifest or registry entry it was read from. Built from local checkouts only, no network calls; publishers come from
/// the registry's <c>packages</c> and each repo's manifests, connections from a unique publisher to every consumer, plus
/// MSBuild project references and the registry's <c>depends_on</c>. Strongly connected repos are condensed into cycle nodes.
/// </summary>
/// <remarks>
/// A package two repos publish is not connected to anything; it is a warning instead, so no edge is guessed. The last
/// graph is kept as <c>temp/estate/connectivity.json</c> in the rig checkout and reused for <see cref="Reuse"/>.
/// </remarks>
/// <param name="git">Runs git: <c>ls-files</c> in each checkout, and the rig checkout's origin.</param>
/// <param name="time">The clock for <c>scanned_at</c> and the snapshot's age.</param>
/// <param name="paket">Reads the repos' Paket manifests.</param>
/// <param name="listTimeout">How long <c>git ls-files</c> may take in one checkout; <see cref="Manifests.ListTimeout"/> by default.</param>
public sealed class EstateGraph(Git git, TimeProvider time, IPaketManifests paket, TimeSpan? listTimeout = null)
{
    /// <summary>How long a snapshot is reused before reads inventory the checkouts again.</summary>
    public static readonly TimeSpan Reuse = TimeSpan.FromMinutes(1);

    /// <summary>
    /// The snapshot's shape: snake_case keys, as the React app reads the graph. A snapshot missing a field, or holding
    /// null where the graph has none, is refused and rebuilt.
    /// </summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        NewLine = "\n",
    };

    private const string Unscanned = "Local checkout is unavailable; consumption was not scanned.";
    private const string DeclaredEvidence = "config/managed-projects.json · depends_on";

    // Rebuilds rewrite one snapshot; the web host serves requests concurrently, so one build runs at a time.
    private static readonly SemaphoreSlim Building = new(1, 1);

    /// <summary>
    /// The snapshot for <paramref name="registryFile"/>: <c>temp/estate/connectivity.json</c> in the checkout holding it.
    /// Each <paramref name="overlayRegistryFile"/> has its own, so a graph built with one is never answered to a caller with another or none.
    /// </summary>
    public static string SnapshotPath(string registryFile, string? overlayRegistryFile = null)
    {
        var overlay = overlayRegistryFile is null
            ? string.Empty
            : "-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(overlayRegistryFile))))[..12];
        return Path.Join(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(registryFile))), "temp", "estate", $"connectivity{overlay}.json");
    }

    /// <summary>A repo's identity: <c>owner/name</c> in lower case for a GitHub remote, else the value lower-cased without <c>.git</c>.</summary>
    public static string Slug(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (RepoSlug.FromRemote(value) is { } slug)
        {
            return slug.Key;
        }

        var lower = value.ToLowerInvariant();
        return lower.EndsWith(".git", StringComparison.Ordinal) ? lower[..^4] : lower;
    }

    private static async Task<string> ReadSnapshotAsync(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The graph: the snapshot when it is younger than <see cref="Reuse"/> and <paramref name="refresh"/> is false, else
    /// a fresh <see cref="BuildAsync(string, string, string?, CancellationToken)"/>.
    /// </summary>
    public Task<ConnectivityGraph> LoadAsync(string registryFile, string estateDir, bool refresh, CancellationToken cancellationToken = default) =>
        LoadAsync(registryFile, estateDir, refresh, overlayRegistryFile: null, cancellationToken);

    /// <summary>
    /// The graph: the snapshot when it is younger than <see cref="Reuse"/> and <paramref name="refresh"/> is false, else
    /// a fresh <see cref="BuildAsync(string, string, string?, CancellationToken)"/>.
    /// </summary>
    public async Task<ConnectivityGraph> LoadAsync(string registryFile, string estateDir, bool refresh, string? overlayRegistryFile, CancellationToken cancellationToken = default)
    {
        var snapshot = SnapshotPath(registryFile, overlayRegistryFile);
        if (!refresh && File.Exists(snapshot) && time.GetUtcNow() - File.GetLastWriteTimeUtc(snapshot) < Reuse)
        {
            try
            {
                var text = await ReadSnapshotAsync(snapshot, cancellationToken).ConfigureAwait(false);
                if (JsonSerializer.Deserialize<ConnectivityGraph>(text, JsonOptions) is { } kept
                    && !kept.Projects.Any(p => p is null)
                    && !kept.Dependencies.Any(d => d is null)
                    && !kept.Components.Any(c => c is null)
                    && !kept.Edges.Any(e => e is null))
                {
                    return kept;
                }
            }
            catch (JsonException)
            {
                // A torn or outdated snapshot is rebuilt.
            }
            catch (IOException)
            {
                // An unreadable snapshot is rebuilt.
            }
        }

        return await BuildAsync(registryFile, estateDir, overlayRegistryFile, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Inventories every managed checkout under <paramref name="estateDir"/> and writes the snapshot.</summary>
    /// <exception cref="InvalidDataException">The registry is malformed.</exception>
    /// <exception cref="IOException">The registry is missing or the snapshot could not be written.</exception>
    public Task<ConnectivityGraph> BuildAsync(string registryFile, string estateDir, CancellationToken cancellationToken = default) =>
        BuildAsync(registryFile, estateDir, overlayRegistryFile: null, cancellationToken);

    /// <summary>Inventories every managed checkout under <paramref name="estateDir"/> and writes the snapshot.</summary>
    /// <exception cref="InvalidDataException">The registry is malformed.</exception>
    /// <exception cref="IOException">The registry is missing or the snapshot could not be written.</exception>
    public async Task<ConnectivityGraph> BuildAsync(string registryFile, string estateDir, string? overlayRegistryFile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(registryFile);
        await Building.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var graph = await ScanAsync(registryFile, estateDir, overlayRegistryFile, cancellationToken).ConfigureAwait(false);
            var snapshot = SnapshotPath(registryFile, overlayRegistryFile);
            Directory.CreateDirectory(Path.GetDirectoryName(snapshot)!);
            var temporary = $"{snapshot}.{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(graph, JsonOptions), cancellationToken).ConfigureAwait(false);
                try
                {
                    File.Move(temporary, snapshot, overwrite: true);
                }
                catch (IOException)
                {
                    // If move fails due to concurrent access, don't fail the built graph
                }
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    _ = BestEffort.Io(() => File.Delete(temporary));
                }
            }
            return graph;
        }
        finally
        {
            Building.Release();
        }
    }

    private async Task<ConnectivityGraph> ScanAsync(string registryFile, string estateDir, string? overlayRegistryFile, CancellationToken cancellationToken)
    {
        var config = Path.GetDirectoryName(Path.GetFullPath(registryFile))!;
        var checkout = Path.GetDirectoryName(config)!;
        var specs = ManagedProjects.Load(registryFile, overlayRegistryFile);
        var bindings = PackageBindings.Load(registryFile, overlayRegistryFile);
        var scopes = EstateScopes.Beside(registryFile, overlayRegistryFile);
        var origin = await git.OutAsync(checkout, "config", "--get", "remote.origin.url").ConfigureAwait(false);
        var current = origin.Length > 0 ? Slug(origin) : string.Empty;

        // The rig checkout answers for itself; every other repo is where the estate layout puts it.
        var roots = new OrderedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var spec in specs)
        {
            var identity = Slug(spec.Repo);
            roots[identity] = identity == current ? checkout : scopes.ProjectDir(estateDir, spec.Name, spec.Repo);
        }

        var publications = bindings
            .Select(binding => new Publication(
                binding.Spec.Registry,
                Manifests.Canonical(binding.Spec.Registry, binding.Spec.Name),
                Slug(binding.Repo),
                $"config/managed-projects.json · {binding.Spec.Manifest}"))
            .ToList();
        var consumptions = new List<Consumption>();
        var projects = new List<GraphProject>();
        var dependencies = new List<Dependency>();
        foreach (var spec in specs)
        {
            var identity = Slug(spec.Repo);
            var local = roots[identity];
            var inventory = Directory.Exists(local) ? await Manifests.ReadAsync(git, paket, local, identity, listTimeout, cancellationToken).ConfigureAwait(false) : null;
            if (inventory is not null)
            {
                publications.AddRange(inventory.Publications);
                consumptions.AddRange(inventory.Consumptions);
                foreach (var reference in inventory.ProjectRefs)
                {
                    dependencies.AddRange(roots
                        .Where(upstream => upstream.Key != identity && PathResolution.IsUnder(reference.Target, PathResolution.Resolve(upstream.Value)))
                        .Select(upstream => new Dependency(upstream.Key, identity, "project", Path.GetFileName(reference.Target), "project reference", "runtime", reference.Evidence)));
                }
            }

            var provided = publications.Where(p => p.Repo == identity).Select(p => p.Package).Distinct().Order(StringComparer.Ordinal).ToList();
            projects.Add(new GraphProject(
                identity,
                spec.Name,
                spec.Description,
                spec.Domain,
                spec.Stack,
                spec.Enabled,
                inventory is { Scanned: true },
                inventory?.Paths.Count ?? 0,
                provided,
                inventory is null ? [Unscanned] : [.. inventory.Warnings]));
        }

        var publishers = publications
            .GroupBy(p => (p.Registry, p.Package))
            .Select(group => (group.Key, Repos: group.Select(p => p.Repo).Distinct().Order(StringComparer.Ordinal).ToList()))
            .ToList();
        var providers = publishers.Where(p => p.Repos.Count == 1).ToDictionary(p => p.Key, p => p.Repos[0]);
        dependencies.AddRange(consumptions
            .Where(c => providers.TryGetValue((c.Registry, c.Package), out var provider) && provider != c.Repo)
            .Select(c => new Dependency(providers[(c.Registry, c.Package)], c.Repo, c.Registry, c.Package, c.Requirement, c.Scope, c.Evidence))
            .Distinct()
            .OrderBy(d => d.Source, StringComparer.Ordinal)
            .ThenBy(d => d.Target, StringComparer.Ordinal)
            .ThenBy(d => d.Registry, StringComparer.Ordinal)
            .ThenBy(d => d.Package, StringComparer.Ordinal)
            .ThenBy(d => d.Scope, StringComparer.Ordinal)
            .ThenBy(d => d.Evidence, StringComparer.Ordinal)
            .ThenBy(d => d.Requirement, StringComparer.Ordinal));
        var warnings = publishers
            .Where(p => p.Repos.Count > 1)
            .OrderBy(p => p.Key.Registry, StringComparer.Ordinal)
            .ThenBy(p => p.Key.Package, StringComparer.Ordinal)
            .Select(p => $"Ambiguous publisher for {p.Key.Registry}:{p.Key.Package}; no connection was guessed.")
            .ToList();

        var known = projects.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in projects)
        {
            names[project.Name] = project.Id;
        }

        foreach (var (_, repo, dependsOn) in Declared(registryFile, overlayRegistryFile))
        {
            var target = Slug(repo);
            foreach (var upstream in dependsOn)
            {
                var source = names.TryGetValue(upstream, out var named) ? named : Slug(upstream);
                if (known.Contains(source) && known.Contains(target) && source != target)
                {
                    dependencies.Add(new Dependency(source, target, "declared", upstream, "declared dependency", "runtime", DeclaredEvidence));
                }
                else
                {
                    warnings.Add($"Unknown or self dependency {upstream} for {target}");
                }
            }
        }

        var sorted = dependencies
            .OrderBy(d => d.Source, StringComparer.Ordinal)
            .ThenBy(d => d.Target, StringComparer.Ordinal)
            .ThenBy(d => d.Registry, StringComparer.Ordinal)
            .ThenBy(d => d.Package, StringComparer.Ordinal)
            .ThenBy(d => d.Evidence, StringComparer.Ordinal)
            .ToList();
        var dag = Condensation.Condense(projects, sorted);
        var scannedAt = time.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'+00:00'", CultureInfo.InvariantCulture);
        return new ConnectivityGraph(projects, sorted, dag.Components, dag.Edges, scannedAt, warnings);
    }

    // Each registry project's repo and depends_on; the registry is tracked, so a malformed one is an error to fix.
    private static IReadOnlyList<(string Name, string Repo, IReadOnlyList<string> DependsOn)> Declared(string registryFile, string? overlayRegistryFile) =>
        OverlayRegistry.Read(overlayRegistryFile).OverActive(
            OverlayRegistry.Declared(registryFile, overlayRegistryFile, () => Declared(registryFile)),
            project => project.Name,
            entry => Declared(entry.Json, entry.Where));

    private static IReadOnlyList<(string Name, string Repo, IReadOnlyList<string> DependsOn)> Declared(string registryFile)
    {
        var projects = (JsonShape.Field(JsonFile.Parse(registryFile) as JsonObject, "projects") is { } declared ? JsonShape.AsArray(declared) : null)
            ?? throw new InvalidDataException($"{registryFile}: projects: expected a list");
        return [.. projects.Select((node, index) => Declared(node, $"{registryFile}: projects[{index}]"))];
    }

    private static (string Name, string Repo, IReadOnlyList<string> DependsOn) Declared(JsonNode? node, string where)
    {
        var project = node as JsonObject ?? throw new InvalidDataException($"{where}: expected an object");
        var repo = JsonShape.FieldText(project, "repo") ?? throw new InvalidDataException($"{where}.repo: expected a string");
        if (JsonShape.Field(project, "description") is { } description && JsonShape.AsText(description) is null)
        {
            throw new InvalidDataException($"{where}.description: expected a string");
        }

        IReadOnlyList<string> dependsOn = JsonShape.Field(project, "depends_on") switch
        {
            null => [],
            var declared when JsonShape.AsArray(declared) is { } list =>
                [.. list.Select(item => JsonShape.AsText(item) ?? throw new InvalidDataException($"{where}.depends_on: expected strings"))],
            _ => throw new InvalidDataException($"{where}.depends_on: expected a list"),
        };
        return (JsonShape.FieldText(project, "name") ?? repo, repo, dependsOn);
    }
}
