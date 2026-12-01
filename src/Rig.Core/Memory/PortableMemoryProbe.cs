namespace Rig.Core.Memory;

/// <summary>
/// <see cref="IMemoryProbe"/> off macOS, through <see cref="System.Diagnostics.Process"/>: each process's working set, with its
/// parent and arguments where <paramref name="details"/> can read them (<see cref="ProcessDetails.Read"/> on Linux and
/// Windows), and nothing about pressure, the compressor or swap. Memory reports still treat every process as its own
/// instance, so family findings are coarse; the build gate uses the parents and arguments to recognise running builds.
/// </summary>
/// <param name="details">Reads a pid's parent and arguments; null when it cannot. Defaults to <see cref="ProcessDetails.Read"/>.</param>
public sealed class PortableMemoryProbe(Func<int, ProcessDetail?>? details = null) : IMemoryProbe
{
    private readonly Func<int, ProcessDetail?> _details = details ?? ProcessDetails.Read;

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
                    var detail = _details(process.Id);
                    processes.Add(new ProcessUsage(process.Id, detail?.ParentPid ?? 0, ExecutablePath(process) ?? process.ProcessName, detail?.Arguments ?? "", process.WorkingSet64));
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
        return new MemorySnapshot(system, processes, unreadable, HasParents: false);
    }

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
