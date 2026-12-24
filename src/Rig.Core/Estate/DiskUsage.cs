using System.Globalization;
using Rig.Core.Processes;

namespace Rig.Core.Estate;

/// <summary>How many bytes a folder occupies on disk. A seam, so tests size folders without spawning <c>du</c>.</summary>
public interface IDiskUsage
{
    /// <summary>The bytes <paramref name="path"/> occupies; zero when it cannot be measured.</summary>
    Task<long> SizeAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>Freeable and shared/cloned bytes under <paramref name="path"/>.</summary>
    async Task<TreeSize> MeasureAsync(string path, CancellationToken cancellationToken = default) =>
        new(await SizeAsync(path, cancellationToken).ConfigureAwait(false), 0);
}

/// <summary>
/// The bytes deleting a tree would free.
/// </summary>
/// <param name="proc">Runs <c>du</c>.</param>
public sealed class DiskUsage(IProc proc) : IDiskUsage
{
    /// <summary>How long one <c>du</c> may run.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);

    /// <summary>NTFS's default cluster: allocation is a whole number of these.</summary>
    public const long Cluster = 4096;

    /// <inheritdoc />
    public async Task<long> SizeAsync(string path, CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsWindows())
        {
            return Walk(path);
        }

        if (OperatingSystem.IsMacOS())
        {
            return WalkSize(path).Total;
        }

        var ran = await proc.RunAsync(new ProcRequest(["du", "-sk", path]) { Timeout = Timeout }, cancellationToken).ConfigureAwait(false);
        var first = ran.Ok ? ran.Out.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() : null;
        return long.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out var kib) ? kib * 1024 : 0;
    }

    /// <inheritdoc />
    public async Task<TreeSize> MeasureAsync(string path, CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            return WalkSize(path);
        }

        return new TreeSize(await SizeAsync(path, cancellationToken).ConfigureAwait(false), 0);
    }

    /// <summary>What deleting <paramref name="path"/> frees, by <see cref="WalkSize(string)"/>.</summary>
    public static long Walk(string path) => WalkSize(path).Freeable;

    /// <summary>Freeable and shared bytes of <paramref name="path"/> (folder or single file).</summary>
    public static TreeSize WalkSize(string path) =>
        WalkSize(path, OperatingSystem.IsMacOS() ? HardLinks.Inspect : null);

    /// <summary>Freeable and shared bytes of <paramref name="path"/>, skipping subdirectories matched by <paramref name="skipDirectory"/>.</summary>
    public static TreeSize WalkSize(string path, Func<string, bool>? skipDirectory) =>
        WalkSize(path, OperatingSystem.IsMacOS() ? HardLinks.Inspect : null, skipDirectory);

    /// <summary>Freeable and shared bytes of <paramref name="path"/> using <paramref name="inspect"/> when provided.</summary>
    internal static TreeSize WalkSize(string path, Func<string, long, FileAllocation?>? inspect, Func<string, bool>? skipDirectory = null)
    {
        if (Directory.Exists(path))
        {
            return WalkTree(path, inspect, skipDirectory);
        }

        if (!File.Exists(path))
        {
            return new TreeSize(0, 0);
        }

        if (TryLength(new FileInfo(path)) is not { } length)
        {
            return new TreeSize(0, 0);
        }

        if (inspect is not null && inspect(path, length) is { } alloc)
        {
            if (alloc.Links > 1)
            {
                return new TreeSize(0, alloc.Allocated);
            }

            var priv = Math.Min(alloc.Allocated, alloc.Private);
            return new TreeSize(priv, Math.Max(0, alloc.Allocated - priv));
        }

        return new TreeSize(Rounded(length), 0);
    }

    /// <summary>
    /// Every file under <paramref name="path"/>, cluster-rounded, with each hardlinked or APFS-cloned file counted once
    /// and as freeable only when every link and clone was met inside the tree (and not pinned by a snapshot). Links and
    /// junctions are not followed: their target is not this tree's. On Unix, subdirectories on another mounted filesystem
    /// are skipped.
    /// </summary>
    public static TreeSize WalkTree(string path) =>
        WalkTree(path, OperatingSystem.IsMacOS() ? HardLinks.Inspect : null);

    /// <summary>Walks <paramref name="path"/> using <paramref name="inspect"/> when provided for APFS-style allocation accounting.</summary>
    internal static TreeSize WalkTree(string path, Func<string, long, FileAllocation?>? inspect, Func<string, bool>? skipDirectory = null)
    {
        var apfs = inspect is not null;
        var rootDevice = OperatingSystem.IsWindows() ? null : HardLinks.Identify(path)?.Device;
        var linked = new Dictionary<(ulong Device, ulong Inode), (ulong Links, long Allocated, long Private, ulong Seen)>();
        var cloned = apfs ? new Dictionary<(ulong Device, ulong CloneId), (uint Refs, long Allocated, long PrivateSum, uint Seen)>() : null;
        long plain = 0, plainShared = 0;
        var stack = new Stack<string>([path]);
        while (stack.TryPop(out var current))
        {
            foreach (var entry in TreeMeasure.Entries(current) ?? [])
            {
                if (IsReparsePoint(entry))
                {
                    continue;
                }

                if (entry is DirectoryInfo)
                {
                    if (skipDirectory is not null && skipDirectory(entry.FullName))
                    {
                        continue;
                    }

                    if (rootDevice is { } dev && HardLinks.Identify(entry.FullName) is { } dirId && dirId.Device != dev)
                    {
                        continue;
                    }

                    stack.Push(entry.FullName);
                    continue;
                }

                if (TryLength((FileInfo)entry) is not { } length)
                {
                    continue;
                }
                if (apfs)
                {
                    var alloc = inspect!(entry.FullName, length);
                    var allocated = alloc?.Allocated ?? Rounded(length);
                    if (alloc is { Links: > 1 })
                    {
                        var key = (alloc.Value.Device, alloc.Value.Inode);
                        var priv = Math.Min(allocated, alloc.Value.Private);
                        linked[key] = linked.TryGetValue(key, out var seen)
                            ? seen with { Seen = seen.Seen + 1 }
                            : (alloc.Value.Links, allocated, priv, 1);
                    }
                    else if (alloc is { CloneRefCount: > 1, CloneId: not 0 })
                    {
                        var key = (alloc.Value.Device, alloc.Value.CloneId);
                        var priv = Math.Min(allocated, alloc.Value.Private);
                        cloned![key] = cloned.TryGetValue(key, out var seen)
                            ? (Math.Max(seen.Refs, alloc.Value.CloneRefCount), Math.Max(seen.Allocated, allocated), seen.PrivateSum + priv, seen.Seen + 1)
                            : (alloc.Value.CloneRefCount, allocated, priv, 1);
                    }
                    else
                    {
                        var priv = alloc is { } a ? Math.Min(allocated, a.Private) : allocated;
                        plain += priv;
                        plainShared += Math.Max(0, allocated - priv);
                    }

                    continue;
                }

                var rounded = Rounded(length);
                if (HardLinks.Identify(entry.FullName) is not { Links: > 1 } identity)
                {
                    plain += rounded;
                    continue;
                }

                var linkKey = (identity.Device, identity.Inode);
                linked[linkKey] = linked.TryGetValue(linkKey, out var existing)
                    ? existing with { Seen = existing.Seen + 1 }
                    : (identity.Links, rounded, rounded, 1);
            }
        }

        long freeable = plain, shared = plainShared;
        foreach (var file in linked.Values)
        {
            if (file.Seen >= file.Links)
            {
                freeable += file.Private;
                shared += Math.Max(0, file.Allocated - file.Private);
            }
            else
            {
                shared += file.Allocated;
            }
        }

        if (cloned is not null)
        {
            foreach (var group in cloned.Values)
            {
                if (group.Seen >= group.Refs)
                {
                    freeable += group.Allocated;
                }
                else
                {
                    var priv = Math.Min(group.Allocated, group.PrivateSum);
                    freeable += priv;
                    shared += Math.Max(0, group.Allocated - priv);
                }
            }
        }

        return new TreeSize(freeable, shared);
    }

    private static long Rounded(long length) => (length + Cluster - 1) / Cluster * Cluster;

    private static bool IsReparsePoint(FileSystemInfo entry)
    {
        try
        {
            return entry.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static long? TryLength(FileInfo file)
    {
        try
        {
            return file.Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
