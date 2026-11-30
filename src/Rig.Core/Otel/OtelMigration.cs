using System.Globalization;

namespace Rig.Core.Otel;

/// <summary>What <see cref="OtelMigration.Migrate"/> did with an earlier data folder's signal files.</summary>
/// <param name="Pruned">Files deleted because they were last written more than the retention period ago.</param>
/// <param name="Moved">Where the kept files now are, in rig's data folder.</param>
/// <param name="Skipped">Files left where they were, because rig's data folder already has a file of that name.</param>
public sealed record Migrated(IReadOnlyList<string> Pruned, IReadOnlyList<string> Moved, IReadOnlyList<string> Skipped)
{
    /// <summary>Nothing to migrate.</summary>
    public static Migrated None { get; } = new([], [], []);

    /// <summary>Whether there were no signal files at all.</summary>
    public bool Empty => Pruned.Count + Moved.Count + Skipped.Count == 0;
}

/// <summary>
/// Brings the signal files of an earlier collector's data folder (one an out-of-date LaunchAgent wrote to, such as
/// <c>shared-utilities/otel/data</c>) into rig's own, under the same 7-day retention as <see cref="Retention"/>. Only
/// <c>&lt;signal&gt;.jsonl</c> and <c>&lt;signal&gt;-*.jsonl</c> files are touched. The earlier collector has been stopped,
/// so its active files are no longer being written: they are kept or pruned by age like rotated ones, and the kept ones
/// take a rotated name (<c>&lt;signal&gt;-&lt;UTC last write&gt;.jsonl</c>) so they never collide with rig's active files.
/// </summary>
public static class OtelMigration
{
    /// <summary>
    /// Deletes <paramref name="from"/>'s signal files last written more than <paramref name="keepDays"/> before
    /// <paramref name="now"/> and moves the rest into <paramref name="to"/>; nothing when <paramref name="from"/> is missing
    /// or is <paramref name="to"/>.
    /// </summary>
    public static Migrated Migrate(string from, string to, DateTimeOffset now, int keepDays = Retention.KeepDays)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (!Directory.Exists(from) || Same(from, to))
        {
            return Migrated.None;
        }

        var cutoff = (now - TimeSpan.FromDays(keepDays)).UtcDateTime;
        var files = Directory.EnumerateFiles(from, "*.jsonl").Where(SignalFile).Order(StringComparer.Ordinal).ToList();
        var expired = files.Where(path => File.GetLastWriteTimeUtc(path) < cutoff).ToList();
        var kept = files.Except(expired).Select(path => (From: path, To: Path.Join(to, RotatedName(path)))).ToList();
        var moves = kept.Where(move => !File.Exists(move.To)).ToList();
        expired.ForEach(File.Delete);
        if (moves.Count > 0)
        {
            _ = Directory.CreateDirectory(to);
        }

        moves.ForEach(move => File.Move(move.From, move.To));
        return new Migrated(expired, [.. moves.Select(move => move.To)], [.. kept.Except(moves).Select(move => move.From)]);
    }

    private static bool Same(string a, string b) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.Ordinal);

    private static bool SignalFile(string path) =>
        OtelPaths.Signals.Any(signal =>
            Path.GetFileName(path) == $"{signal}.jsonl" || Path.GetFileName(path).StartsWith($"{signal}-", StringComparison.Ordinal));

    // An active file takes the rotated form of its last write; a rotated one keeps its name.
    private static string RotatedName(string path)
    {
        var name = Path.GetFileName(path);
        var active = OtelPaths.Signals.FirstOrDefault(signal => name == $"{signal}.jsonl");
        if (active is null)
        {
            return name;
        }

        var stamp = File.GetLastWriteTimeUtc(path).ToString("yyyy-MM-dd'T'HH-mm-ss.fff", CultureInfo.InvariantCulture);
        return $"{active}-{stamp}.jsonl";
    }
}
