namespace Rig.Core.Memory;

/// <summary>
/// <see cref="IMemoryProbe"/> off macOS, through <see cref="System.Diagnostics.Process"/>: each process's working set and nothing
/// about parents, pressure, the compressor or swap. Every process is its own instance, so family findings are coarse.
/// </summary>
public sealed class PortableMemoryProbe : IMemoryProbe
{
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
                    processes.Add(new ProcessUsage(process.Id, 0, ExecutablePath(process) ?? process.ProcessName, "", process.WorkingSet64));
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
