using System.Runtime.InteropServices;

namespace Rig.Core.Jobs;

/// <summary>
/// The CPU time, user plus system, of every child this process has waited for: <c>getrusage(RUSAGE_CHILDREN)</c> on
/// macOS and Linux. Jobs run one after another, so the difference across one job is that job's CPU, its own children
/// (such as <c>osascript</c>) included once they were waited for.
/// </summary>
public static partial class ChildCpu
{
    private const int RusageChildren = -1;

    /// <summary>The waited-for children's CPU seconds so far; null on Windows or when the call fails.</summary>
    public static double? Seconds()
    {
        if (OperatingSystem.IsWindows())
        {
            return null;
        }

        return GetRusage(RusageChildren, out var usage) == 0 ? usage.User.Seconds + usage.System.Seconds : null;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport("libc", EntryPoint = "getrusage")]
    private static partial int GetRusage(int who, out Rusage usage);

    // tv_usec is 32 bits on macOS and 64 on Linux; read as 32 bits it is the same value on little-endian machines
    // for anything under a second.
    [StructLayout(LayoutKind.Sequential)]
    private struct TimeValue
    {
        public long Whole;
        public int Micros;
        public int Padding;

        public readonly double Seconds => Whole + (Micros / 1e6);
    }

    // struct rusage: two timevals, then fourteen longs nothing here reads.
    [StructLayout(LayoutKind.Sequential)]
    private struct Rusage
    {
        public TimeValue User;
        public TimeValue System;
        public Rest14 Rest;
    }

    [System.Runtime.CompilerServices.InlineArray(14)]
    private struct Rest14
    {
        private long _first;
    }
}
