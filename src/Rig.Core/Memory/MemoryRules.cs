using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rig.Core.Text;

namespace Rig.Core.Memory;

/// <summary>A named family of processes: any process whose command line contains one of <see cref="Match"/>.</summary>
/// <param name="Name">The family's name in reports and history.</param>
/// <param name="Match">Substrings of the path and arguments, compared ignoring case; the first rule that matches wins.</param>
/// <param name="Child">
/// A family that only ever runs under another, such as an MCP server under an agent session: it names the child, never owns
/// it, and a process of it with no owner above it is an orphan.
/// </param>
public sealed record FamilyRule(string Name, IReadOnlyList<string> Match, bool Child = false);

/// <summary>When a reading becomes a finding.</summary>
/// <param name="SwapUsedGb">Swap in use, in GB, at or above which swap is a finding.</param>
/// <param name="RepeatedChildInstances">How many instances of one family must each run the same child family for it to be a finding.</param>
/// <param name="Builds">How many distinct executables one family may run before that is a finding.</param>
public sealed record MemoryThresholds(double SwapUsedGb, int RepeatedChildInstances, int Builds);

/// <summary>
/// <c>config/memory.json</c>: the families a process can belong to, the finding thresholds, and how much history
/// <c>rig memory record</c> keeps.
/// </summary>
/// <param name="Families">The family rules, most specific first.</param>
/// <param name="Thresholds">When a reading becomes a finding.</param>
/// <param name="RetentionDays">Samples older than this are pruned on each record.</param>
/// <param name="RecordedFamilies">How many of the largest families each sample stores.</param>
public sealed record MemoryRules(IReadOnlyList<FamilyRule> Families, MemoryThresholds Thresholds, int RetentionDays, int RecordedFamilies)
{
    private const string Resource = "Rig.Core.Memory.memory.json";

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>The rules built into this copy of rig, from <c>config/memory.json</c>.</summary>
    public static MemoryRules Default()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(Resource)
            ?? throw new InvalidOperationException($"{Resource} is not embedded");
        using var reader = new StreamReader(stream);
        return Parse("config/memory.json", reader.ReadToEnd());
    }

    /// <summary>The rules in <paramref name="text"/>; a missing, extra or mistyped field names <paramref name="source"/> and its path.</summary>
    /// <exception cref="JsonInputException">The text is not valid rules.</exception>
    public static MemoryRules Parse(string source, string text) =>
        JsonProblem.Run(source, () =>
        {
            var rules = JsonSerializer.Deserialize<MemoryRules>(text, Strict) ?? throw JsonProblem.Expected("$", "an object", "null");
            foreach (var (rule, index) in rules.Families.Select((rule, index) => (rule, index)))
            {
                if (IsMissing(rule) || IsMissing(rule.Name) || rule.Name.Length == 0 || IsMissing(rule.Match) || rule.Match.Count == 0
                    || rule.Match.Any(match => IsMissing(match) || match.Length == 0))
                {
                    throw JsonProblem.Expected($"$.families[{index}]", "a name and at least one non-empty match", "an empty one");
                }
            }

            return rules.Thresholds.RepeatedChildInstances < 2 || rules.Thresholds.Builds < 2
                ? throw JsonProblem.Expected("$.thresholds", "repeated_child_instances and builds of at least 2", "less")
                : rules.RetentionDays < 1 || rules.RecordedFamilies < 1
                    ? throw JsonProblem.Expected("$", "retention_days and recorded_families of at least 1", "less")
                    : rules;
        });

    // JSON can put null where the types say it cannot: inside a list, which nullable annotations do not check.
    private static bool IsMissing(object? value) => value is null;

    /// <summary>The family rule <paramref name="process"/> matches, if any.</summary>
    public FamilyRule? RuleFor(ProcessUsage process)
    {
        ArgumentNullException.ThrowIfNull(process);
        var line = process.CommandLine;
        return Families.FirstOrDefault(rule => rule.Match.Any(match => line.Contains(match, StringComparison.OrdinalIgnoreCase)));
    }
}
