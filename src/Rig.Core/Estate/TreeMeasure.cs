using Rig.Core.Storage;
namespace Rig.Core.Estate;

/// <summary>What deleting a tree would free, and whether it may be deleted at all.</summary>
/// <param name="Apparent">Every file's length.</param>
/// <param name="Freeable">The lengths of files with no other copy outside this tree: deleting a hardlinked or externally cloned copy frees nothing.</param>
/// <param name="HoldsCheckout">
/// A <c>.git</c> file or folder exists below the root, or a folder below it could not be listed and might hold one; the
/// walk stopped there.
/// </param>
/// <param name="Estimated">Freeable was extrapolated from a sample of the small files.</param>
/// <param name="Shared">Bytes also held outside this tree by a hardlink, APFS clone, or snapshot (excludes duplicate clones contained within this tree).</param>
public sealed record TreeMeasure(long Apparent, long Freeable, bool HoldsCheckout = false, bool Estimated = false, long Shared = 0)
{
    /// <summary>A tree whose walk stopped at a <c>.git</c> or an unlistable folder; its sizes are unknown, not zero.</summary>
    public static readonly TreeMeasure Unmeasured = new(0, 0, HoldsCheckout: true);

    /// <summary>Every file of at least this many bytes has its link count read exactly on Windows.</summary>
    public const long LargeFile = 1024 * 1024;

    /// <summary>On Windows, one in this many small files has its link count read; the rest share its ratio.</summary>
    public const int SampleStride = 32;

    /// <summary>
    /// Walks <paramref name="path"/> once, returning apparent, freeable, and externally shared bytes.
    /// </summary>
    /// <remarks>
    /// uv hardlinks <c>.venv</c> files from its cache, pnpm hardlinks or clones <c>node_modules</c> from its store, and
    /// <c>dotnet build</c> on macOS APFS clones assemblies from <c>~/.nuget/packages</c>, so a 744 MB <c>bin</c> can
    /// free 12 MB. On Windows and Linux only files with a link count of one count as freeable; on macOS,
    /// <c>getattrlist(2)</c> also inspects APFS <c>ATTR_CMNEXT_PRIVATESIZE</c> and clone groups so copy-on-write clones
    /// held outside the tree are not counted as freeable, while duplicate clones wholly inside the tree are counted once
    /// as freeable and not reported as externally shared. Reading a link count costs a file open on Windows, so there
    /// every large file is read and one small file in <see cref="SampleStride"/>, and the result is flagged
    /// <see cref="Estimated"/>. The walk ends at the first <c>.git</c>: a caller that refuses checkouts needs no size
    /// for one, and links are never followed.
    /// </remarks>
    public static TreeMeasure Measure(string path) =>
        Measure(path, OperatingSystem.IsMacOS() ? HardLinks.Inspect : null);

    /// <summary>Walks <paramref name="path"/> using <paramref name="inspect"/> when provided for APFS-style allocation accounting.</summary>
    internal static TreeMeasure Measure(string path, Func<string, long, FileAllocation?>? inspect)
    {
        var apfs = inspect is not null;
        var sampled = !apfs && OperatingSystem.IsWindows();
        long apparent = 0, known = 0, externalShared = 0, smallTotal = 0, smallSeen = 0, sampledBytes = 0, sampledFreeable = 0;
        var cloned = apfs ? new Dictionary<(ulong Device, ulong CloneId), (uint Refs, long Size, long PrivateSum, uint Seen)>() : null;
        var stack = new Stack<string>([path]);
        while (stack.TryPop(out var current))
        {
            // A folder the walk cannot list is one it cannot clear, and the remover would unlock and empty it.
            if (Entries(current) is not { } entries)
            {
                return Unmeasured;
            }

            foreach (var entry in entries)
            {
                if (entry.Name == ".git")
                {
                    return Unmeasured;
                }

                if (IsReparsePoint(entry))
                {
                    continue;
                }

                if (entry is DirectoryInfo)
                {
                    stack.Push(entry.FullName);
                    continue;
                }

                if (TryLength((FileInfo)entry) is not { } size)
                {
                    continue;
                }

                apparent += size;
                if (apfs)
                {
                    if (inspect!(entry.FullName, size) is not { } alloc)
                    {
                        known += size;
                    }
                    else if (alloc.Links > 1)
                    {
                        // Hardlinked elsewhere: keep the safe lower bound.
                        externalShared += size;
                    }
                    else if (alloc.CloneRefCount > 1 && alloc.CloneId != 0)
                    {
                        var key = (alloc.Device, alloc.CloneId);
                        var priv = Math.Min(size, alloc.Private);
                        cloned![key] = cloned.TryGetValue(key, out var seen)
                            ? (Math.Max(seen.Refs, alloc.CloneRefCount), Math.Max(seen.Size, size), seen.PrivateSum + priv, seen.Seen + 1)
                            : (alloc.CloneRefCount, size, priv, 1);
                    }
                    else
                    {
                        var priv = Math.Min(size, alloc.Private);
                        known += priv;
                        externalShared += Math.Max(0, size - priv);
                    }

                    continue;
                }

                if (!sampled || size >= LargeFile)
                {
                    if (HardLinks.Count(entry.FullName) <= 1)
                    {
                        known += size;
                    }
                    else
                    {
                        externalShared += size;
                    }

                    continue;
                }

                smallTotal += size;
                smallSeen++;
                if (smallSeen % SampleStride == 1)
                {
                    sampledBytes += size;
                    sampledFreeable += HardLinks.Count(entry.FullName) <= 1 ? size : 0;
                }
            }
        }

        if (cloned is not null)
        {
            foreach (var group in cloned.Values)
            {
                if (group.Seen >= group.Refs)
                {
                    known += group.Size;
                }
                else
                {
                    var priv = Math.Min(group.Size, group.PrivateSum);
                    known += priv;
                    externalShared += Math.Max(0, group.Size - priv);
                }
            }
        }

        if (smallTotal == 0)
        {
            var freeable = Math.Min(known, apparent);
            return new TreeMeasure(apparent, freeable, Shared: externalShared);
        }

        var share = sampledBytes == 0 ? 1.0 : (double)sampledFreeable / sampledBytes;
        var estimatedFreeable = Math.Min(known + (long)(smallTotal * share), apparent);
        return new TreeMeasure(apparent, estimatedFreeable, Estimated: true, Shared: Math.Max(0, apparent - estimatedFreeable));
    }

    /// <summary>
    /// Whether a <c>.git</c> file or folder lies anywhere below <paramref name="path"/>: a checkout git does not list as
    /// a worktree of the clone being cleaned. Names only, links not followed, so it costs a listing per folder. A folder
    /// that cannot be listed counts as holding one; a plain file holds none. With <paramref name="ownGit"/>, the root's
    /// own <c>.git</c> is the checkout being judged and is skipped.
    /// </summary>
    public static bool HasCheckoutBelow(string path, bool ownGit = false)
    {
        if (File.Exists(path))
        {
            return false;
        }

        var stack = new Stack<string>([path]);
        while (stack.TryPop(out var current))
        {
            if (Entries(current) is not { } entries)
            {
                return true;
            }

            foreach (var entry in entries)
            {
                if (entry.Name == ".git")
                {
                    if (ownGit && current == path)
                    {
                        continue;
                    }

                    return true;
                }

                if (entry is DirectoryInfo && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    stack.Push(entry.FullName);
                }
            }
        }

        return false;
    }

    /// <summary>One folder's entries, hidden ones included; null when it cannot be listed.</summary>
    internal static List<FileSystemInfo>? Entries(string folder)
    {
        return FileGuard.Try<List<FileSystemInfo>?>(() => [.. new DirectoryInfo(folder).EnumerateFileSystemInfos("*", ListOne)], null);
    }

    // The defaults skip Hidden and System, and on Unix a dot-name is Hidden: `.git` and `.venv` would vanish. An
    // unlistable folder must throw, not read as empty.
    private static readonly EnumerationOptions ListOne = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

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

/// <summary>A tree's allocation, split by whether deleting the tree frees it.</summary>
/// <param name="Freeable">Bytes that go with the tree: every link and clone of the file is inside it.</param>
/// <param name="Shared">Bytes also held outside the tree by a hardlink, APFS clone, or snapshot: deleting it frees none of them.</param>
public sealed record TreeSize(long Freeable, long Shared)
{
    /// <summary>Allocated bytes across both freeable and shared entries.</summary>
    public long Total => Freeable + Shared;
}
