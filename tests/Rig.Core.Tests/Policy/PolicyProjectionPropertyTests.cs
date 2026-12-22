using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FsCheck;
using FsCheck.Fluent;
using Rig.Core.Policy;

namespace Rig.Core.Tests.Policy;

/// <summary>
/// The promise the projections exist to keep, over random policies and every short command: no agent is allowed to run
/// what the policy denies, though each matches rules in its own way. Each agent's matching is modelled here from its own
/// rules and shares no code with the projection.
/// Rules end in a separate <c>*</c> word. One glued to a word (<c>git branch -D*</c>) also denies <c>-Dr</c> here, which
/// a projected rule does not, so those are left out rather than claimed.
/// </summary>
public sealed partial class PolicyProjectionPropertyTests : IDisposable
{
    private static readonly string[] Words = ["a", "b", "-x"];

    private static readonly string[] Commands =
        [.. Enumerable.Range(1, 3).SelectMany(length => Enumerable.Range(0, (int)Math.Pow(Words.Length, length))
            .Select(n => string.Join(' ', Enumerable.Range(0, length).Select(at => Words[n / (int)Math.Pow(Words.Length, at) % Words.Length]))))];

    // Exact, a trailing `*`, and an interior `*`, which only Claude Code can express.
    private static readonly string[] Patterns =
        [.. Commands.Where(c => c.Split(' ').Length < 3).SelectMany(c => (string[])[c, $"{c} *", $"{c} * b", $"{c} *-x*"])];

    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData("claude")]
    [InlineData("opencode")]
    [InlineData("codex")]
    [InlineData("antigravity")]
    public void No_agent_may_run_what_the_policy_denies(string system) =>
        Rule(CommandRisk.Safe, CommandRisk.Safe, CommandRisk.Local, CommandRisk.External, CommandRisk.Denied).ArrayOf(1, 6).Check(rules =>
        {
            var allows = Project(system, rules);
            foreach (var command in Commands.Where(c => rules.Any(r => r.Risk == CommandRisk.Denied && Glob.Matches(c, r.Pattern, windows: false))))
            {
                Assert.False(allows(command), $"{system} allows `{command}`, which the policy denies");
            }
        });

    // The other half: holding every allow back would satisfy the property above.
    [Theory]
    [InlineData("claude")]
    [InlineData("opencode")]
    [InlineData("codex")]
    [InlineData("antigravity")]
    public void With_nothing_denied_every_safe_rule_an_agent_can_express_is_allowed(string system) =>
        Rule(CommandRisk.Safe).ArrayOf(1, 6).Check(rules =>
        {
            var allows = Project(system, rules);
            foreach (var command in Commands.Where(c => rules.Any(r => (system == "claude" || r.Pattern.TrimEnd('*').IndexOf('*', StringComparison.Ordinal) < 0) && Glob.Matches(c, r.Pattern, windows: false))))
            {
                Assert.True(allows(command), $"{system} does not allow `{command}`");
            }
        });

    private static Arbitrary<CommandRule> Rule(params CommandRisk[] risks) =>
        Properties.OneOf(Patterns).Zip(Properties.OneOf(risks)).Convert(pair => new CommandRule(pair.Item1, pair.Item2), rule => (rule.Pattern, rule.Risk));

    // Writes the policy for one agent, and returns how that agent would answer.
    private Func<string, bool> Project(string system, CommandRule[] rules)
    {
        var path = Path.Join(_dir.Path, system);
        File.Delete(path);
        var result = new NativeProjection(system, path, Windows: false, "~/code").Apply(new CommandPolicy([], rules, windows: false), dryRun: false);
        Assert.Equal(ProjectionStatus.Applied, result.Status);
        var text = File.ReadAllText(path);
        if (system == "codex")
        {
            // Every rule is a prefix, and the strictest decision wins.
            var decisions = CodexRule().Matches(text).Select(m => (Prefix: string.Join(' ', JsonSerializer.Deserialize<string[]>(m.Groups["words"].Value)!), Allow: m.Groups["decision"].Value == "allow")).ToList();
            return command => decisions.Where(d => HasPrefix(command, d.Prefix)).Select(d => d.Allow).DefaultIfEmpty(false).All(allow => allow);
        }

        var root = JsonNode.Parse(text)!;
        if (system == "opencode")
        {
            // Both maps are one list, and the last rule that matches wins.
            var list = root["permission"]!["shell"]!.AsObject().Concat(root["permission"]!["bash"]!.AsObject()).Select(p => (p.Key, Allow: (string)p.Value! == "allow")).ToList();
            return command => list.Last(rule => Wildcard(command, rule.Key)).Allow;
        }

        // Deny beats allow. Claude's `x:*` is `x *`; antigravity's rules are prefixes.
        string[] List(string name) => [.. root["permissions"]![name]!.AsArray().Select(rule => ((string)rule!)[(((string)rule!).IndexOf('(', StringComparison.Ordinal) + 1)..^1])];
        var (allowed, denied) = (List("allow"), List("deny"));
        bool Matches(string command, string rule) => system == "claude" ? Wildcard(command, rule.Replace(":*", " *", StringComparison.Ordinal)) : HasPrefix(command, rule);
        return command => allowed.Any(rule => Matches(command, rule)) && !denied.Any(rule => Matches(command, rule));
    }

    private static bool HasPrefix(string command, string prefix) => command == prefix || command.StartsWith(prefix + " ", StringComparison.Ordinal);

    // `*` is any text. A trailing ` *` that is the only one also matches the bare command.
    private static bool Wildcard(string command, string rule) =>
        (rule.EndsWith(" *", StringComparison.Ordinal) && rule.IndexOf('*', StringComparison.Ordinal) == rule.Length - 1 && command == rule[..^2])
        || Regex.IsMatch(command, $"^{Regex.Escape(rule).Replace("\\*", ".*", StringComparison.Ordinal)}$", RegexOptions.None, TimeSpan.FromSeconds(1));

    [GeneratedRegex(@"pattern=(?<words>\[.*?\]),\s+decision='(?<decision>\w+)'")]
    private static partial Regex CodexRule();
}
