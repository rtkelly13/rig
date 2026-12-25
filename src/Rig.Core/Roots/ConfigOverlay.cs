using System.Text.Json.Nodes;
using Rig.Core.Text;

namespace Rig.Core.Roots;

/// <summary>
/// The folder holding this machine's own estate configuration, laid over the checkout's <c>config/</c>. It is named by
/// <see cref="EnvironmentVariable"/>, else by <c>config_dir</c> in <c>~/.rig/machine.json</c>.
/// </summary>
/// <remarks>
/// A folder that was asked for but cannot be used is an error, never "no overlay": a command that carried on without it
/// would treat every project it declares as unknown. The error waits until a command needs a file, so the commands that
/// read no estate config, hooks among them, still run.
/// </remarks>
public sealed record ConfigOverlay
{
    /// <summary>The environment variable naming the overlay folder.</summary>
    public const string EnvironmentVariable = "RIG_CONFIG_DIR";

    /// <summary>The accepted <c>schema</c> value in <c>~/.rig/machine.json</c>.</summary>
    public const string MachineSchema = "rig.machine/1";

    /// <summary>No overlay: only the checkout's <c>config/</c> is read.</summary>
    public static readonly ConfigOverlay None = new();

    private ConfigOverlay()
    {
    }

    /// <summary>The overlay folder, absolute; null when there is none or <see cref="Problem"/> says why it is unknown.</summary>
    public string? Dir { get; private init; }

    /// <summary>What is wrong with the setting that names the folder; null when nothing is.</summary>
    public string? Problem { get; private init; }

    /// <summary>
    /// The overlay <paramref name="configured"/> (the value of <see cref="EnvironmentVariable"/>) names when it is not
    /// blank, else the one <c>~/.rig/machine.json</c> names, else <see cref="None"/>. A leading <c>~</c> is
    /// <paramref name="home"/>, and a relative path is under <paramref name="codeRoot"/>.
    /// </summary>
    public static ConfigOverlay Resolve(string? configured, string home, string codeRoot)
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(codeRoot);
        return string.IsNullOrWhiteSpace(configured) ? FromMachineFile(home, codeRoot) : At(configured, EnvironmentVariable, home, codeRoot);
    }

    /// <summary>
    /// The overlay's <paramref name="fileName"/>, or null when there is no overlay. The file itself may be missing: an
    /// overlay holds only the files it has something to say in.
    /// </summary>
    /// <exception cref="InvalidDataException">The overlay was asked for, but its setting is malformed or its folder is missing.</exception>
    public string? FileFor(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        if (Problem is not null)
        {
            throw new InvalidDataException(Problem);
        }

        if (Dir is null)
        {
            return null;
        }

        return Directory.Exists(Dir)
            ? Path.Join(Dir, fileName)
            : throw new InvalidDataException($"{Dir}: the config folder named by {EnvironmentVariable} or ~/.rig/machine.json does not exist");
    }

    // The setting is only read here, at startup, so one that is not a path waits like any other mistake in it.
    private static ConfigOverlay At(string entry, string setting, string home, string codeRoot)
    {
        try
        {
            return new() { Dir = Path.GetFullPath(ExpandHome(entry.Trim(), home), Path.GetFullPath(codeRoot)) };
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException)
        {
            return Broken($"{setting}: expected a folder path: {e.Message}");
        }
    }

    private static ConfigOverlay Broken(string problem) => new() { Problem = problem };

    private static ConfigOverlay FromMachineFile(string home, string codeRoot)
    {
        var path = Path.Join(home, ".rig", "machine.json");
        JsonNode? root;
        try
        {
            if (JsonFile.ReadIfPresent(path) is not { } text)
            {
                return None;
            }

            root = JsonFile.Decode(text, path);
        }
        catch (InvalidDataException e)
        {
            return Broken(e.Message);
        }

        if (root is not JsonObject machine)
        {
            return Broken($"{path}: $: expected an object, found {JsonProblem.Describe(root)}");
        }

        if (machine.ContainsKey("schema") && JsonShape.AsText(machine["schema"])?.Trim() != MachineSchema)
        {
            return Broken($"{path}: $.schema: expected \"{MachineSchema}\", found {JsonProblem.Describe(machine["schema"])}");
        }

        if (!machine.ContainsKey("config_dir"))
        {
            return None;
        }

        return JsonShape.AsText(machine["config_dir"]) is { } dir && !string.IsNullOrWhiteSpace(dir)
            ? At(dir, $"{path}: $.config_dir", home, codeRoot)
            : Broken($"{path}: $.config_dir: expected a folder path, found {JsonProblem.Describe(machine["config_dir"])}");
    }

    private static string ExpandHome(string entry, string home) =>
        entry == "~" ? home
        : entry.StartsWith("~/", StringComparison.Ordinal) || entry.StartsWith("~\\", StringComparison.Ordinal) ? Path.Join(home, entry[2..])
        : entry;
}
