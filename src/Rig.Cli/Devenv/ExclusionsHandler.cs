using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json;
using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Core;
using Rig.Core.Devenv;
using Rig.Core.Processes;
using Rig.Core.Reconciliation;
using Rig.Core.Text;

namespace Rig.Cli.Devenv;

/// <summary>Executes <see cref="ExclusionsCommand"/> through <see cref="ChurnExclusionReconciler"/>.</summary>
internal sealed class ExclusionsHandler(DevenvHost host, IProc proc, TextWriter output, TextWriter error)
    : ICliHandler<ExclusionsCommand>
{
    public static Command Build(DevenvHost host, IProc proc, TextWriter output, TextWriter error) =>
        DeclarativeCommand.Build<ExclusionsCommand>(new CliServices().Handle<ExclusionsCommand>(new ExclusionsHandler(host, proc, output, error)));

    public async Task<int> HandleAsync(ExclusionsCommand command, CliContext context)
    {
        ReconciliationOptions options;
        try { options = ReconciliationOptions.FromFlags(command.DryRun, command.Apply, command.AsJson); }
        catch (ArgumentException ex)
        {
            await error.WriteLineAsync($"rig devenv exclusions: {ex.Message}").ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        var platform = host.Windows ? ExclusionPlatform.Windows : host.MacOS ? ExclusionPlatform.MacOs : ExclusionPlatform.Linux;
        var home = string.IsNullOrWhiteSpace(command.Home) ? host.Home : command.Home;
        var own = string.Equals(home, host.Home, StringComparison.Ordinal);
        var target = new ExclusionTarget(platform, home, own ? host.CodeRoot : host.LayoutFor(home).CodeRoot, own ? host.LocalAppData : null, own ? host.XdgDataHome : null, command.Processes);
        var plan = await new ChurnExclusionReconciler(host.ExclusionsPort ?? new SystemChurnExclusionPort(proc, host.Find)).RunAsync(target, options.Apply, CancellationToken.None).ConfigureAwait(false);
        await output.WriteAsync(options.Json ? RenderJson(plan) : RenderText(plan)).ConfigureAwait(false);
        return (int)plan.ExitCode;
    }

    private static string RenderJson(ExclusionPlan plan) =>
        JsonSerializer.Serialize(
            new
            {
                Platform = PlatformName(plan.Platform),
                plan.Applied,
                plan.IsAdmin,
                plan.HasDrift,
                ExitCode = (int)plan.ExitCode,
                Changes = plan.Changes.Select(c => new { c.Category, c.Subject, Kind = ReconciliationRunner.Name(c.Kind), c.Detail, c.RequiresElevation, c.ManualCommand }).ToArray(),
                plan.ElevatedCommands,
                plan.Hints,
                plan.Errors,
            },
            JsonOutputOptions.SnakeCaseIndented) + "\n";

    private static string RenderText(ExclusionPlan plan)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"OS churn exclusions ({PlatformName(plan.Platform)}, {(plan.Applied ? "apply" : "read-only")}):\n");
        foreach (var c in plan.Changes)
        {
            var glyph = c.Kind switch { ChangeKind.Aligned or ChangeKind.Changed => "✓", ChangeKind.WouldChange => "!", ChangeKind.Refused => "-", _ => "✗" };
            text.Append(CultureInfo.InvariantCulture, $"  {$"[{c.Category}]",-18} {glyph} {c.Subject}  {c.Detail}\n");
        }

        AppendSection(text, plan.Platform == ExclusionPlatform.Windows ? "Run in an elevated PowerShell prompt (Run as Administrator):" : "Run with elevated privileges:", plan.ElevatedCommands, "  ");
        AppendSection(text, "Hints:", plan.Hints, "  - ");
        AppendSection(text, "Errors:", plan.Errors, "  ✗ ");

        var pending = plan.Changes.Count(c => c.Kind is ChangeKind.WouldChange or ChangeKind.Refused);
        var changed = plan.Changes.Count(c => c.Kind == ChangeKind.Changed);
        var canApply = plan.Changes.Any(c => c.Kind == ChangeKind.WouldChange && c.Category != "gatekeeper" && (!c.RequiresElevation || plan.IsAdmin));
        var summary = plan.Errors.Count > 0 ? string.Create(CultureInfo.InvariantCulture, $"✗ Finished with {plan.Errors.Count} error(s).")
            : pending == 0 && changed > 0 ? string.Create(CultureInfo.InvariantCulture, $"✓ Applied {changed} exclusion change(s); all configured.")
            : pending == 0 ? "✓ All OS churn exclusions are configured."
            : plan.Applied ? string.Create(CultureInfo.InvariantCulture, $"! {(changed > 0 ? $"Applied {changed} change(s); " : "")}{pending} change(s) require elevation or manual action.")
            : canApply ? string.Create(CultureInfo.InvariantCulture, $"! {pending} change(s) pending. Run `rig devenv exclusions --apply` to apply supported exclusions.")
            : string.Create(CultureInfo.InvariantCulture, $"! {pending} change(s) pending (elevation or manual action required).");
        return text.Append('\n').Append(summary).Append('\n').ToString();
    }

    private static void AppendSection(StringBuilder text, string header, IReadOnlyList<string> items, string prefix)
    {
        if (items.Count == 0) { return; }
        text.Append('\n').Append(header).Append('\n');
        foreach (var item in items) { text.Append(prefix).Append(item).Append('\n'); }
    }

    private static string PlatformName(ExclusionPlatform p) => p switch { ExclusionPlatform.MacOs => "macos", ExclusionPlatform.Windows => "windows", _ => "linux" };
}
