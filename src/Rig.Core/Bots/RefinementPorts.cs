using System.Text.Json;
using Rig.Core.Processes;
using Rig.Core.Text;

namespace Rig.Core.Bots;

/// <summary>Executes one frozen <see cref="EvalPacket"/> against a candidate policy text in isolation.</summary>
public interface IPacketRunner
{
    /// <summary>Runs <paramref name="packet"/> with <paramref name="policyContent"/> and returns structured output.</summary>
    Task<PacketOutput> RunAsync(EvalPacket packet, string policyContent, CancellationToken cancellationToken = default);
}

/// <summary>
/// Context handed to <see cref="ICandidateProposer"/>. Structurally contains ONLY dev packets and prior rejected
/// hypotheses — held-out packets are never exposed to the proposer.
/// </summary>
public sealed record ProposalContext(
    string Bot,
    string PolicyPath,
    string CurrentPolicy,
    IReadOnlyList<EvalPacket> DevPackets,
    IReadOnlyList<PacketVerdict> DevVerdicts,
    IReadOnlyList<string> RejectedHypotheses);

/// <summary>Proposes one narrow candidate mutation from dev failures and prior hypothesis history.</summary>
public interface ICandidateProposer
{
    /// <summary>Returns a candidate mutation, or null when no further hypothesis can be formed.</summary>
    Task<CandidateProposal?> ProposeAsync(ProposalContext context, CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs an external packet-runner command through <see cref="IProc"/>, sending JSON on stdin and parsing a
/// <see cref="PacketOutput"/> JSON object from stdout.
/// </summary>
public sealed class ProcessPacketRunner(IProc proc, IReadOnlyList<string> argv, TimeSpan? timeout = null) : IPacketRunner
{
    private sealed record RunnerInput(EvalPacket Packet, string PolicyContent);

    /// <inheritdoc />
    public async Task<PacketOutput> RunAsync(EvalPacket packet, string policyContent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ArgumentNullException.ThrowIfNull(policyContent);

        var stdin = JsonSerializer.Serialize(new RunnerInput(packet, policyContent), JsonOutputOptions.SnakeCaseCompact);
        var ran = await proc.RunAsync(
            new ProcRequest(argv) { StdinText = stdin, Timeout = timeout ?? TimeSpan.FromMinutes(2) },
            cancellationToken).ConfigureAwait(false);

        if (ran.Code != 0)
        {
            return new PacketOutput(ran.Err.Length > 0 ? ran.Err : ran.Out, "error", 0, ran.Code);
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<PacketOutput>(ran.Out, JsonOutputOptions.SnakeCaseCompact);
            return parsed ?? new PacketOutput(ran.Out, "notify", 0, 0);
        }
        catch (JsonException)
        {
            return new PacketOutput(ran.Out, "notify", 0, 0);
        }
    }
}

/// <summary>
/// Runs an external candidate-proposer command through <see cref="IProc"/>, sending <see cref="ProposalContext"/>
/// JSON on stdin and parsing a <see cref="CandidateProposal"/> JSON object from stdout.
/// </summary>
public sealed class ProcessCandidateProposer(IProc proc, IReadOnlyList<string> argv, TimeSpan? timeout = null) : ICandidateProposer
{
    /// <inheritdoc />
    public async Task<CandidateProposal?> ProposeAsync(ProposalContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var stdin = JsonSerializer.Serialize(context, JsonOutputOptions.SnakeCaseCompact);
        var ran = await proc.RunAsync(
            new ProcRequest(argv) { StdinText = stdin, Timeout = timeout ?? TimeSpan.FromMinutes(3) },
            cancellationToken).ConfigureAwait(false);

        if (ran.Code != 0 || string.IsNullOrWhiteSpace(ran.Out))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<CandidateProposal>(ran.Out, JsonOutputOptions.SnakeCaseCompact);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
