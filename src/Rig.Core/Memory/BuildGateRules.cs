using System.Reflection;
using System.Text;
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

    // The keywords a command follows within one shell segment, such as the then in `if x; then dotnet build; fi`.
    private static readonly Regex Keyword = new(@"^(?:then|do|else|if|while|until|!)\s+", RegexOptions.CultureInvariant, MatchTimeout);

    // A shell run on a command string (`bash -lc "..."`): the string is checked as a command of its own.
    private static readonly Regex ShellString = new(@"^(?:\S*/)?(?:ba|z|da|k)?sh(?:\.exe)?\s+(?:-\w+\s+)*-\w*c\w*\s+(?<rest>.+)$", RegexOptions.CultureInvariant | RegexOptions.Singleline, MatchTimeout);

    // How deep shell strings inside shell strings are followed.
    private const int ShellDepth = 3;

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
        return IsHeavy(command, ShellDepth);
    }

    private bool IsHeavy(string command, int depth) =>
        Segments(command).Select(Unwrap).Any(segment =>
            _heavy.Any(pattern => pattern.IsMatch(segment))
            || (depth > 0 && ShellString.Match(segment) is { Success: true } shell && IsHeavy(FirstWord(shell.Groups["rest"].Value), depth - 1)));

    /// <summary>
    /// Where <paramref name="command"/> starts one command after another, read the way a shell reads it: at <c>;</c>, <c>&amp;&amp;</c>,
    /// <c>||</c>, pipes, newlines, subshells and braces outside quotes, and around a command substitution even inside double
    /// quotes. Text in quotes stays in its segment, quotes included, so <c>echo "a; dotnet build"</c> is one command.
    /// Unbalanced quotes run to the end rather than fail.
    /// </summary>
    public static IReadOnlyList<string> Segments(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var segments = new List<string>();
        var current = new StringBuilder();
        // Where the scanner is: N plain text, S in '...', D in "...", C in $(...) and B in `...` inside double quotes, P in $(...)
        // or a nested (...) elsewhere.
        var context = new Stack<char>([ 'N' ]);
        void Flush()
        {
            segments.Add(current.ToString());
            _ = current.Clear();
        }

        for (var at = 0; at < command.Length; at++)
        {
            var c = command[at];
            var next = at + 1 < command.Length ? command[at + 1] : '\0';
            switch (context.Peek())
            {
                case 'S':
                    _ = current.Append(c);
                    if (c == '\'')
                    {
                        _ = context.Pop();
                    }

                    break;
                case 'D' when c == '\\':
                    _ = current.Append(c).Append(next);
                    at++;
                    break;
                case 'D' when c == '"':
                    _ = current.Append(c);
                    _ = context.Pop();
                    break;
                case 'D' when c == '$' && next == '(':
                    Flush();
                    context.Push('C');
                    at++;
                    break;
                case 'D' when c == '`':
                    Flush();
                    context.Push('B');
                    break;
                case 'D':
                    _ = current.Append(c);
                    break;
                default:
                    at = Plain(command, at, context, current, Flush);
                    break;
            }
        }

        Flush();
        return [.. segments.Select(segment => segment.Trim()).Where(segment => segment.Length > 0)];
    }

    // One character outside quotes: a quote opens, a separator ends the segment, and the end of a substitution returns to
    // the double quotes around it. Where the scan goes on from.
    private static int Plain(string command, int at, Stack<char> context, StringBuilder current, Action flush)
    {
        var c = command[at];
        var next = at + 1 < command.Length ? command[at + 1] : '\0';
        var inside = context.Peek();
        switch (c)
        {
            case '\\':
                _ = current.Append(c).Append(next);
                return at + 1;
            case '\'':
                _ = current.Append(c);
                context.Push('S');
                return at;
            case '"':
                _ = current.Append(c);
                context.Push('D');
                return at;
            case '$' when next == '(':
                flush();
                context.Push('P');
                return at + 1;
            case '(' when inside is 'C' or 'P':
                flush();
                context.Push('P');
                return at;
            case ')' when inside is 'C' or 'P':
            case '`' when inside == 'B':
                flush();
                _ = context.Pop();
                return at;
            case '&' or '|' or ';' or '\n' or '(' or ')' or '{' or '}' or '`':
                flush();
                return next == c && c is '&' or '|' ? at + 1 : at;
            default:
                _ = current.Append(c);
                return at;
        }
    }

    // The first shell word of text: a quoted string without its quotes, or the text as it is.
    private static string FirstWord(string text) =>
        text.Length > 0 && text[0] is '\'' or '"' && text.AsSpan(1).IndexOf(text[0]) is var end
            ? end < 0 ? text[1..] : text[1..(end + 1)]
            : text;

    /// <summary>Whether <paramref name="process"/> is a running build.</summary>
    public bool IsBuild(ProcessUsage process)
    {
        ArgumentNullException.ThrowIfNull(process);
        var line = process.Arguments.Length == 0 ? process.Name : $"{process.Name} {process.Arguments}";
        return _processes.Any(pattern => pattern.IsMatch(line));
    }

    /// <summary>
    /// The builds in <paramref name="processes"/>, each once: a build with another build anywhere above it is part of that
    /// one, even through processes that are not builds, such as a test host between <c>dotnet test</c> and a build it starts.
    /// </summary>
    public IReadOnlyList<ProcessUsage> RunningBuilds(IReadOnlyList<ProcessUsage> processes)
    {
        ArgumentNullException.ThrowIfNull(processes);
        var parents = processes.GroupBy(process => process.Pid).ToDictionary(group => group.Key, group => group.First().ParentPid);
        var builds = processes.Where(IsBuild).ToList();
        var pids = builds.Select(build => build.Pid).ToHashSet();
        return [.. builds.Where(build => !Ancestors(build.Pid, parents).Any(pids.Contains))];
    }

    // The processes above pid, nearest first, stopping at the root, an unknown parent or a loop.
    private static IEnumerable<int> Ancestors(int pid, Dictionary<int, int> parents)
    {
        var seen = new HashSet<int> { pid };
        for (var at = pid; parents.TryGetValue(at, out var parent) && parent > 0 && seen.Add(parent); at = parent)
        {
            yield return parent;
        }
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
        Keyword.Match(text) is { Success: true } keyword ? text[keyword.Length..].TrimStart()
        : Assignment.Match(text) is { Success: true } assignment ? text[assignment.Length..].TrimStart()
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
