namespace Rig.Core.Workspace;

/// <summary>Whether this machine can mint a factory installation token. The check never opens the key.</summary>
public enum FactoryKeyState
{
    /// <summary>No factory app is configured, or it is not both an app id and a key path.</summary>
    Unconfigured,

    /// <summary>The key path is set and no file is there.</summary>
    Missing,

    /// <summary>The key file is readable by someone other than its owner.</summary>
    Loose,

    /// <summary>The key file is present, and private to its owner where the platform reports a mode.</summary>
    Present,
}

/// <summary>What an inspection of the factory key found.</summary>
/// <param name="State">Whether a token can be minted.</param>
/// <param name="AppId">The configured app id, when <paramref name="State"/> is not <see cref="FactoryKeyState.Unconfigured"/>.</param>
/// <param name="KeyPath">The resolved key path, in that same case.</param>
public sealed record FactoryKeyReport(FactoryKeyState State, string? AppId, string? KeyPath);

/// <summary>Checks the factory key file without reading it. <c>rig factory doctor</c> prints <see cref="Line"/>.</summary>
public static class FactoryKey
{
    /// <summary>
    /// The factory key named by <paramref name="configPath"/>. <paramref name="exists"/> and <paramref name="mode"/>
    /// are how the file is seen; <paramref name="mode"/> returns Unix permission bits, or null when the platform has none.
    /// </summary>
    public static FactoryKeyReport Inspect(string configPath, string home, Func<string, bool> exists, Func<string, int?>? mode = null)
    {
        ArgumentNullException.ThrowIfNull(configPath);
        ArgumentNullException.ThrowIfNull(home);
        return Inspect(MachineConfig.Factory(configPath, home), exists, mode);
    }

    /// <summary>
    /// The key named by <paramref name="app"/>. <paramref name="exists"/> and <paramref name="mode"/> are how the file is seen;
    /// <paramref name="mode"/> returns Unix permission bits, or null when the platform has none. The key is not opened.
    /// </summary>
    public static FactoryKeyReport Inspect(FactoryApp? app, Func<string, bool> exists, Func<string, int?>? mode = null)
    {
        ArgumentNullException.ThrowIfNull(exists);
        if (app is null)
        {
            return new(FactoryKeyState.Unconfigured, null, null);
        }

        if (!exists(app.KeyPath))
        {
            return new(FactoryKeyState.Missing, app.AppId, app.KeyPath);
        }

        var state = mode?.Invoke(app.KeyPath) is int bits && (bits & 0x3f) != 0
            ? FactoryKeyState.Loose
            : FactoryKeyState.Present;
        return new(state, app.AppId, app.KeyPath);
    }

    /// <summary>One line for a person or a script. It names the path, never the key.</summary>
    public static string Line(FactoryKeyReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.State switch
        {
            FactoryKeyState.Unconfigured => "unconfigured",
            FactoryKeyState.Missing => $"missing app_id={report.AppId} key={report.KeyPath}",
            FactoryKeyState.Loose => $"loose app_id={report.AppId} key={report.KeyPath}",
            _ => $"present app_id={report.AppId} key={report.KeyPath}",
        };
    }

    /// <summary>0 when a token can be minted, 1 otherwise.</summary>
    public static int ExitCode(FactoryKeyState state) => state == FactoryKeyState.Present ? 0 : 1;
}
