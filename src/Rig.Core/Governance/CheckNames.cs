using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Rig.Core.Markup;
using Rig.Core.Text;

namespace Rig.Core.Governance;

/// <summary>
/// The check names a repo's workflows report on a pull request, read off the YAML on disk. A required status check is a
/// contract between the workflows and the ruleset, and nothing in GitHub connects the two halves; see
/// docs/repo-governance/required-checks.md.
/// </summary>
public static partial class CheckNames
{
    /// <summary>The most words a check name may have.</summary>
    public const int MaxCheckNameWords = 2;

    /// <summary>
    /// The shared lexicon, in order: one canonical name per common developer task, so the same job answers to the same
    /// string in every repo. Add to it rather than inventing a synonym.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> PreferredCheckNames { get; } =
    [
        new("ci", "Aggregate gate — passes only if every other job passed"),
        new("pr-checks", "Pull request validation suite (common aggregate name)"),
        new("pr_checks", "Pull request validation suite"),
        new("build", "Compile, bundle or package the artefact"),
        new("typecheck", "Static type checking (tsc, pyright, mypy)"),
        new("codegen", "Generated output still matches the source it is generated from"),
        new("test", "The default test suite (unit tests, when there is only one suite)"),
        new("tests", "The default test suite (common plural alias for test)"),
        new("unit", "Unit tests, when split out from other suites"),
        new("e2e", "End-to-end tests through the real interface"),
        new("visual", "Visual regression / screenshot comparison"),
        new("smoke", "Post-deploy sanity check against a running deployment"),
        new("regression", "Full suite before merge — a commit status, pending until the PR is labelled ready-to-merge"),
        new("bench", "Performance benchmarks"),
        new("benchmark", "Performance benchmarks (common alias for bench)"),
        new("coverage", "Coverage thresholds and reporting"),
        new("lint", "Static analysis and style rules"),
        new("format", "Formatting check (prettier, ruff format, dotnet format)"),
        new("a11y", "Accessibility audit"),
        new("contrast", "Colour contrast of token pairs"),
        new("tokens", "Design token drift — generated CSS matches its source"),
        new("deps", "Dependency hygiene — unused, unlisted, misplaced, unpinned"),
        new("security", "Vulnerability, secret and SAST scanning"),
        new("licenses", "Licence policy compliance"),
        new("action_shas", "GitHub Actions pinned to 40-character commit SHAs"),
        new("docs", "Documentation build or link check"),
        new("pr_title", "Pull request title convention (Conventional Commits)"),
        new("pr-title", "Pull request title convention (hyphenated alias)"),
        new("publish", "Publish a package or image to a registry"),
        new("release", "Cut a release — tag, changelog, artefacts"),
        new("deploy", "Deploy to an environment"),
        new("migrate", "Database migration check"),
    ];

    private static readonly HashSet<string> Lexicon = [.. PreferredCheckNames.Select(pair => pair.Key)];

    /// <summary>Warnings about a check name's shape; empty when it conforms.</summary>
    public static IReadOnlyList<string> LintCheckName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var warnings = new List<string>();
        if (Lexicon.Contains(name))
        {
            return warnings;
        }

        if (!string.Equals(name, name.ToLowerInvariant(), StringComparison.Ordinal))
        {
            warnings.Add("not all lowercase");
        }

        // Anything not alphanumeric or an underscore is a separator someone chose instead of snake_case.
        var stray = name.EnumerateRunes().Where(rune => !Rune.IsLetterOrDigit(rune) && rune.Value != '_').Distinct().Order().ToList();
        if (stray.Count > 0)
        {
            warnings.Add($"not snake_case — separators/punctuation {string.Join(' ', stray.Select(rune => QuotedText.Str(rune.ToString())))}");
        }

        var words = Words(name);
        if (words.Count > MaxCheckNameWords)
        {
            warnings.Add(string.Create(CultureInfo.InvariantCulture, $"{words.Count} words, at most {MaxCheckNameWords} allowed"));
        }

        if (warnings.Count == 0 && !CheckNameShape().IsMatch(name))
        {
            warnings.Add("does not match lowercase snake_case of at most two words");
        }

        if (SuggestPreferredName(name) is { } suggestion)
        {
            warnings.Add($"not in the preferred lexicon — did you mean {QuotedText.Str(suggestion)}?");
        }
        else if (warnings.Count == 0)
        {
            warnings.Add("not in the preferred lexicon (allowed, but prefer a listed name)");
        }

        return warnings;
    }

    /// <summary>
    /// The closest lexicon entry to a name, or null: matched on its words rather than the whole string, because the
    /// names this repairs are sentences (<c>Storybook &amp; Visual Regression</c> contains <c>visual</c>).
    /// </summary>
    public static string? SuggestPreferredName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var words = Words(name).Select(word => word.ToLowerInvariant()).ToList();
        if (words.Count == 0)
        {
            return null;
        }

        foreach (var joined in new[] { string.Join('_', words), string.Join('-', words) })
        {
            if (Lexicon.Contains(joined))
            {
                return joined;
            }
        }

        // Where both "tests" and "coverage" appear, prefer "coverage".
        if (words.Contains("coverage"))
        {
            return "coverage";
        }

        return words.FirstOrDefault(Lexicon.Contains) ?? words.Select(CloseMatch).FirstOrDefault(match => match is not null);
    }

    /// <summary>
    /// A repo's required check names against its workflows on disk (drift, an error) and against the lexicon (shape, a
    /// warning). See docs/repo-governance/required-checks.md.
    /// </summary>
    public static CheckNamesResult Inspect(string repoPath, string repo, RepoPolicies policies)
    {
        ArgumentNullException.ThrowIfNull(policies);
        var required = policies.RequiredChecks(repo);
        var declared = DiscoverPrCheckNames(repoPath);
        if (declared.Count == 0)
        {
            return new("no_pr_workflows", required, declared, [], [], required.Count > 0, true);
        }

        IReadOnlyList<string> missing = [.. required.Where(name => !declared.ContainsKey(name))];
        var warnings = new List<KeyValuePair<string, IReadOnlyList<string>>>();
        foreach (var name in required.Distinct())
        {
            if (LintCheckName(name) is { Count: > 0 } warns)
            {
                warnings.Add(new(name, warns));
            }
        }

        var status = missing.Count > 0 ? "drift" : warnings.Count > 0 ? "warn" : "aligned";
        return new(status, required, declared, missing, warnings, required.Count > 0, missing.Count == 0);
    }

    private static List<string> Words(string name) => [.. NonWord().Split(name).Where(word => word.Length > 0)];

    // difflib.get_close_matches(word, lexicon, n=1, cutoff=0.8): the best ratio, ties to the greater name.
    private static string? CloseMatch(string word)
    {
        const double cutoff = 0.8;
        string? best = null;
        var bestScore = 0.0;
        foreach (var candidate in PreferredCheckNames.Select(pair => pair.Key))
        {
            var score = 2.0 * Matched(candidate, 0, candidate.Length, word, 0, word.Length) / (candidate.Length + word.Length);
            if (score >= cutoff && (best is null || score > bestScore || (score == bestScore && string.CompareOrdinal(candidate, best) > 0)))
            {
                (best, bestScore) = (candidate, score);
            }
        }

        return best;
    }

    // The characters SequenceMatcher's matching blocks cover: the longest common run (earliest in a, then in b),
    // then the same on each side of it.
    private static int Matched(string a, int alo, int ahi, string b, int blo, int bhi)
    {
        var (besti, bestj, size) = (alo, blo, 0);
        var lengths = new int[bhi - blo + 1];
        for (var i = alo; i < ahi; i++)
        {
            var next = new int[bhi - blo + 1];
            for (var j = blo; j < bhi; j++)
            {
                if (a[i] != b[j])
                {
                    continue;
                }

                var k = next[j - blo + 1] = lengths[j - blo] + 1;
                if (k > size)
                {
                    (besti, bestj, size) = (i - k + 1, j - k + 1, k);
                }
            }

            lengths = next;
        }

        return size == 0
            ? 0
            : size + Matched(a, alo, besti, b, blo, bestj) + Matched(a, besti + size, ahi, b, bestj + size, bhi);
    }

    [GeneratedRegex("^[a-z][a-z0-9]*(?:[_-][a-z0-9]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex CheckNameShape();

    [GeneratedRegex("[^a-zA-Z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonWord();

    /// <summary>
    /// <c>{check name: "workflow file :: job id"}</c> for every job in a workflow triggered by <c>pull_request</c>: a
    /// job's <c>name:</c>, falling back to its id. A workflow's <c>env.STATUS_CONTEXT</c> counts too, as
    /// <c>"workflow file :: status"</c>: a commit status it posts. A file that does not parse is skipped, not fatal.
    /// </summary>
    public static IReadOnlyDictionary<string, string> DiscoverPrCheckNames(string repoPath) => CheckNamesOn(repoPath, "pull_request");

    /// <summary>
    /// The same names for the workflows triggered by <c>merge_group</c>: what can report on a merge queue's commit. A
    /// required check missing here never reports there, so the queue drops every PR when it times out. A job that calls a
    /// reusable workflow is left out: GitHub reports it as <c>"caller / called job"</c>, never under its own name.
    /// </summary>
    public static IReadOnlyDictionary<string, string> DiscoverMergeGroupCheckNames(string repoPath) => CheckNamesOn(repoPath, "merge_group", callers: false);

    private static Dictionary<string, string> CheckNamesOn(string repoPath, string trigger, bool callers = true)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (fileName, workflow) in WorkflowsOn(repoPath, trigger))
        {
            foreach (var job in Jobs(workflow).Where(job => callers || !CallsWorkflow(job.Body)))
            {
                _ = found.TryAdd(job.Name, $"{fileName} :: {job.Id}");
            }

            if (Lookup(workflow, "env") is YamlMap env && Lookup(env, "STATUS_CONTEXT") is YamlString { Text: { Length: > 0 } status })
            {
                _ = found.TryAdd(status, $"{fileName} :: status");
            }
        }

        return found;
    }

    /// <summary>
    /// The check names that fail when ls-lint does, in workflow file order: each <c>pull_request</c> job with a step that
    /// runs ls-lint (through <c>ls-lint/action</c>, the <c>ls-lint</c> command, or a root <c>package.json</c> script that
    /// runs it, such as <c>pnpm lint:fs</c>), then each job in the same
    /// workflow that <c>needs</c> one of those and still runs after a failure, as an aggregate gate does.
    /// </summary>
    /// <remarks>
    /// A dependent without <c>always()</c> or <c>!cancelled()</c> in its <c>if:</c> is skipped when ls-lint fails, and
    /// GitHub counts a skipped required check as passing, so it is not a gate. A gate that does run must also inspect
    /// <c>needs</c> in a failing step (such as <c>toJSON(needs)</c> or <c>needs.&lt;job&gt;.result</c>) to propagate a
    /// failed dependency.
    /// </remarks>
    public static IReadOnlyList<string> LsLintCheckNames(string repoPath) =>
    [
        .. WorkflowsOn(repoPath, "pull_request")
            .SelectMany(pair => FailWithLsLint([.. Jobs(pair.Workflow)], LsLintScripts(repoPath)))
            .Distinct(StringComparer.Ordinal),
    ];

    // The names of the jobs that run ls-lint, then of the gates that need them, widened until no job is added.
    private static IEnumerable<string> FailWithLsLint(IReadOnlyList<(string Id, string Name, YamlValue Body)> jobs, IReadOnlyList<string> scripts)
    {
        var linting = jobs.Where(job => Steps(job.Body).Any(step => FailsWithLsLint(step, scripts))).ToList();
        var failing = linting.Select(job => job.Id).ToHashSet(StringComparer.Ordinal);
        var gates = jobs.Where(job => RunsAfterFailure(job.Body) && PropagatesNeedFailure(job.Body)).ToList();
        var added = Widen(failing, gates);
        return [.. linting.Select(job => job.Name), .. added.Select(job => job.Name)];

        static List<(string Id, string Name, YamlValue Body)> Widen(HashSet<string> failing, List<(string Id, string Name, YamlValue Body)> gates)
        {
            var next = gates.Where(gate => !failing.Contains(gate.Id) && Needs(gate.Body).Any(failing.Contains)).ToList();
            return next.Count == 0
                ? []
                : [.. next, .. Widen([.. failing, .. next.Select(gate => gate.Id)], gates)];
        }
    }

    // A step's `uses:` or `run:` text: the action, the command (`ls-lint`, `pnpm exec ls-lint`, `pnpm dlx
    // @ls-lint/ls-lint`) or a package manager running one of the scripts that run it.
    private static bool RunsLsLint(string step, IReadOnlyList<string> scripts) =>
        step.Contains("ls-lint/action@", StringComparison.Ordinal)
        || LsLintPackageExec().IsMatch(step)
        || LsLintCommand().IsMatch(step)
        || scripts.Any(script => Regex.IsMatch(step, $@"\b(?:pnpm|npm|yarn|bun)(?:\s+run)?\s+{Regex.Escape(script)}(?![\w:-])", RegexOptions.CultureInvariant));

    // The root package.json scripts whose command runs ls-lint without `--warn`; none when there is no readable package.json.
    private static IReadOnlyList<string> LsLintScripts(string repoPath)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(Path.Join(repoPath, "package.json")))?["scripts"] is JsonObject scripts
                ? [.. scripts.Where(pair => pair.Value is JsonValue value
                    && value.TryGetValue<string>(out var command)
                    && LsLintCommand().IsMatch(command)
                    && !command.Contains("--warn", StringComparison.Ordinal)).Select(pair => pair.Key)]
                : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    // `ls-lint` as a command word, not part of `ls-lint/action` or `@ls-lint/ls-lint`.
    [GeneratedRegex(@"(?<![\w@/.-])ls-lint(?![\w/.-])", RegexOptions.CultureInvariant)]
    private static partial Regex LsLintCommand();

    // Package runners executing `@ls-lint/ls-lint` (not `npm install @ls-lint/ls-lint`).
    [GeneratedRegex(@"\b(?:pnpm\s+dlx|npx|bunx|yarn\s+dlx)\b[^\n]*@ls-lint/ls-lint\b", RegexOptions.CultureInvariant)]
    private static partial Regex LsLintPackageExec();

    // Whether a job's `if:` keeps it running after a job it needs fails: `always()`, or `!cancelled()`.
    private static bool RunsAfterFailure(YamlValue job) =>
        job is YamlMap body
        && Lookup(body, "if") is YamlString { Text: var condition }
        && RunsAfterFailureCondition().IsMatch(condition);

    [GeneratedRegex(@"(?:!\s*cancelled\(\)|\balways\(\))", RegexOptions.CultureInvariant)]
    private static partial Regex RunsAfterFailureCondition();

    // Whether a gate job has a failing step (or job env + step) that inspects `needs` (e.g. `toJSON(needs)` or `needs.*.result`).
    private static bool PropagatesNeedFailure(YamlValue job)
    {
        var steps = Steps(job).Where(step => !IsTrue(Lookup(step, "continue-on-error"))).ToList();
        if (steps.Count == 0)
        {
            return false;
        }

        if (job is YamlMap body && Lookup(body, "env") is { } jobEnv && ReferencesNeeds(jobEnv))
        {
            return true;
        }

        return steps.Any(step =>
            ((IEnumerable<YamlValue?>)[Lookup(step, "run"), Lookup(step, "env"), Lookup(step, "with"), Lookup(step, "if")])
            .Any(value => value is not null && ReferencesNeeds(value)));

        static bool ReferencesNeeds(YamlValue value) => value switch
        {
            YamlString { Text: var text } => NeedsReference().IsMatch(text),
            YamlMap map => map.Entries.Any(entry => ReferencesNeeds(entry.Value)),
            YamlList list => list.Items.Any(ReferencesNeeds),
            _ => false,
        };
    }

    [GeneratedRegex(@"\btoJSON\s*\(\s*needs\s*\)|\bneeds\.", RegexOptions.CultureInvariant)]
    private static partial Regex NeedsReference();

    // The job ids a job's `needs:` names, as a list or a single id.
    private static IEnumerable<string> Needs(YamlValue job) =>
        job is YamlMap body
            ? Lookup(body, "needs") switch
            {
                YamlList ids => ids.Items.Select(KeyText),
                YamlString id => [id.Text],
                _ => [],
            }
            : [];

    // The workflows triggered by an event, by file name in ordinal order. Unreadable folders and files name none.
    private static IEnumerable<(string FileName, YamlMap Workflow)> WorkflowsOn(string repoPath, string trigger)
    {
        var workflows = Path.Join(repoPath, ".github", "workflows");
        if (!Directory.Exists(workflows))
        {
            return [];
        }

        List<string> files;
        try
        {
            files = [.. Directory.EnumerateFiles(workflows).Where(file => IsWorkflowName(Path.GetFileName(file))).Order(StringComparer.Ordinal)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return files
            .Select(file => (FileName: Path.GetFileName(file), Workflow: Load(file)))
            .Where(pair => pair.Workflow is not null && Lookup(pair.Workflow, "jobs") is YamlMap && Triggers(pair.Workflow).Contains(trigger))
            .Select(pair => (pair.FileName, pair.Workflow!));
    }

    // Each job: its id, its check name (`name:`, else the id) and its body.
    private static IEnumerable<(string Id, string Name, YamlValue Body)> Jobs(YamlMap workflow) =>
        ((YamlMap)Lookup(workflow, "jobs")!).Entries.Select(entry =>
        {
            var id = KeyText(entry.Key);
            return (id, entry.Value is YamlMap body && Lookup(body, "name") is YamlString { Text: var named } ? named : id, entry.Value);
        });

    // Whether a job calls a reusable workflow instead of running steps.
    private static bool CallsWorkflow(YamlValue job) => job is YamlMap body && Lookup(body, "uses") is not null;

    // A job's steps.
    private static IEnumerable<YamlMap> Steps(YamlValue job) =>
        job is YamlMap body && Lookup(body, "steps") is YamlList steps ? steps.Items.OfType<YamlMap>() : [];

    // Whether a step runs ls-lint and fails the job when it finds a violation: not with `continue-on-error`, the
    // action's `warn` input, or `--warn`, which all let violations through.
    private static bool FailsWithLsLint(YamlMap step, IReadOnlyList<string> scripts)
    {
        var text = ((IEnumerable<YamlValue?>)[Lookup(step, "uses"), Lookup(step, "run")]).OfType<YamlString>().Select(value => value.Text).ToList();
        var warns = IsTrue(Lookup(step, "continue-on-error"))
            || (Lookup(step, "with") is YamlMap inputs && IsTrue(Lookup(inputs, "warn")))
            || text.Any(value => value.Contains("--warn", StringComparison.Ordinal));
        return !warns && text.Any(value => RunsLsLint(value, scripts));
    }

    private static bool IsTrue(YamlValue? value) =>
        value is YamlScalar { Rendered: "True" } || value is YamlString { Text: "true" or "True" };

    // The two extensions GitHub loads workflows from.
    private static bool IsWorkflowName(string name) => Path.GetExtension(name) is ".yml" or ".yaml";

    // The workflow's top-level mapping with string keys only, the YAML 1.1 `on: → True` key folded back; null when unreadable.
    private static YamlMap? Load(string file)
    {
        YamlValue? loaded;
        try
        {
            loaded = VaultYaml.Load(File.ReadAllText(file));
        }
        catch (Exception e) when (e is VaultYamlException or IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
        {
            return null;
        }

        if (loaded is not YamlMap document)
        {
            return null;
        }

        var hasOn = document.Entries.Any(e => e.Key is YamlString { Text: "on" });
        var entries = new List<KeyValuePair<YamlValue, YamlValue>>();
        foreach (var entry in document.Entries)
        {
            if (entry.Key is YamlString)
            {
                entries.Add(entry);
            }
            else if (entry.Key is YamlScalar { Rendered: "True" } && !hasOn)
            {
                entries.Add(new(new YamlString("on"), entry.Value));
            }
        }

        return new YamlMap(entries);
    }

    // The triggers a workflow's `on:` names: a mapping's keys, a list's items or a lone scalar.
    private static HashSet<string> Triggers(YamlMap workflow) => Lookup(workflow, "on") switch
    {
        YamlMap events => [.. events.Entries.Select(e => KeyText(e.Key))],
        YamlList events => [.. events.Items.Select(KeyText)],
        YamlNull or null => [],
        var single => [KeyText(single)],
    };

    // The last value under string key `key`.
    private static YamlValue? Lookup(YamlMap map, string key) =>
        map.Entries.LastOrDefault(e => e.Key is YamlString { Text: var text } && text == key).Value;

    private static string KeyText(YamlValue value) => value switch
    {
        YamlString text => text.Text,
        YamlScalar scalar => scalar.Rendered,
        YamlNull => "None",
        _ => value.ToString() ?? string.Empty,
    };
}

/// <summary>A repo's required check names against its workflows and the lexicon.</summary>
/// <param name="Status"><c>no_pr_workflows</c>, <c>drift</c>, <c>warn</c> or <c>aligned</c>.</param>
/// <param name="Required">The names the policy requires.</param>
/// <param name="Declared">The names <c>pull_request</c> jobs report, with where each is declared.</param>
/// <param name="Missing">Required names no job reports: drift.</param>
/// <param name="Warnings">Each required name with shape warnings, in order, and its warnings.</param>
/// <param name="Registered">Whether the policy requires any checks of the repo.</param>
/// <param name="IsAligned">Whether nothing is missing.</param>
public sealed record CheckNamesResult(
    string Status,
    IReadOnlyList<string> Required,
    IReadOnlyDictionary<string, string> Declared,
    IReadOnlyList<string> Missing,
    IReadOnlyList<KeyValuePair<string, IReadOnlyList<string>>> Warnings,
    bool Registered,
    bool IsAligned);
