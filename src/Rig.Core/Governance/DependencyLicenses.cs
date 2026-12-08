using System.Text.Json;
using System.Text.Json.Nodes;
using Rig.Core.Processes;

namespace Rig.Core.Governance;

/// <summary>One place a package is installed: a workspace importer, and whether it is in that importer's production tree.</summary>
/// <param name="Importer">The importer's package name, or its path when it has none.</param>
/// <param name="Published">False when the importer is <c>private</c>: nothing publishes it, though it may be deployed.</param>
/// <param name="Production">Whether the package is in the importer's production tree.</param>
public sealed record DependencyUse(string Importer, bool Published, bool Production);

/// <summary>A dependency, one per name and reported licence.</summary>
/// <param name="Ecosystem">Its ecosystem, such as <c>npm</c>.</param>
/// <param name="Name">Its package name.</param>
/// <param name="License">The licence string it reports.</param>
/// <param name="Versions">The versions installed.</param>
/// <param name="Uses">Where it is installed.</param>
public sealed record DependencyPackage(string Ecosystem, string Name, string License, IReadOnlyList<string> Versions, IReadOnlyList<DependencyUse> Uses)
{
    /// <summary><c>shipped</c> when any importer has it in its production tree, else <c>tooling</c>.</summary>
    public string Context => Uses.Any(u => u.Production) ? LicenseContexts.Shipped : LicenseContexts.Tooling;

    /// <summary>Whether a published importer ships it, so no exception can call it tooling: npm installs it for every consumer.</summary>
    public bool ShippedByPublished => Uses.Any(u => u.Production && u.Published);
}

/// <summary>How reading one ecosystem went.</summary>
public enum EcosystemStatus
{
    /// <summary>Read; its packages are evaluated.</summary>
    Read,

    /// <summary>Present, but rig cannot read its licences yet. Reported, not failed.</summary>
    Unsupported,

    /// <summary>Present, but reading it failed. The audit is incomplete.</summary>
    Unreadable,
}

/// <summary>One ecosystem in a repo and the packages read from it.</summary>
/// <param name="Ecosystem">Its name: <c>npm</c>, <c>nuget</c> or <c>python</c>.</param>
/// <param name="Tool">What read it, or would: <c>pnpm</c>, <c>npm</c>, <c>dotnet</c>.</param>
/// <param name="Status">Whether it was read.</param>
/// <param name="Detail">Why not, or what was read.</param>
/// <param name="Packages">The packages, when read.</param>
public sealed record EcosystemScan(string Ecosystem, string Tool, EcosystemStatus Status, string Detail, IReadOnlyList<DependencyPackage> Packages);

/// <summary>What happened to one package.</summary>
public enum DependencyOutcome
{
    /// <summary>The policy allows it.</summary>
    Allowed,

    /// <summary>A named exception allows it.</summary>
    Excepted,

    /// <summary>Nothing allows it.</summary>
    Violation,
}

/// <summary>One package's verdict.</summary>
/// <param name="Package">The package.</param>
/// <param name="Context">The context it was judged in: its own, or <c>tooling</c> when an exception says a private app's copy is not served.</param>
/// <param name="Ruling">What the policy says about its licence in that context.</param>
/// <param name="Outcome">Allowed, excepted or a violation.</param>
/// <param name="Exception">The exception that names it, if any.</param>
/// <param name="Detail">Why it is a violation, or what the exception did.</param>
public sealed record DependencyVerdict(
    DependencyPackage Package, string Context, LicenseRuling Ruling, DependencyOutcome Outcome, LicenseWaiver? Exception, string? Detail);

/// <summary>An exception and the packages it named in one repo.</summary>
/// <param name="Exception">The exception.</param>
/// <param name="Packages">The <c>name@version</c>s it named, sorted.</param>
/// <param name="Needed">Whether any of them needed it: without it they would be violations.</param>
public sealed record ExceptionMatch(LicenseWaiver Exception, IReadOnlyList<string> Packages, bool Needed);

/// <summary>The exceptions that matched nothing in a run.</summary>
/// <param name="Stale">Unmatched, though their ecosystem was read everywhere it was found: safe to remove.</param>
/// <param name="Undetermined">Unmatched, but their ecosystem was not read, or not read everywhere: they may yet match.</param>
public sealed record StaleExceptions(IReadOnlyList<LicenseWaiver> Stale, IReadOnlyList<LicenseWaiver> Undetermined);

/// <summary>A repo's dependency licence audit.</summary>
/// <param name="Repo">Its <c>owner/name</c>, or folder name.</param>
/// <param name="Ecosystems">What was found and read.</param>
/// <param name="Verdicts">One per package, sorted by ecosystem then name.</param>
/// <param name="Matches">The exceptions that named a package here, in policy order.</param>
public sealed record DependencyLicenseReport(string Repo, IReadOnlyList<EcosystemScan> Ecosystems, IReadOnlyList<DependencyVerdict> Verdicts, IReadOnlyList<ExceptionMatch> Matches)
{
    /// <summary>The packages nothing allows.</summary>
    public IReadOnlyList<DependencyVerdict> Violations => [.. Verdicts.Where(v => v.Outcome == DependencyOutcome.Violation)];

    /// <summary>Whether an ecosystem could not be read, so the audit is incomplete.</summary>
    public bool Incomplete => Ecosystems.Any(e => e.Status == EcosystemStatus.Unreadable);

    /// <summary>Whether no ecosystem was read at all (none found, or only unsupported ones): nothing was audited.</summary>
    public bool Unaudited => !Incomplete && Ecosystems.All(e => e.Status != EcosystemStatus.Read);

    /// <summary>The verdict word: <c>violation</c>, <c>incomplete</c>, <c>unaudited</c> or <c>pass</c>.</summary>
    public string Verdict => Violations.Count > 0 ? "violation" : Incomplete ? "incomplete" : Unaudited ? "unaudited" : "pass";
}

/// <summary>
/// Audits a repo's dependency licences against <see cref="LicensePolicy"/>: finds its ecosystems, reads each package's
/// licence and whether it ships, and judges it. The pure half (<see cref="Evaluate"/>, <see cref="Inventory"/>) takes
/// packages; <see cref="ScanAsync"/> reads them through <see cref="IProc"/>.
/// </summary>
public static class DependencyLicenses
{
    /// <summary>The inventory's schema id.</summary>
    public const string InventorySchema = "rig.dependency-license-inventory";

    /// <summary>The inventory's schema version: bump it when a field changes meaning or goes away.</summary>
    public const int InventorySchemaVersion = 1;

    private const string NoLicenses = "No licenses in packages found";

    private static readonly TimeSpan PnpmTimeout = TimeSpan.FromMinutes(2);

    private static readonly string[] NuGetMarkers = ["*.sln", "*.slnx", "*.csproj", "*.fsproj", "Directory.Packages.props", "paket.dependencies"];

    /// <summary>
    /// The ecosystems in <paramref name="repoPath"/>, read where rig can. pnpm (a <c>pnpm-lock.yaml</c> at the root) is
    /// read per workspace importer with <c>pnpm licenses list</c>, with and without <c>--prod</c>; npm and yarn lockfiles,
    /// NuGet and Python are reported as not yet supported.
    /// </summary>
    public static async Task<IReadOnlyList<EcosystemScan>> ScanAsync(IProc proc, string repoPath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proc);
        var scans = new List<EcosystemScan>();
        if (File.Exists(Path.Join(repoPath, "pnpm-lock.yaml")))
        {
            scans.Add(await ReadPnpmAsync(proc, repoPath, cancellationToken).ConfigureAwait(false));
        }
        else if (File.Exists(Path.Join(repoPath, "package-lock.json")) || File.Exists(Path.Join(repoPath, "yarn.lock")))
        {
            scans.Add(new("npm", "npm", EcosystemStatus.Unsupported, "npm and yarn lockfiles are not yet supported; only pnpm is read", []));
        }
        else if (File.Exists(Path.Join(repoPath, "package.json")))
        {
            scans.Add(new("npm", "pnpm", EcosystemStatus.Unreadable, "package.json without a lockfile: install to produce pnpm-lock.yaml", []));
        }

        if (NuGetMarkers.Any(pattern => Directory.EnumerateFiles(repoPath, pattern, SearchOption.TopDirectoryOnly).Any())
            || (Directory.Exists(Path.Join(repoPath, "src")) && Directory.EnumerateFiles(Path.Join(repoPath, "src"), "*.?sproj", SearchOption.AllDirectories).Any()))
        {
            scans.Add(new("nuget", "dotnet", EcosystemStatus.Unsupported, "NuGet licences are not yet supported: rig has no reader for package licence metadata", []));
        }

        if (File.Exists(Path.Join(repoPath, "pyproject.toml")))
        {
            scans.Add(new("python", "uv", EcosystemStatus.Unsupported, "Python licences are not yet supported", []));
        }

        return scans;
    }

    /// <summary>
    /// Judges every package in <paramref name="scans"/> against <paramref name="policy"/>. An exception names a package
    /// by ecosystem, name glob and reported licence; a <c>shipped</c> exception covers either context, a <c>tooling</c>
    /// one covers tooling, and also a private app's production copy (judged as tooling), but never a package a published
    /// importer ships.
    /// </summary>
    public static DependencyLicenseReport Evaluate(string repo, LicensePolicy policy, IReadOnlyList<EcosystemScan> scans)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(scans);
        var verdicts = new List<DependencyVerdict>();
        var named = policy.Exceptions.ToDictionary(e => e, _ => (Packages: new SortedSet<string>(StringComparer.Ordinal), Needed: false));
        var packages = scans.SelectMany(s => s.Packages)
            .OrderBy(p => p.Ecosystem, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.License, StringComparer.Ordinal);
        foreach (var package in packages)
        {
            var detected = package.Context;
            var own = policy.Judge(package.Name, package.License, detected);
            // An exception that names the package but cannot cover its context must not shadow a later one that can.
            var naming = policy.Exceptions.Where(e => e.Names(package.Ecosystem, package.Name, package.License)).ToList();
            var exception = naming.FirstOrDefault(e => Covers(e, package, detected)) ?? naming.FirstOrDefault();
            if (exception is null)
            {
                verdicts.Add(own.Status == LicenseStatus.Allowed
                    ? new(package, detected, own, DependencyOutcome.Allowed, null, null)
                    : new(package, detected, own, DependencyOutcome.Violation, null, own.Detail));
                continue;
            }

            var entry = named[exception];
            foreach (var version in package.Versions)
            {
                _ = entry.Packages.Add($"{package.Name}@{version}");
            }

            var covers = Covers(exception, package, detected);
            var context = exception.Context == LicenseContexts.Tooling && covers ? LicenseContexts.Tooling : detected;
            var ruling = context == detected ? own : policy.Judge(package.Name, package.License, context);
            DependencyVerdict verdict;
            if (!covers)
            {
                var importers = string.Join(", ", package.Uses.Where(u => u.Production && u.Published).Select(u => u.Importer).Distinct().Order(StringComparer.Ordinal));
                verdict = own.Status == LicenseStatus.Allowed
                    ? new(package, detected, own, DependencyOutcome.Allowed, exception, null)
                    : new(package, detected, own, DependencyOutcome.Violation, exception, $"{own.Detail}; the tooling exception cannot cover it: published {importers} ships it");
            }
            else if (ruling.Status == LicenseStatus.Forbidden)
            {
                verdict = new(package, context, ruling, DependencyOutcome.Violation, exception, $"{ruling.Detail}; no exception can approve it");
            }
            else if (ruling.Status == LicenseStatus.Allowed && own.Status == LicenseStatus.Allowed)
            {
                verdict = new(package, context, ruling, DependencyOutcome.Allowed, exception, null);
            }
            else
            {
                entry.Needed = true;
                var moved = context != detected ? $"judged as {context}, not {detected}: " : string.Empty;
                verdict = new(package, context, ruling, DependencyOutcome.Excepted, exception, $"{moved}{exception.Reason}");
            }

            named[exception] = entry;
            verdicts.Add(verdict);
        }

        var matches = policy.Exceptions
            .Where(e => named[e].Packages.Count > 0)
            .Select(e => new ExceptionMatch(e, [.. named[e].Packages], named[e].Needed))
            .ToList();
        return new(repo, scans, verdicts, matches);

        static bool Covers(LicenseWaiver exception, DependencyPackage package, string detected) =>
            exception.Context == LicenseContexts.Shipped || detected == LicenseContexts.Tooling || !package.ShippedByPublished;
    }

    /// <summary>
    /// The exceptions in <paramref name="policy"/> that named no package in any of <paramref name="reports"/>. One whose
    /// ecosystem no report read, or that some report could not read or does not yet support (an npm or yarn lockfile
    /// beside pnpm ones), is not stale but undetermined: the package may be there, unseen.
    /// </summary>
    public static StaleExceptions Stale(LicensePolicy policy, IReadOnlyList<DependencyLicenseReport> reports)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(reports);
        var used = reports.SelectMany(r => r.Matches).Select(m => m.Exception).ToHashSet();
        var scans = reports.SelectMany(r => r.Ecosystems).ToList();
        bool Settled(string ecosystem) =>
            scans.Any(s => string.Equals(s.Ecosystem, ecosystem, StringComparison.OrdinalIgnoreCase))
            && scans.Where(s => string.Equals(s.Ecosystem, ecosystem, StringComparison.OrdinalIgnoreCase)).All(s => s.Status == EcosystemStatus.Read);
        var unmatched = policy.Exceptions.Where(e => !used.Contains(e)).ToList();
        return new([.. unmatched.Where(e => Settled(e.Ecosystem))], [.. unmatched.Where(e => !Settled(e.Ecosystem))]);
    }

    /// <summary>The exceptions whose <c>review_by</c> is before <paramref name="today"/>.</summary>
    public static IReadOnlyList<LicenseWaiver> Overdue(LicensePolicy policy, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return [.. policy.Exceptions.Where(e => e.ReviewBy is { } date && date < today)];
    }

    /// <summary>
    /// The inventory a per-commit tool diffs: per repo and context, the licences in use with package counts, the
    /// exceptions that matched, and, across all of <paramref name="reports"/>, the exceptions that matched nothing.
    /// Everything is sorted ordinally and carries no paths or times, so two runs over the same tree are byte-identical.
    /// </summary>
    public static JsonObject Inventory(LicensePolicy policy, IReadOnlyList<DependencyLicenseReport> reports)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(reports);
        var stale = Stale(policy, reports);
        return new JsonObject
        {
            ["schema"] = InventorySchema,
            ["schema_version"] = InventorySchemaVersion,
            ["policy_version"] = policy.Version,
            ["repos"] = new JsonArray([.. reports.OrderBy(r => r.Repo, StringComparer.Ordinal).Select(JsonNode (r) => RepoInventory(r))]),
            ["stale_exceptions"] = new JsonArray([.. stale.Stale.Select(JsonNode (e) => ExceptionJson(e))]),
            ["undetermined_exceptions"] = new JsonArray([.. stale.Undetermined.Select(JsonNode (e) => ExceptionJson(e))]),
        };
    }

    /// <summary>The full report as JSON: ecosystems, every verdict, the exceptions matched.</summary>
    public static JsonObject ToJson(DependencyLicenseReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new JsonObject
        {
            ["repo"] = report.Repo,
            ["verdict"] = report.Verdict,
            ["ecosystems"] = new JsonArray([.. report.Ecosystems.Select(JsonNode (e) => EcosystemJson(e))]),
            ["packages"] = new JsonArray([.. report.Verdicts.Select(JsonNode (v) => new JsonObject
            {
                ["ecosystem"] = v.Package.Ecosystem,
                ["name"] = v.Package.Name,
                ["versions"] = Strings(v.Package.Versions),
                ["license"] = v.Package.License,
                ["context"] = v.Context,
                ["detected_context"] = v.Package.Context,
                ["tier"] = v.Ruling.Tier,
                ["outcome"] = Outcome(v.Outcome),
                ["exception"] = v.Exception?.Key,
                ["detail"] = v.Detail,
                ["importers"] = Strings(v.Package.Uses.Select(u => u.Importer).Distinct()),
            })]),
            ["exceptions"] = new JsonArray([.. report.Matches.Select(JsonNode (m) => MatchJson(m))]),
        };
    }

    /// <summary>The outcome as the JSON spells it.</summary>
    public static string Outcome(DependencyOutcome outcome) => outcome switch
    {
        DependencyOutcome.Allowed => "allowed",
        DependencyOutcome.Excepted => "excepted",
        _ => "violation",
    };

    /// <summary>The licence strings in <paramref name="json"/>, the output of <c>pnpm licenses list --json</c>, by package name.</summary>
    public static IReadOnlyList<(string Name, string License, IReadOnlyList<string> Versions)> ParsePnpmLicenses(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var text = json.Trim();
        if (text.Length == 0 || text.StartsWith(NoLicenses, StringComparison.Ordinal))
        {
            return [];
        }

        var found = new List<(string, string, IReadOnlyList<string>)>();
        if (JsonNode.Parse(text) is not JsonObject byLicense)
        {
            throw new JsonException("pnpm licenses list did not return an object");
        }

        foreach (var (license, list) in byLicense)
        {
            foreach (var item in list?.AsArray() ?? [])
            {
                if (item?["name"]?.GetValue<string>() is not { Length: > 0 } name)
                {
                    continue;
                }

                var reported = item["license"]?.GetValue<string>() is { Length: > 0 } own ? own : license;
                IReadOnlyList<string> versions = [.. (item["versions"]?.AsArray() ?? []).Select(v => v?.GetValue<string>()).OfType<string>()];
                found.Add((name, reported, versions));
            }
        }

        return found;
    }

    private static async Task<EcosystemScan> ReadPnpmAsync(IProc proc, string repoPath, CancellationToken cancellationToken)
    {
        static EcosystemScan Unreadable(string detail) => new("npm", "pnpm", EcosystemStatus.Unreadable, detail, []);
        if (!Directory.Exists(Path.Join(repoPath, "node_modules")))
        {
            return Unreadable("node_modules is missing: run `pnpm install` first (pnpm reports no licences rather than failing)");
        }

        var importers = new List<(string? Filter, string Name, bool Published, string Path)>();
        if (!File.Exists(Path.Join(repoPath, "pnpm-workspace.yaml")))
        {
            // No workspace: the root is the only importer. `pnpm ls --recursive` would wander into nested packages
            // (a scratch copy under temp/, say), and a --filter by name could match one of them.
            var (name, published) = Manifest(repoPath);
            importers.Add((null, name ?? ".", published, repoPath));
        }
        else
        {
            var listed = await RunPnpmAsync(proc, repoPath, ["pnpm", "ls", "--recursive", "--depth", "-1", "--json"], cancellationToken).ConfigureAwait(false);
            if (!listed.Ok)
            {
                return Unreadable($"`pnpm ls` failed: {FirstLine(listed)}");
            }

            try
            {
                foreach (var item in JsonValues(listed.Out).SelectMany(v => v.AsArray()).OfType<JsonObject>())
                {
                    var path = item["path"]?.GetValue<string>() ?? repoPath;
                    var relative = Path.GetRelativePath(repoPath, path).Replace('\\', '/');
                    var named = item["name"]?.GetValue<string>() is { Length: > 0 } given ? given : null;
                    importers.Add((named ?? $"./{relative}", named ?? relative, item["private"]?.GetValue<bool>() is not true, path));
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
            {
                return Unreadable($"`pnpm ls` output did not parse: {e.Message}");
            }
        }

        var byKey = new Dictionary<(string Name, string License), (SortedSet<string> Versions, List<DependencyUse> Uses)>();
        foreach (var importer in importers.OrderBy(i => i.Name, StringComparer.Ordinal))
        {
            IReadOnlyList<(string Name, string License, IReadOnlyList<string> Versions)> production;
            IReadOnlyList<(string Name, string License, IReadOnlyList<string> Versions)> everything;
            string[] filter = importer.Filter is { } f ? ["--filter", f] : [];
            var prodRun = await RunPnpmAsync(proc, repoPath, ["pnpm", "--silent", .. filter, "licenses", "list", "--prod", "--json"], cancellationToken).ConfigureAwait(false);
            var allRun = await RunPnpmAsync(proc, repoPath, ["pnpm", "--silent", .. filter, "licenses", "list", "--json"], cancellationToken).ConfigureAwait(false);
            if (!prodRun.Ok || !allRun.Ok)
            {
                return Unreadable($"`pnpm licenses list` failed for {importer.Name}: {FirstLine(prodRun.Ok ? allRun : prodRun)}");
            }

            try
            {
                production = ParsePnpmLicenses(prodRun.Out);
                everything = ParsePnpmLicenses(allRun.Out);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
            {
                return Unreadable($"`pnpm licenses list` output for {importer.Name} did not parse: {e.Message}");
            }

            if (everything.Count == 0 && DeclaresDependencies(importer.Path))
            {
                return Unreadable($"{importer.Name} declares dependencies but pnpm listed none: is it installed?");
            }

            var shipped = production.Select(p => (p.Name, p.License)).ToHashSet();
            foreach (var (name, license, versions) in everything.Concat(production.Where(p => !everything.Any(e => e.Name == p.Name && e.License == p.License))))
            {
                if (!byKey.TryGetValue((name, license), out var entry))
                {
                    entry = (new SortedSet<string>(StringComparer.Ordinal), []);
                    byKey[(name, license)] = entry;
                }

                entry.Versions.UnionWith(versions);
                entry.Uses.Add(new(importer.Name, importer.Published, shipped.Contains((name, license))));
            }
        }

        var packages = byKey
            .Select(kv => new DependencyPackage("npm", kv.Key.Name, kv.Key.License, [.. kv.Value.Versions], kv.Value.Uses))
            .OrderBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.License, StringComparer.Ordinal)
            .ToList();
        return new("npm", "pnpm", EcosystemStatus.Read, $"{importers.Count} importer(s), {packages.Count} package(s)", packages);
    }

    private static Task<Ran> RunPnpmAsync(IProc proc, string repoPath, string[] argv, CancellationToken cancellationToken) =>
        proc.RunAsync(new ProcRequest(argv) { WorkingDirectory = repoPath, Timeout = PnpmTimeout }, cancellationToken);

    private static string FirstLine(Ran ran) =>
        (ran.Err.Length > 0 ? ran.Err : ran.Out).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? $"exit {ran.Code}";

    // Every JSON value in text, one after another: pnpm prints one array per project tree it finds.
    private static List<JsonNode> JsonValues(string text)
    {
        var values = new List<JsonNode>();
        var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(text), new JsonReaderOptions { AllowMultipleValues = true });
        while (JsonNode.Parse(ref reader) is { } value)
        {
            values.Add(value);
            if (!reader.Read())
            {
                break;
            }
        }

        return values;
    }

    // The root package.json's name, and whether it can be published (it is not private).
    private static (string? Name, bool Published) Manifest(string directory)
    {
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(Path.Join(directory, "package.json")));
            var name = root?["name"] is JsonValue value && value.TryGetValue<string>(out var given) && given.Length > 0 ? given : null;
            return (name, root?["private"] is not JsonValue flag || !flag.TryGetValue<bool>(out var isPrivate) || !isPrivate);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return (null, true);
        }
    }

    private static bool DeclaresDependencies(string importerPath)
    {
        var manifest = Path.Join(importerPath, "package.json");
        if (!File.Exists(manifest))
        {
            return false;
        }

        try
        {
            var root = JsonNode.Parse(File.ReadAllText(manifest));
            return ((string[])["dependencies", "devDependencies", "optionalDependencies"]).Any(key => root?[key] is JsonObject { Count: > 0 });
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static JsonObject RepoInventory(DependencyLicenseReport report)
    {
        var contexts = new JsonObject();
        foreach (var context in LicenseContexts.All)
        {
            var inContext = report.Verdicts.Where(v => v.Context == context).ToList();
            contexts[context] = new JsonObject
            {
                ["packages"] = inContext.Count,
                ["licenses"] = new JsonArray([.. inContext
                    .GroupBy(v => v.Package.License, StringComparer.Ordinal)
                    .OrderBy(g => g.Key, StringComparer.Ordinal)
                    .Select(JsonNode (g) => new JsonObject
                    {
                        ["license"] = g.Key,
                        ["tier"] = g.First().Ruling.Tier,
                        ["packages"] = g.Count(),
                    })]),
            };
        }

        return new JsonObject
        {
            ["repo"] = report.Repo,
            ["verdict"] = report.Verdict,
            ["ecosystems"] = new JsonArray([.. report.Ecosystems.Select(JsonNode (e) => EcosystemJson(e))]),
            ["contexts"] = contexts,
            ["exceptions"] = new JsonArray([.. report.Matches.Select(JsonNode (m) => MatchJson(m))]),
            ["violations"] = new JsonArray([.. report.Violations.Select(JsonNode (v) => new JsonObject
            {
                ["ecosystem"] = v.Package.Ecosystem,
                ["package"] = v.Package.Name,
                ["license"] = v.Package.License,
                ["context"] = v.Context,
                ["tier"] = v.Ruling.Tier,
            })]),
        };
    }

    private static JsonObject EcosystemJson(EcosystemScan scan) => new()
    {
        ["ecosystem"] = scan.Ecosystem,
        ["tool"] = scan.Tool,
        ["status"] = scan.Status switch
        {
            EcosystemStatus.Read => "read",
            EcosystemStatus.Unsupported => "unsupported",
            _ => "unreadable",
        },
        ["detail"] = scan.Status == EcosystemStatus.Read ? null : scan.Detail,
        ["packages"] = scan.Packages.Count,
    };

    private static JsonObject MatchJson(ExceptionMatch match)
    {
        var json = ExceptionJson(match.Exception);
        json["needed"] = match.Needed;
        json["matched"] = Strings(match.Packages);
        return json;
    }

    private static JsonObject ExceptionJson(LicenseWaiver exception) => new()
    {
        ["ecosystem"] = exception.Ecosystem,
        ["package"] = exception.Package,
        ["license"] = exception.License,
        ["context"] = exception.Context,
        ["review_by"] = exception.ReviewBy?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
    };

    private static JsonArray Strings(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode?)v)]);
}
