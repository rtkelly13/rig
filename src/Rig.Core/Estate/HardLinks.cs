using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Rig.Core.Estate;

/// <summary>A file's identity on its volume, shared by every hardlink to it, and how many links it has.</summary>
/// <param name="Device">The volume (<c>st_dev</c>; the volume serial number on Windows).</param>
/// <param name="Inode">The file on that volume (<c>st_ino</c>; the 64-bit file index on Windows).</param>
/// <param name="Links">How many names the file has (<c>st_nlink</c>).</param>
public readonly record struct FileIdentity(ulong Device, ulong Inode, ulong Links);

/// <summary>
/// A file's identity, link count, allocated blocks, and copy-on-write clone accounting.
/// </summary>
/// <param name="Device">The volume (<c>st_dev</c>; the volume serial number on Windows).</param>
/// <param name="Inode">The file on that volume (<c>st_ino</c>; the 64-bit file index on Windows).</param>
/// <param name="Links">How many hardlink names the file has (<c>st_nlink</c>).</param>
/// <param name="Allocated">Bytes allocated on disk (cluster/block-rounded).</param>
/// <param name="Private">Bytes not shared by an APFS clone or snapshot, freed immediately when this file is unlinked.</param>
/// <param name="CloneId">APFS data-stream id shared by pure clones of the same file; 0 when unavailable or uncloned.</param>
/// <param name="CloneRefCount">Number of full clones sharing <paramref name="CloneId"/>; 1 when uncloned or unavailable.</param>
public readonly record struct FileAllocation(
    ulong Device,
    ulong Inode,
    ulong Links,
    long Allocated,
    long Private,
    ulong CloneId = 0,
    uint CloneRefCount = 1);

/// <summary>
/// Link counts and file identity, which .NET has no managed API for: <c>lstat</c> on Unix, the file handle's information
/// on Windows. A link is never followed on Unix; on Windows the walks that ask skip links before asking.
/// </summary>
/// <remarks>
/// <c>struct stat</c> holds <c>st_ino</c> as a u64 at byte 8 everywhere supported, but <c>st_dev</c> and <c>st_nlink</c>
/// move: macOS (the 64-bit-inode layout) has a 32-bit <c>st_dev</c> at 0 and a 16-bit <c>st_nlink</c> at 6; Linux x64 a
/// 64-bit <c>st_dev</c> at 0 and a 64-bit <c>st_nlink</c> at 16; Linux arm64 (the generic layout) a 64-bit
/// <c>st_dev</c> at 0 and a 32-bit <c>st_nlink</c> at 20.
/// </remarks>
public static partial class HardLinks
{
    private const int InodeOffset = 8;

    // Larger than `struct stat` on every supported platform (144 bytes at most).
    private const int StatSize = 256;

    // Darwin `getattrlist(2)` constants from <sys/attr.h>.
    private const ushort AttrBitMapCount = 5;
    private const uint FsOptNoFollow = 0x00000001u;
    private const uint FsOptAttrCmnExtended = 0x00000020u;
    private const uint AttrCmnDevId = 0x00000002u;
    private const uint AttrCmnFileId = 0x02000000u;
    private const uint AttrCmnReturnedAttrs = 0x80000000u;
    private const uint AttrFileLinkCount = 0x00000001u;
    private const uint AttrFileAllocSize = 0x00000004u;
    private const uint AttrCmnExtPrivateSize = 0x00000008u;
    private const uint AttrCmnExtCloneId = 0x00000100u;
    private const uint AttrCmnExtCloneRefCnt = 0x00001000u;
    private const int AttrBufferSize = 128;

    /// <summary>The identity of <paramref name="path"/>, or null when it cannot be read.</summary>
    public static FileIdentity? Identify(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return OperatingSystem.IsWindows() ? WindowsIdentity(path) : UnixIdentity(path);
    }

    /// <summary>How many names <paramref name="path"/> has; one when that cannot be read, so the file counts as its own.</summary>
    public static ulong Count(string path) => Identify(path)?.Links ?? 1;

    /// <summary>
    /// Identity, allocation, and macOS APFS clone accounting for <paramref name="path"/>, or null when it cannot be read.
    /// </summary>
    /// <remarks>
    /// On macOS, <c>getattrlist(2)</c> with <c>FSOPT_ATTR_CMN_EXTENDED</c> reads APFS <c>ATTR_CMNEXT_PRIVATESIZE</c>,
    /// <c>ATTR_CMNEXT_CLONEID</c>, and <c>ATTR_CMNEXT_CLONE_REFCNT</c>, which distinguish copy-on-write clones (e.g.
    /// <c>dotnet build</c> copying from <c>~/.nuget/packages</c>, where <c>st_nlink</c> stays 1) from unique blocks.
    /// Volumes that do not support extended attributes fall back to <see cref="Identify"/>.
    /// </remarks>
    public static FileAllocation? Inspect(string path, long fallbackLength)
    {
        ArgumentNullException.ThrowIfNull(path);
        var fallbackAllocated = RoundToCluster(fallbackLength);
        if (OperatingSystem.IsMacOS() && MacAllocation(path, fallbackAllocated) is { } mac)
        {
            return mac;
        }

        return Identify(path) is { } id
            ? new FileAllocation(id.Device, id.Inode, id.Links, fallbackAllocated, fallbackAllocated)
            : null;
    }

    private static long RoundToCluster(long length) =>
        length <= 0 ? 0 : (length + DiskUsage.Cluster - 1) / DiskUsage.Cluster * DiskUsage.Cluster;

    [SupportedOSPlatform("macos")]
    [ExcludeFromCodeCoverage(Justification = "macOS-only; exercised on macOS.")]
    private static unsafe FileAllocation? MacAllocation(string path, long fallbackAllocated)
    {
        var list = new AttrList
        {
            BitmapCount = AttrBitMapCount,
            CommonAttr = AttrCmnReturnedAttrs | AttrCmnDevId | AttrCmnFileId,
            FileAttr = AttrFileLinkCount | AttrFileAllocSize,
            ForkAttr = AttrCmnExtPrivateSize | AttrCmnExtCloneId | AttrCmnExtCloneRefCnt,
        };
        Span<byte> buffer = stackalloc byte[AttrBufferSize];
        fixed (byte* ptr = buffer)
        {
            if (GetAttrList(path, ref list, ptr, (nuint)buffer.Length, FsOptNoFollow | FsOptAttrCmnExtended) != 0)
            {
                return null;
            }
        }

        var totalLength = BinaryPrimitives.ReadUInt32LittleEndian(buffer[..4]);
        if (totalLength < 24 || totalLength > (uint)buffer.Length)
        {
            return null;
        }

        var returnedCommon = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(4, 4));
        var returnedFile = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(16, 4));
        var returnedFork = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(20, 4));

        var offset = 24;
        ulong device = 0, inode = 0, links = 1, cloneId = 0;
        long allocated = fallbackAllocated, priv = fallbackAllocated;
        var hasAlloc = false;
        var hasPrivate = false;
        uint cloneRefCount = 1;

        if ((returnedCommon & AttrCmnDevId) != 0 && offset + 4 <= totalLength)
        {
            device = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(offset, 4));
            offset += 4;
        }

        if ((returnedCommon & AttrCmnFileId) != 0 && offset + 8 <= totalLength)
        {
            inode = BinaryPrimitives.ReadUInt64LittleEndian(buffer.Slice(offset, 8));
            offset += 8;
        }

        if ((returnedFile & AttrFileLinkCount) != 0 && offset + 4 <= totalLength)
        {
            links = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(offset, 4));
            offset += 4;
        }

        if ((returnedFile & AttrFileAllocSize) != 0 && offset + 8 <= totalLength)
        {
            allocated = BinaryPrimitives.ReadInt64LittleEndian(buffer.Slice(offset, 8));
            hasAlloc = true;
            offset += 8;
        }

        if ((returnedFork & AttrCmnExtPrivateSize) != 0 && offset + 8 <= totalLength)
        {
            priv = BinaryPrimitives.ReadInt64LittleEndian(buffer.Slice(offset, 8));
            hasPrivate = true;
            offset += 8;
        }

        if ((returnedFork & AttrCmnExtCloneId) != 0 && offset + 8 <= totalLength)
        {
            cloneId = BinaryPrimitives.ReadUInt64LittleEndian(buffer.Slice(offset, 8));
            offset += 8;
        }

        if ((returnedFork & AttrCmnExtCloneRefCnt) != 0 && offset + 4 <= totalLength)
        {
            cloneRefCount = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(offset, 4));
        }

        if (!hasAlloc)
        {
            allocated = fallbackAllocated;
        }

        if (!hasPrivate)
        {
            priv = allocated;
        }

        if (cloneRefCount == 0)
        {
            cloneRefCount = 1;
        }

        return new FileAllocation(device, inode, links, Math.Max(0, allocated), Math.Max(0, priv), cloneId, cloneRefCount);
    }

    [UnsupportedOSPlatform("windows")]
    private static unsafe FileIdentity? UnixIdentity(string path)
    {
        var buffer = stackalloc byte[StatSize];
        var result = OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? LStatInode64(path, buffer)
            : LStat(path, buffer);
        if (result != 0)
        {
            return null;
        }

        var inode = *(ulong*)(buffer + InodeOffset);
        if (OperatingSystem.IsMacOS())
        {
            return new FileIdentity(*(uint*)buffer, inode, *(ushort*)(buffer + 6));
        }

        var links = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? *(ulong*)(buffer + 16) : *(uint*)(buffer + 20);
        return new FileIdentity(*(ulong*)buffer, inode, links);
    }

    [SupportedOSPlatform("windows")]
    [ExcludeFromCodeCoverage(Justification = "Windows-only; exercised by the Windows test job.")]
    private static FileIdentity? WindowsIdentity(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return GetFileInformationByHandle(handle, out var info)
                ? new FileIdentity(info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow, info.NumberOfLinks)
                : throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return null;
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport("libc", EntryPoint = "lstat", StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial int LStat(string path, byte* buffer);

    // Intel macOS keeps the 32-bit-inode `lstat` for old binaries; the 64-bit-inode one has this name.
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport("libc", EntryPoint = "lstat$INODE64", StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial int LStatInode64(string path, byte* buffer);

    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [LibraryImport("libc", EntryPoint = "getattrlist", StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial int GetAttrList(string path, ref AttrList attrList, byte* attrBuf, nuint attrBufSize, uint options);

    [StructLayout(LayoutKind.Sequential)]
    private struct AttrList
    {
        public ushort BitmapCount;
        public ushort Reserved;
        public uint CommonAttr;
        public uint VolAttr;
        public uint DirAttr;
        public uint FileAttr;
        public uint ForkAttr;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleFileInformation information);

    // FILETIME is two DWORDs, so the times sit on 4-byte boundaries.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }
}
