using System.Globalization;
using System.Text;
using Rig.Core.Devenv;
using Rig.Core.Reconciliation;

namespace Rig.Cli.Devenv;

/// <summary>Plain-text formatting for <c>rig devenv exclusions</c>.</summary>
internal static class ExclusionsText
{
    /// <summary>Renders an <see cref="ExclusionRun"/> as human-readable terminal text.</summary>
    public static string Render(ExclusionRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var plan = run.Plan;
        var mode = run.Applied ? "apply" : "read-only";
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"OS churn exclusions ({PlatformName(plan.Platform)}, {mode}):\n");

        foreach (var change in plan.Changes)
        {
            var tag = $"[{CategoryName(change.Category)}]";
            var glyph = Glyph(change.Kind);
            text.Append(CultureInfo.InvariantCulture, $"  {tag,-18} {glyph} {change.Subject}  {change.Detail}\n");
        }

        if (plan.ElevatedCommands.Count > 0)
        {
            var header = plan.Platform == ExclusionPlatform.Windows
                ? "\nRun in an elevated PowerShell prompt (Run as Administrator):\n"
                : "\nRun with elevated privileges:\n";
            text.Append(header);
            foreach (var command in plan.ElevatedCommands)
            {
                foreach (var line in command.Split('\n'))
                {
                    text.Append(CultureInfo.InvariantCulture, $"  {line}\n");
                }
            }
        }

        if (plan.Hints.Count > 0)
        {
            text.Append("\nHints:\n");
            foreach (var hint in plan.Hints)
            {
                text.Append(CultureInfo.InvariantCulture, $"  - {hint}\n");
            }
        }

        if (plan.Errors.Count > 0)
        {
            text.Append("\nErrors:\n");
            foreach (var err in plan.Errors)
            {
                text.Append(CultureInfo.InvariantCulture, $"  ✗ {err}\n");
            }
        }

        var pending = plan.Changes.Count(c => c.Kind is ChangeKind.WouldChange or ChangeKind.Refused);
        var appliedCount = plan.Changes.Count(c => c.Kind == ChangeKind.Changed);
        text.Append('\n');
        if (plan.Errors.Count > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"✗ Finished with {plan.Errors.Count} error(s).\n");
        }
        else if (pending == 0)
        {
            text.Append(appliedCount > 0
                ? string.Create(CultureInfo.InvariantCulture, $"✓ Applied {appliedCount} exclusion change(s); all configured.\n")
                : "✓ All OS churn exclusions are configured.\n");
        }
        else if (run.Applied)
        {
            var prefix = appliedCount > 0
                ? string.Create(CultureInfo.InvariantCulture, $"Applied {appliedCount} change(s); ")
                : string.Empty;
            text.Append(CultureInfo.InvariantCulture, $"! {prefix}{pending} change(s) require elevation or manual action.\n");
        }
        else
        {
            var anyAutomatable = plan.Changes.Any(c =>
                c.Kind == ChangeKind.WouldChange
                && c.Action is not ExclusionActionKind.None and not ExclusionActionKind.ManualOnly
                && (!c.RequiresElevation || plan.IsAdmin));
            text.Append(anyAutomatable
                ? string.Create(CultureInfo.InvariantCulture, $"! {pending} change(s) pending. Run `rig devenv exclusions --apply` to apply supported exclusions.\n")
                : string.Create(CultureInfo.InvariantCulture, $"! {pending} change(s) pending (elevation or manual action required).\n"));
        }

        return text.ToString();
    }

    /// <summary>Canonical lowercase name for <paramref name="platform"/>.</summary>
    public static string PlatformName(ExclusionPlatform platform) => platform switch
    {
        ExclusionPlatform.MacOs => "macos",
        ExclusionPlatform.Windows => "windows",
        _ => "linux",
    };

    /// <summary>Canonical kebab-case name for <paramref name="category"/>.</summary>
    public static string CategoryName(ExclusionCategory category) => category switch
    {
        ExclusionCategory.Spotlight => "spotlight",
        ExclusionCategory.TimeMachine => "time-machine",
        ExclusionCategory.Gatekeeper => "gatekeeper",
        ExclusionCategory.DefenderPath => "defender-path",
        ExclusionCategory.DefenderProcess => "defender-process",
        ExclusionCategory.Inotify => "inotify",
        ExclusionCategory.Plocate => "plocate",
        ExclusionCategory.Baloo => "baloo",
        ExclusionCategory.Tracker3 => "tracker3",
        _ => category.ToString().ToLowerInvariant(),
    };

    private static string Glyph(ChangeKind kind) => kind switch
    {
        ChangeKind.Aligned => "✓",
        ChangeKind.Changed => "✓",
        ChangeKind.WouldChange => "!",
        ChangeKind.Refused => "-",
        _ => "✗",
    };
}
