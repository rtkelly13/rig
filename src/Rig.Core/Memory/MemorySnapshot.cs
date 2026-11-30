namespace Rig.Core.Memory;

/// <summary>The kernel's memory pressure level (<c>kern.memorystatus_vm_pressure_level</c> on macOS).</summary>
public enum PressureLevel
{
    /// <summary>The probe cannot read a level on this platform.</summary>
    Unknown = 0,

    /// <summary>Normal: memory is available without compressing or swapping hard.</summary>
    Normal = 1,

    /// <summary>Warning: the system is compressing and swapping to keep up.</summary>
    Warning = 2,

    /// <summary>Critical: the system is about to kill processes for memory (the kernel's level 4).</summary>
    Critical = 3,
}

/// <summary>One process as the probe saw it.</summary>
/// <param name="Pid">Its process id.</param>
/// <param name="ParentPid">Its parent's process id; 0 when the probe cannot tell.</param>
/// <param name="Path">Its executable path, or its short name when the path is unreadable.</param>
/// <param name="Arguments">Its arguments after the executable, joined by spaces; empty when unreadable.</param>
/// <param name="FootprintBytes">Its physical footprint: the memory it costs, compressed and swapped pages included.</param>
public sealed record ProcessUsage(int Pid, int ParentPid, string Path, string Arguments, long FootprintBytes)
{
    /// <summary>The executable's file name, after either separator, so a Windows path reads the same on every OS.</summary>
    public string Name => Path[(Path.AsSpan().LastIndexOfAny('/', '\\') + 1)..] is { Length: > 0 } name ? name : Path;

    /// <summary>The path and arguments, which family rules match against.</summary>
    public string CommandLine => Arguments.Length == 0 ? Path : $"{Path} {Arguments}";
}

/// <summary>The machine-wide memory figures.</summary>
/// <param name="TotalBytes">Installed memory.</param>
/// <param name="FreeBytes">Pages free right now.</param>
/// <param name="CompressedBytes">Memory the compressor holds.</param>
/// <param name="SwapUsedBytes">Swap in use.</param>
/// <param name="SwapTotalBytes">Swap allocated on disk.</param>
/// <param name="Pressure">The kernel's pressure level.</param>
/// <param name="OsVersion">The operating system version, so history can be split across upgrades.</param>
public sealed record SystemMemory(
    long TotalBytes,
    long FreeBytes,
    long CompressedBytes,
    long SwapUsedBytes,
    long SwapTotalBytes,
    PressureLevel Pressure,
    string OsVersion);

/// <summary>The kernel's pressure figures alone, read without a process scan.</summary>
/// <param name="TotalBytes">Installed memory.</param>
/// <param name="FreePercent">The kernel's free-memory percentage; null when it cannot be read.</param>
/// <param name="Pressure">The kernel's pressure level.</param>
public sealed record KernelPressure(long TotalBytes, int? FreePercent, PressureLevel Pressure);

/// <summary>Everything one probe read: the machine figures and every process it could measure.</summary>
/// <param name="System">The machine-wide figures.</param>
/// <param name="Processes">The processes whose footprint was readable.</param>
/// <param name="Unreadable">How many processes exist whose footprint could not be read (other users', or gone mid-scan).</param>
/// <param name="HasParents">Whether <see cref="ProcessUsage.ParentPid"/> is real; without it every process is its own instance.</param>
public sealed record MemorySnapshot(SystemMemory System, IReadOnlyList<ProcessUsage> Processes, int Unreadable, bool HasParents);

/// <summary>Reads the machine's memory: the one port onto it.</summary>
public interface IMemoryProbe
{
    /// <summary>A fresh reading.</summary>
    MemorySnapshot Read();
}
