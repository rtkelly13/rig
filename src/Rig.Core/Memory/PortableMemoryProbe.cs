namespace Rig.Core.Memory;

/// <summary>
/// <see cref="IMemoryProbe"/> off macOS, through <see cref="System.Diagnostics.Process"/>: each process's working set and CPU time,
/// and nothing about parents, pressure, the compressor, swap or the machine's CPU ticks. Every process is its own instance, so
/// family findings are coarse. The awake clock is the wall clock here, so an interval includes any sleep.
/// </summary>
public sealed class PortableMemoryProbe : IMemoryProbe
{
    private const long NanosecondsPerTick = 100;

    /// <inheritdoc/>
    public MemorySnapshot Read()
    {
        var unreadable = 0;
        var processes = new List<ProcessUsage>();
        foreach (var process in System.Diagnostics.Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    processes.Add(new ProcessUsage(
                        process.Id,
                        0,
                        ExecutablePath(process) ?? process.ProcessName,
                        "",
                        process.WorkingSet64,
                        process.TotalProcessorTime.Ticks * NanosecondsPerTick,
                        WallNanoseconds(process.StartTime.ToUniversalTime())));
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    unreadable++;
                }
            }
        }

        // The runtime's view of physical memory: installed memory unless a container or GC limit caps this process.
        var total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var system = new SystemMemory(total, 0, 0, 0, 0, PressureLevel.Unknown, Environment.OSVersion.VersionString);
        var counters = new MachineCounters(WallNanoseconds(DateTime.UtcNow), Ticks: null, Paging: null);
        return new MemorySnapshot(system, processes, unreadable, HasParents: false, counters);
    }

    private static long WallNanoseconds(DateTime utc) => (utc - DateTime.UnixEpoch).Ticks * NanosecondsPerTick;

    // The executable's path, so path rules and builds work; null for another user's process or one that has exited.
    private static string? ExecutablePath(System.Diagnostics.Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }
}
