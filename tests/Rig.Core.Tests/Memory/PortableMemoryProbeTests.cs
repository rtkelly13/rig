using Rig.Core.Memory;

namespace Rig.Core.Tests.Memory;

/// <summary><see cref="PortableMemoryProbe"/> against the real machine: it sees this test process and claims no process tree.</summary>
public sealed class PortableMemoryProbeTests
{
    [Fact]
    public void It_reads_this_process_without_parents_or_pressure()
    {
        var snapshot = new PortableMemoryProbe().Read();

        Assert.False(snapshot.HasParents);
        Assert.Equal(PressureLevel.Unknown, snapshot.System.Pressure);
        Assert.True(snapshot.System.TotalBytes > 0);
        var self = Assert.Single(snapshot.Processes, process => process.Pid == Environment.ProcessId);
        Assert.True(self.FootprintBytes > 0);
        Assert.All(snapshot.Processes, process => Assert.Equal(0, process.ParentPid));
    }
}
