using Rig.Core.Memory;

namespace Rig.Core.Tests.Fakes;

/// <summary>An <see cref="IMemoryDiagnostics"/> double for testing captures without invoking <c>orca</c>, <c>footprint</c>, or <c>vmmap</c>.</summary>
public sealed class FakeMemoryDiagnostics : IMemoryDiagnostics
{
    /// <inheritdoc />
    public bool IsMacOs { get; set; }

    /// <summary>Raw JSON returned by <see cref="ReadOrcaMemoryJson"/>, or null to simulate an unavailable CLI.</summary>
    public string? OrcaMemoryJson { get; set; }

    /// <summary>Per-PID macOS diagnostic outputs returned by <see cref="ReadProcessDetail"/>.</summary>
    public Dictionary<int, ProcessMemoryDetail> ProcessDetails { get; } = [];

    /// <summary>How many times <see cref="ReadOrcaMemoryJson"/> was called.</summary>
    public int OrcaCalls { get; private set; }

    /// <summary>PIDs passed to <see cref="ReadProcessDetail"/>, in call order.</summary>
    public List<int> RequestedPids { get; } = [];

    /// <inheritdoc />
    public string? ReadOrcaMemoryJson()
    {
        OrcaCalls++;
        return OrcaMemoryJson;
    }

    /// <inheritdoc />
    public ProcessMemoryDetail? ReadProcessDetail(int pid)
    {
        RequestedPids.Add(pid);
        return IsMacOs && ProcessDetails.TryGetValue(pid, out var detail) ? detail : null;
    }
}
