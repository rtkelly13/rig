using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Rig.Core.Memory;

/// <summary>A process's parent and its arguments after the executable, as <see cref="ProcessUsage"/> holds them.</summary>
/// <param name="ParentPid">The parent's pid; 0 when unknown.</param>
/// <param name="Arguments">The arguments after the executable, joined by spaces.</param>
public sealed record ProcessDetail(int ParentPid, string Arguments);

/// <summary>
/// Reads what <see cref="System.Diagnostics.Process"/> does not give off macOS: a process's parent and arguments, from
/// <c>/proc</c> on Linux and from the kernel on Windows. The build gate needs the arguments to tell <c>dotnet build</c> from
/// an idle build server.
/// </summary>
public static partial class ProcessDetails
{
    /// <summary>
    /// <paramref name="pid"/>'s parent and arguments on Linux or Windows; null on another platform, or for a process that has
    /// exited or belongs to someone this process may not inspect.
    /// </summary>
    public static ProcessDetail? Read(int pid) =>
        OperatingSystem.IsLinux() ? Linux(pid)
        : OperatingSystem.IsWindows() ? Windows(pid)
        : null;

    /// <summary>The parent pid in the text of <c>/proc/&lt;pid&gt;/stat</c>; 0 when it does not parse.</summary>
    /// <remarks>The command name in brackets may hold spaces and brackets itself, so the fields are read after the last one.</remarks>
    public static int StatParent(string stat)
    {
        ArgumentNullException.ThrowIfNull(stat);
        var fields = stat[(stat.AsSpan().LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return fields.Length > 1 && int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var parent) ? parent : 0;
    }

    /// <summary>The arguments in the bytes of <c>/proc/&lt;pid&gt;/cmdline</c>: each NUL-terminated, the executable first.</summary>
    public static string CmdlineArguments(ReadOnlySpan<byte> cmdline) =>
        string.Join(' ', System.Text.Encoding.UTF8.GetString(cmdline).Split('\0', StringSplitOptions.RemoveEmptyEntries).Skip(1));

    /// <summary>A Windows command line without its executable, which comes first, quoted or not.</summary>
    public static string WindowsArguments(string commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        var line = commandLine.TrimStart();
        var end = line.StartsWith('"', StringComparison.Ordinal) ? Closing(line) : line.IndexOf(' ', StringComparison.Ordinal);
        return end <= 0 || end >= line.Length ? string.Empty : line[end..].Trim();
    }

    // Just past the quote that closes the one opening the line; 0 when none does.
    private static int Closing(string line)
    {
        var inner = line.AsSpan(1).IndexOf('"');
        return inner < 0 ? 0 : inner + 2;
    }

    [ExcludeFromCodeCoverage(Justification = "Linux-only; exercised by the Linux test job.")]
    private static ProcessDetail? Linux(int pid)
    {
        try
        {
            var folder = $"/proc/{pid.ToString(CultureInfo.InvariantCulture)}";
            return new ProcessDetail(StatParent(File.ReadAllText($"{folder}/stat")), CmdlineArguments(File.ReadAllBytes($"{folder}/cmdline")));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private const uint QueryLimitedInformation = 0x1000; // PROCESS_QUERY_LIMITED_INFORMATION
    private const int BasicInformation = 0; // ProcessBasicInformation
    private const int CommandLineInformation = 60; // ProcessCommandLineInformation, Windows 8.1 and later

    [SupportedOSPlatform("windows")]
    [ExcludeFromCodeCoverage(Justification = "Windows-only; exercised by the Windows test job.")]
    private static unsafe ProcessDetail? Windows(int pid)
    {
        var handle = OpenProcess(QueryLimitedInformation, false, (uint)pid);
        if (handle == 0)
        {
            return null;
        }

        try
        {
            // PROCESS_BASIC_INFORMATION: six pointer-sized fields, the parent's pid last.
            var basic = stackalloc nint[6];
            var parent = NtQueryInformationProcess(handle, BasicInformation, basic, (uint)(6 * sizeof(nint)), out _) == 0 ? (int)basic[5] : 0;
            return new ProcessDetail(parent, WindowsArguments(CommandLine(handle) ?? string.Empty));
        }
        finally
        {
            _ = CloseHandle(handle);
        }
    }

    // The process's command line: a UNICODE_STRING (two lengths, then a pointer into the same buffer) followed by its text.
    [SupportedOSPlatform("windows")]
    [ExcludeFromCodeCoverage(Justification = "Windows-only; exercised by the Windows test job.")]
    private static unsafe string? CommandLine(nint handle)
    {
        _ = NtQueryInformationProcess(handle, CommandLineInformation, null, 0, out var size);
        if (size < sizeof(nint) * 2)
        {
            return null;
        }

        var buffer = new byte[size];
        fixed (byte* start = buffer)
        {
            if (NtQueryInformationProcess(handle, CommandLineInformation, start, size, out _) != 0)
            {
                return null;
            }

            var length = *(ushort*)start;
            var text = *(char**)(start + sizeof(nint));
            return text is null ? null : new string(text, 0, length / sizeof(char));
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("ntdll.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial int NtQueryInformationProcess(nint handle, int informationClass, void* information, uint length, out uint returned);
}
