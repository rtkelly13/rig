using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Rig.Core.Text;

namespace Rig.Core.Memory;

/// <summary>
/// <c>config/build-gate.json</c>: which agent commands are builds, which running processes are builds, and how many may
/// run at once.
/// </summary>
/// <param name="BuildSlots">How many builds may run at once unless this machine's config says otherwise.</param>
/// <param name="GraceSeconds">How long a granted slot stays taken before its build has to show up as a process.</param>
/// <param name="Wrappers">Commands that run the command after them, such as <c>nice</c> or <c>uv run</c>, skipped before matching.</param>
/// <param name="HeavyCommands">
/// Patterns that make a command a build when they match where one of its shell segments starts, so <c>dotnet build</c> after
/// <c>&amp;&amp;</c> is one and <c>grep 'dotnet build' docs</c> is not.
/// </param>
/// <param name="BuildProcesses">
/// Patterns over a process's executable name and arguments that make it a running build, so they match the same on any
/// install path or platform and never match a process that only mentions a build in its arguments.
/// </param>
public sealed record BuildGateRules(int BuildSlots, int GraceSeconds, IReadOnlyList<string> Wrappers, IReadOnlyList<string> HeavyCommands, IReadOnlyList<string> BuildProcesses)
{
    private const string Resource = "Rig.Core.Memory.build-gate.json";

    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    // Where a shell command starts another: separators, subshells and the keywords a command follows.
    private static readonly Regex Separators = new(@"&&|\|\||[;|&\n(){}`]|\$\(|\b(?:then|do|else)\b", RegexOptions.CultureInvariant, MatchTimeout);

    private static readonly Regex Assignment = new(@"^\w+=(?:'[^']*'|""[^""]*""|\S*)\s+", RegexOptions.CultureInvariant, MatchTimeout);

    private Regex _wrapper = new("(?!)", RegexOptions.None, MatchTimeout);
    private IReadOnlyList<Regex> _heavy = [];
    private IReadOnlyList<Regex> _processes = [];

    /// <summary>The rules built into this copy of rig, from <c>config/build-gate.json</c>.</summary>
    public static BuildGateRules Default()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(Resource)
            ?? throw new InvalidOperationException($"{Resource} is not embedded");
        using var reader = new StreamReader(stream);
        return Parse("config/build-gate.json", reader.ReadToEnd());
    }

    /// <summary>The rules in <paramref name="text"/>; a missing, extra, mistyped or invalid field names <paramref name="source"/> and its path.</summary>
    /// <exception cref="JsonInputException">The text is not valid rules.</exception>
    public static BuildGateRules Parse(string source, string text) =>
        JsonProblem.Run(source, () =>
        {
            var rules = JsonSerializer.Deserialize<BuildGateRules>(text, Strict) ?? throw JsonProblem.Expected("$", "an object", "null");
            return rules.BuildSlots < 1 ? throw JsonProblem.Expected("$.build_slots", "at least 1", rules.BuildSlots.ToString(System.Globalization.CultureInfo.InvariantCulture))
                : rules.GraceSeconds < 1 ? throw JsonProblem.Expected("$.grace_seconds", "at least 1", rules.GraceSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture))
                : rules with
                {
                    _wrapper = Anchored(Compile("$.wrappers", rules.Wrappers), @"\s+"),
                    _heavy = [Anchored(Compile("$.heavy_commands", rules.HeavyCommands), string.Empty)],
                    _processes = Compile("$.build_processes", rules.BuildProcesses),
                };
        });

    /// <summary>Whether <paramref name="command"/>, a shell command an agent is about to run, is a build.</summary>
    public bool IsHeavy(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return Separators.Split(command).Select(Unwrap).Any(segment => _heavy.Any(pattern => pattern.IsMatch(segment)));
    }

    /// <summary>Whether <paramref name="process"/> is a running build.</summary>
    public bool IsBuild(ProcessUsage process)
    {
        ArgumentNullException.ThrowIfNull(process);
        var line = process.Arguments.Length == 0 ? process.Name : $"{process.Name} {process.Arguments}";
        return _processes.Any(pattern => pattern.IsMatch(line));
    }

    /// <summary>The builds in <paramref name="processes"/>, each once: a build whose parent is also a build is part of it.</summary>
    public IReadOnlyList<ProcessUsage> RunningBuilds(IReadOnlyList<ProcessUsage> processes)
    {
        ArgumentNullException.ThrowIfNull(processes);
        var builds = processes.Where(IsBuild).ToList();
        var pids = builds.Select(build => build.Pid).ToHashSet();
        return [.. builds.Where(build => !pids.Contains(build.ParentPid))];
    }

    // The segment with its leading assignments and wrappers removed, so what is left starts with the command that runs.
    private string Unwrap(string segment)
    {
        var rest = segment.Trim();
        for (var next = StripOne(rest); next.Length < rest.Length; next = StripOne(rest))
        {
            rest = next;
        }

        return rest;
    }

    private string StripOne(string text) =>
        Assignment.Match(text) is { Success: true } assignment ? text[assignment.Length..].TrimStart()
        : _wrapper.Match(text) is { Success: true } wrapper ? text[wrapper.Length..].TrimStart()
        : text;

    // One pattern matching any of patterns at the start of the text, followed by suffix.
    private static Regex Anchored(IReadOnlyList<Regex> patterns, string suffix) =>
        new($"^(?:{string.Join('|', patterns.Select(pattern => $"(?:{pattern})"))}){suffix}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout);

    private static List<Regex> Compile(string path, IReadOnlyList<string> patterns) =>
        [.. patterns.Select((pattern, index) =>
        {
            try
            {
                return pattern is { Length: > 0 }
                    ? new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout)
                    : throw JsonProblem.Expected($"{path}[{index}]", "a non-empty pattern", "an empty one");
            }
            catch (ArgumentException e)
            {
                throw JsonProblem.Expected($"{path}[{index}]", "a regular expression", e.Message);
            }
        })];
}
