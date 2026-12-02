using System.Globalization;
using System.Text;
using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Core;
using Rig.Image;

namespace Rig.Cli.Image;

/// <summary>Executes <see cref="SimplifyCommand"/>.</summary>
internal sealed class SimplifyHandler(ImageHost host, TextWriter output, TextWriter error)
    : ICliHandler<SimplifyCommand>
{
    /// <inheritdoc />
    public async Task<int> HandleAsync(SimplifyCommand command, CliContext context)
    {
        var cancellationToken = context.CancellationToken;
        if (command.Fast && (command.InPlace || command.Chromium is not null))
        {
            await error.WriteLineAsync($"Error: --fast renders with Svg.Skia, which is not authoritative (ADR 0024); it cannot be combined with {(command.InPlace ? "--in-place" : "--chromium")}. Drop --fast to render with Chromium.".AsMemory(), cancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        var input = Path.GetFullPath(command.Svg);
        if (!File.Exists(input))
        {
            await error.WriteLineAsync($"Error: expected an SVG file at {input}, found none".AsMemory(), cancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        var target = command.InPlace ? input : command.Output is not null ? Path.GetFullPath(command.Output) : Path.Join(Path.GetDirectoryName(input), $"{Path.GetFileNameWithoutExtension(input)}.optimized.svg");
        GatedOutput gated;
        try
        {
            var renderer = command.Fast ? host.CreateFast() : await host.LaunchAuthoritative(command.Chromium).ConfigureAwait(false);
            await using (renderer.ConfigureAwait(false))
            {
                gated = await new DriftGate(renderer, host.Scratch).OptimizeAsync(input, target, command.Tolerance, command.MinSsim, command.MaxRmse, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (RendererUnavailableException exception)
        {
            await error.WriteLineAsync($"Error: {exception.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
        catch (DriftGateNotMetException exception)
        {
            await error.WriteLineAsync($"Drift gate not met: {exception.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Drift;
        }
        catch (InvalidOperationException exception)
        {
            await error.WriteLineAsync($"Error: could not simplify {input}: {exception.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
        catch (FormatException exception)
        {
            await error.WriteLineAsync($"Error: could not simplify {input}: {exception.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
        catch (InvalidDataException exception)
        {
            await error.WriteLineAsync($"Error: {exception.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        await output.WriteAsync(Format(command, gated).AsMemory(), CancellationToken.None).ConfigureAwait(false);
        return gated.Report.GatePassed ? (int)ExitCode.Clean : (int)ExitCode.Drift;
    }

    private static string Format(SimplifyCommand command, GatedOutput gated)
    {
        var report = gated.Report;
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"{"metric",-18} {"original",12} {"optimized",12} {"change",9}");
        text.AppendLine(CultureInfo.InvariantCulture, $"{"File size",-18} {report.OriginalSizeBytes,10:N0} B {report.FinalSizeBytes,10:N0} B {"-" + report.SizeReductionPct.ToString("0.0", CultureInfo.InvariantCulture) + "%",9}");
        text.AppendLine(CultureInfo.InvariantCulture, $"{"Path node count",-18} {report.OriginalNodeCount,12:N0} {report.FinalNodeCount,12:N0} {"-" + report.NodeReductionPct.ToString("0.0", CultureInfo.InvariantCulture) + "%",9}");
        text.AppendLine(CultureInfo.InvariantCulture, $"{"Visual SSIM",-18} {"-",12} {report.Ssim,12:0.0000} {(report.Ssim >= command.MinSsim ? "PASS" : "WARN"),9}");
        text.AppendLine(CultureInfo.InvariantCulture, $"{"Visual PSNR",-18} {"-",12} {report.PsnrDb.ToString("0.00", CultureInfo.InvariantCulture) + " dB",12} {"-",9}");
        text.AppendLine(CultureInfo.InvariantCulture, $"{"Visual RMSE",-18} {"-",12} {report.RmsePct.ToString("0.000", CultureInfo.InvariantCulture) + "%",12} {(report.RmsePct <= command.MaxRmse ? "PASS" : "WARN"),9}");
        text.AppendLine(CultureInfo.InvariantCulture, $"{"Active tolerance",-18} {command.Tolerance,12:0.####} {report.Tolerance,12:0.0000} {"-",9}");
        if (report.GatePassed)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"Wrote optimized SVG to: {gated.Path}");
        }
        else
        {
            text.AppendLine(
                CultureInfo.InvariantCulture,
                $"Drift gate not met after backoff: SSIM {report.Ssim} (need >= {command.MinSsim}), RMSE {report.RmsePct}% (need <= {command.MaxRmse}%). Candidate written to {gated.Path} for inspection, but it is not fit to promote.");
        }

        return text.ToString();
    }
}
