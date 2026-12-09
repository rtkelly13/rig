#pragma warning disable RS0030 // Legacy System.CommandLine awaiting DotMake migration (Issue #234)
using System.CommandLine;
using System.Text.Json;
using System.Text.RegularExpressions;
using Rig.Core.Text;

namespace Rig.Cli;

/// <summary>One option a command declares itself (recursive options are listed once, where they are declared).</summary>
internal sealed record SurfaceOption(string Name, string[] Aliases, string Description, bool Required);

/// <summary>
/// One command in the composed tree, as dispatch parses it. <c>Path</c> is the words that reach it, space-separated,
/// without <c>rig</c>; <c>Runs</c> is whether it has an action (a group without one only prints its help).
/// </summary>
internal sealed record SurfaceCommand(
    string Path,
    string Description,
    bool Runs,
    bool Hidden,
    string[] Aliases,
    string[] Arguments,
    SurfaceOption[] Options);

/// <summary>One broken surface rule.</summary>
internal sealed record SurfaceFinding(string Path, string Rule, string Message);

/// <summary>
/// The CLI's surface area, read live from the same root command dispatch parses, and the rules it is governed by. Nothing
/// is recorded in source control: the tree is the source, and <c>rig help surface --check</c> is the gate.
/// </summary>
internal static partial class CommandSurface
{
    private static readonly JsonSerializerOptions Json = new(JsonOutputOptions.IndentedUnicode) { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Every command under <paramref name="root"/>, depth first, in registration order.</summary>
    public static SurfaceCommand[] Read(Command root) => [.. Walk(root, [])];

    /// <summary>The surface as indented JSON.</summary>
    public static string ToJson(IReadOnlyList<SurfaceCommand> commands) => JsonSerializer.Serialize(commands, Json);

    /// <summary>The surface as an indented tree, one command per line with its options beneath.</summary>
    public static IEnumerable<string> ToTree(IReadOnlyList<SurfaceCommand> commands) =>
        commands.SelectMany(command =>
        {
            var depth = command.Path.Count(c => c == ' ');
            var indent = new string(' ', depth * 2);
            var name = command.Path[(command.Path.LastIndexOf(' ', StringComparison.Ordinal) + 1)..];
            var marks = (command.Runs ? string.Empty : " (group)") + (command.Hidden ? " (hidden)" : string.Empty);
            var head = $"{indent}{name}{marks}  {command.Description}";
            return command.Options
                .Select(option => $"{indent}    {string.Join(", ", option.Aliases.Prepend(option.Name))}  {option.Description}")
                .Prepend(head);
        });

    /// <summary>
    /// The rules every command and option meets: a description, lower-kebab names, sibling names and aliases that do not
    /// collide, and no leaf that cannot run.
    /// </summary>
    public static SurfaceFinding[] Check(IReadOnlyList<SurfaceCommand> commands) =>
    [
        .. commands.Where(command => string.IsNullOrWhiteSpace(command.Description))
            .Select(command => new SurfaceFinding(command.Path, "command-description", "has no description")),
        .. commands.SelectMany(command => command.Aliases.Prepend(Leaf(command.Path))
            .Where(name => !CommandName().IsMatch(name))
            .Select(name => new SurfaceFinding(command.Path, "command-name", $"'{name}' is not lower-kebab-case"))),
        .. commands.SelectMany(command => command.Options
            .Where(option => string.IsNullOrWhiteSpace(option.Description))
            .Select(option => new SurfaceFinding(command.Path, "option-description", $"{option.Name} has no description"))),
        .. commands.SelectMany(command => command.Options
            .SelectMany(option => option.Aliases.Prepend(option.Name))
            .Where(name => !OptionName().IsMatch(name))
            .Select(name => new SurfaceFinding(command.Path, "option-name", $"'{name}' is not --lower-kebab-case or -x"))),
        .. commands.GroupBy(command => Parent(command.Path), StringComparer.Ordinal)
            .SelectMany(siblings => siblings.SelectMany(command => command.Aliases.Prepend(Leaf(command.Path)))
                .GroupBy(name => name, StringComparer.Ordinal)
                .Where(name => name.Count() > 1)
                .Select(name => new SurfaceFinding(Join(siblings.Key, name.Key), "name-collision", $"'{name.Key}' names {name.Count()} sibling commands"))),
        .. commands.Where(command => !command.Runs && !commands.Any(other => Parent(other.Path) == command.Path))
            .Select(command => new SurfaceFinding(command.Path, "dead-end", "has no action and no subcommands")),
    ];

    private static IEnumerable<SurfaceCommand> Walk(Command command, string[] parents) =>
        command.Subcommands.SelectMany(child =>
        {
            string[] path = [.. parents, child.Name];
            var row = new SurfaceCommand(
                string.Join(' ', path),
                child.Description ?? string.Empty,
                child.Action is not null,
                child.Hidden,
                [.. child.Aliases.Order(StringComparer.Ordinal)],
                [.. child.Arguments.Where(argument => !argument.Hidden).Select(argument => argument.Name)],
                [.. child.Options.Where(option => !option.Hidden).Select(option => new SurfaceOption(
                    option.Name,
                    [.. option.Aliases.Order(StringComparer.Ordinal)],
                    option.Description ?? string.Empty,
                    option.Required))]);
            return Walk(child, path).Prepend(row);
        });

    private static string Leaf(string path) => path[(path.LastIndexOf(' ', StringComparison.Ordinal) + 1)..];

    private static string Parent(string path) => path.LastIndexOf(' ', StringComparison.Ordinal) is var space and >= 0 ? path[..space] : string.Empty;

    private static string Join(string parent, string name) => parent.Length == 0 ? name : $"{parent} {name}";

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex CommandName();

    [GeneratedRegex("^(--[a-z0-9]+(-[a-z0-9]+)*|-[a-zA-Z0-9?])$")]
    private static partial Regex OptionName();
}
