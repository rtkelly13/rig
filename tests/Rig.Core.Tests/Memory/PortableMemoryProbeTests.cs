using Rig.Core.Memory;

namespace Rig.Core.Tests.Memory;

/// <summary><see cref="PortableMemoryProbe"/> and <see cref="ProcessDetails"/>: the real machine, and the text they parse.</summary>
public sealed class PortableMemoryProbeTests
{
    [Fact]
    public void It_reads_this_process_without_a_process_tree_or_pressure()
    {
        var snapshot = new PortableMemoryProbe().Read();

        Assert.False(snapshot.HasParents);
        Assert.Equal(PressureLevel.Unknown, snapshot.System.Pressure);
        Assert.True(snapshot.System.TotalBytes > 0);
        var self = Assert.Single(snapshot.Processes, process => process.Pid == Environment.ProcessId);
        Assert.True(self.FootprintBytes > 0);
    }

    [Fact]
    public void Each_process_gets_the_parent_and_arguments_its_reader_gives()
    {
        var snapshot = new PortableMemoryProbe(pid => pid == Environment.ProcessId ? new ProcessDetail(42, "build rig.slnx") : null).Read();

        var self = Assert.Single(snapshot.Processes, process => process.Pid == Environment.ProcessId);
        Assert.Equal((42, "build rig.slnx"), (self.ParentPid, self.Arguments));
        Assert.All(snapshot.Processes.Where(process => process.Pid != Environment.ProcessId), process => Assert.Equal((0, ""), (process.ParentPid, process.Arguments)));
    }

    [Fact]
    public void On_linux_and_windows_this_process_has_a_parent_and_arguments()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsWindows(), "the reader covers Linux and Windows");

        var detail = ProcessDetails.Read(Environment.ProcessId);

        Assert.NotNull(detail);
        Assert.True(detail.ParentPid > 0);
        Assert.NotEqual(Environment.ProcessId, detail.ParentPid);
        Assert.NotEmpty(detail.Arguments);
    }

    [Fact]
    public void Off_linux_and_windows_there_is_nothing_to_read() =>
        Assert.True(OperatingSystem.IsLinux() || OperatingSystem.IsWindows() || ProcessDetails.Read(Environment.ProcessId) is null);

    [Theory]
    [InlineData("1234 (dotnet) S 99 1234 1234 0 -1", 99)]
    [InlineData("1234 (my (odd) name) R 7 1 1", 7)]
    [InlineData("garbage", 0)]
    public void The_parent_is_read_after_the_command_name(string stat, int parent) =>
        Assert.Equal(parent, ProcessDetails.StatParent(stat));

    [Fact]
    public void Cmdline_arguments_drop_the_executable() =>
        Assert.Equal("build rig.slnx -m:2", ProcessDetails.CmdlineArguments("/usr/bin/dotnet\0build\0rig.slnx\0-m:2\0"u8));

    [Theory]
    [InlineData("\"C:\\Program Files\\dotnet\\dotnet.exe\" build rig.slnx", "build rig.slnx")]
    [InlineData("dotnet.exe test --project x", "test --project x")]
    [InlineData("\"C:\\a b\\cargo.exe\"", "")]
    [InlineData("cargo.exe", "")]
    public void Windows_arguments_drop_the_executable(string commandLine, string arguments) =>
        Assert.Equal(arguments, ProcessDetails.WindowsArguments(commandLine));
}
