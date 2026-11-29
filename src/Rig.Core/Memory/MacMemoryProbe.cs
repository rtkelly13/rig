using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Rig.Core.Memory;

/// <summary>
/// <see cref="IMemoryProbe"/> through libproc and <c>sysctlbyname</c>: each process's physical footprint (what Activity Monitor
/// calls Memory), its parent and its command line, and the kernel's own pressure, compressor and swap figures. A process
/// that exits mid-scan or belongs to another user is counted as unreadable, never fatal.
/// </summary>
[SupportedOSPlatform("macos")]
[ExcludeFromCodeCoverage(Justification = "macOS libproc and sysctl interop; no CI job runs macOS. The logic lives in MemoryAttribution, tested through a fake probe; offsets were checked by hand against footprint(1) and ps.")]
public sealed unsafe partial class MacMemoryProbe : IMemoryProbe
{
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";
    private const int RusageInfoV0 = 0;
    private const int RusageBufferBytes = 256;
    private const int FootprintOffset = 72; // rusage_info_v0: uuid[16], then ri_phys_footprint is the 8th uint64
    private const int ShortBsdInfo = 13; // PROC_PIDT_SHORTBSDINFO
    private const int ShortBsdInfoBytes = 64;
    private const int ParentOffset = 4; // proc_bsdshortinfo: pbsi_pid, then pbsi_ppid
    private const int PathMax = 4096;

    /// <inheritdoc/>
    public MemorySnapshot Read()
    {
        var pids = Pids();
        var processes = new List<ProcessUsage>(pids.Length);
        var unreadable = 0;
        foreach (var pid in pids)
        {
            if (pid <= 0)
            {
                continue;
            }

            if (Process(pid) is { } process)
            {
                processes.Add(process);
            }
            else
            {
                unreadable++;
            }
        }

        var pageSize = Integer("hw.pagesize") ?? 4096;
        var kernel = Kernel();
        var system = new SystemMemory(
            kernel.TotalBytes,
            (Integer("vm.page_free_count") ?? 0) * pageSize,
            Integer("vm.compressor_bytes_used") ?? 0,
            Integer("vm.compressor.swapper.used_bytes") ?? 0,
            Integer("vm.compressor.swapper.allocated_bytes") ?? 0,
            kernel.Pressure,
            $"macOS {Text("kern.osproductversion") ?? "?"} ({Text("kern.osversion") ?? "?"})");
        return new MemorySnapshot(system, processes, unreadable, HasParents: true);
    }

    /// <summary>
    /// The kernel's own view of memory, without scanning processes: installed memory, <c>kern.memorystatus_level</c> (the
    /// free percentage the kernel's memory-status thresholds use) and the pressure level. Cheap enough for every tick.
    /// </summary>
    public static KernelPressure Kernel() =>
        new(
            Integer("hw.memsize") ?? 0,
            Integer("kern.memorystatus_level") is { } level and >= 0 and <= 100 ? (int)level : null,
            (Integer("kern.memorystatus_vm_pressure_level") ?? 0) switch
            {
                1 => PressureLevel.Normal,
                2 => PressureLevel.Warning,
                4 => PressureLevel.Critical, // the kernel's level is 1, 2 or 4
                _ => PressureLevel.Unknown,
            });

    private static int[] Pids()
    {
        var count = proc_listallpids(null, 0);
        if (count <= 0)
        {
            return [];
        }

        // Room for processes started between the two calls.
        var pids = new int[count + 64];
        fixed (int* buffer = pids)
        {
            var filled = proc_listallpids(buffer, pids.Length * sizeof(int));
            return filled <= 0 ? [] : pids[..Math.Min(filled, pids.Length)];
        }
    }

    private static ProcessUsage? Process(int pid)
    {
        var usage = stackalloc byte[RusageBufferBytes];
        if (proc_pid_rusage(pid, RusageInfoV0, usage) != 0)
        {
            return null;
        }

        var footprint = *(long*)(usage + FootprintOffset);
        var info = stackalloc byte[ShortBsdInfoBytes];
        var parent = proc_pidinfo(pid, ShortBsdInfo, 0, info, ShortBsdInfoBytes) == ShortBsdInfoBytes ? *(int*)(info + ParentOffset) : 0;
        var path = Path(pid) ?? Comm(info) ?? pid.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new ProcessUsage(pid, parent, path, Arguments(pid), footprint);
    }

    private static string? Path(int pid)
    {
        var buffer = stackalloc byte[PathMax];
        var length = proc_pidpath(pid, buffer, PathMax);
        return length > 0 ? Encoding.UTF8.GetString(buffer, length) : null;
    }

    private static string? Comm(byte* info)
    {
        // pbsi_comm[16] follows pid, ppid, pgid and status.
        var comm = new ReadOnlySpan<byte>(info + 16, 16);
        var end = comm.IndexOf((byte)0);
        var name = Encoding.UTF8.GetString(end < 0 ? comm : comm[..end]);
        return name.Length > 0 ? name : null;
    }

    // KERN_PROCARGS2: argc, the exec path, padding NULs, then argv[0..argc) each NUL-terminated. Readable only for this user's processes.
    private static string Arguments(int pid)
    {
        var mib = stackalloc int[] { 1, 49, pid }; // CTL_KERN, KERN_PROCARGS2
        nuint size = 0;
        if (sysctl(mib, 3, null, &size, null, 0) != 0 || size < sizeof(int))
        {
            return "";
        }

        var bytes = new byte[(int)size];
        fixed (byte* buffer = bytes)
        {
            if (sysctl(mib, 3, buffer, &size, null, 0) != 0)
            {
                return "";
            }
        }

        var data = bytes.AsSpan(0, (int)size);
        var argc = BitConverter.ToInt32(data);
        var rest = data[sizeof(int)..];
        var pathEnd = rest.IndexOf((byte)0);
        if (pathEnd < 0)
        {
            return "";
        }

        rest = rest[pathEnd..];
        var start = rest.IndexOfAnyExcept((byte)0);
        if (start < 0)
        {
            return "";
        }

        rest = rest[start..];
        var arguments = new List<string>();
        for (var index = 0; index < argc && rest.Length > 0; index++)
        {
            var end = rest.IndexOf((byte)0);
            var argument = Encoding.UTF8.GetString(end < 0 ? rest : rest[..end]);
            if (index > 0)
            {
                arguments.Add(argument);
            }

            rest = end < 0 ? [] : rest[(end + 1)..];
        }

        return string.Join(' ', arguments);
    }

    private static long? Integer(string name)
    {
        var buffer = stackalloc byte[sizeof(long)];
        nuint size = sizeof(long);
        return sysctlbyname(name, buffer, &size, null, 0) == 0 ? Sized(new ReadOnlySpan<byte>(buffer, sizeof(long)), size) : null;
    }

    // A sysctl answers in its own width: a 32-bit int or a 64-bit quad.
    private static long? Sized(ReadOnlySpan<byte> value, nuint size) => size switch
    {
        sizeof(int) => BitConverter.ToInt32(value),
        sizeof(long) => BitConverter.ToInt64(value),
        _ => null,
    };

    private static string? Text(string name)
    {
        nuint size = 0;
        if (sysctlbyname(name, null, &size, null, 0) != 0)
        {
            return null;
        }

        var buffer = new byte[(int)size + 1];
        fixed (byte* pointer = buffer)
        {
            if (sysctlbyname(name, pointer, &size, null, 0) != 0)
            {
                return null;
            }
        }

        var text = Encoding.UTF8.GetString(buffer, 0, (int)size).TrimEnd('\0');
        return text.Length > 0 ? text : null;
    }

    [LibraryImport(LibSystem)]
    private static partial int proc_listallpids(int* buffer, int bufferSize);

    [LibraryImport(LibSystem)]
    private static partial int proc_pid_rusage(int pid, int flavor, byte* buffer);

    [LibraryImport(LibSystem)]
    private static partial int proc_pidinfo(int pid, int flavor, ulong arg, byte* buffer, int bufferSize);

    [LibraryImport(LibSystem)]
    private static partial int proc_pidpath(int pid, byte* buffer, uint bufferSize);

    [LibraryImport(LibSystem, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int sysctlbyname(string name, void* oldValue, nuint* oldSize, void* newValue, nuint newSize);

    [LibraryImport(LibSystem)]
    private static partial int sysctl(int* name, uint nameLength, void* oldValue, nuint* oldSize, void* newValue, nuint newSize);
}
