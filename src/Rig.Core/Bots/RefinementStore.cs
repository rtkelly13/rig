using System.Text;
using System.Text.Json;
using Rig.Core.Text;

namespace Rig.Core.Bots;

/// <summary>
/// Reads frozen JSON evaluation suites (<c>dev/*.json</c>, <c>held-out/*.json</c>) and appends/reads the
/// NDJSON hypothesis ledger.
/// </summary>
public static class RefinementStore
{
    /// <summary>Loads every JSON packet under <paramref name="suiteDirectory"/> (<c>dev/</c> and <c>held-out/</c>).</summary>
    public static IReadOnlyList<EvalPacket> LoadSuite(string suiteDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(suiteDirectory);
        if (!Directory.Exists(suiteDirectory))
        {
            throw new DirectoryNotFoundException($"Evaluation suite directory not found: {suiteDirectory}");
        }

        var dev = LoadPartition(Path.Join(suiteDirectory, "dev"), EvalSplit.Dev);
        var heldOut = LoadPartition(Path.Join(suiteDirectory, "held-out"), EvalSplit.HeldOut);
        var combined = (EvalPacket[])[.. dev, .. heldOut];
        if (combined.Length == 0)
        {
            throw new InvalidDataException($"No evaluation packets found under {suiteDirectory} (expected dev/*.json or held-out/*.json).");
        }

        return [.. combined.OrderBy(static p => p.Id, StringComparer.Ordinal)];
    }

    /// <summary>Reads all recorded entries from an append-only NDJSON ledger (empty when the file does not exist).</summary>
    public static IReadOnlyList<RefinementLedgerEntry> ReadLedger(string ledgerPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(ledgerPath);
        if (!File.Exists(ledgerPath))
        {
            return [];
        }

        var entries = new List<RefinementLedgerEntry>();
        foreach (var line in File.ReadLines(ledgerPath, Encoding.UTF8))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var entry = JsonSerializer.Deserialize<RefinementLedgerEntry>(line, JsonOutputOptions.SnakeCaseCompact)
                ?? throw new InvalidDataException($"Invalid ledger entry in {ledgerPath}.");
            entries.Add(entry);
        }

        return entries;
    }

    /// <summary>Appends one entry as a single LF-terminated JSON line, creating parent directories if needed.</summary>
    public static void AppendLedger(string ledgerPath, RefinementLedgerEntry entry)
    {
        ArgumentException.ThrowIfNullOrEmpty(ledgerPath);
        ArgumentNullException.ThrowIfNull(entry);

        var parent = Path.GetDirectoryName(Path.GetFullPath(ledgerPath));
        if (!string.IsNullOrEmpty(parent))
        {
            _ = Directory.CreateDirectory(parent);
        }

        var line = JsonSerializer.Serialize(entry, JsonOutputOptions.SnakeCaseCompact) + "\n";
        File.AppendAllText(ledgerPath, line, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static EvalPacket[] LoadPartition(string directory, EvalSplit expectedSplit)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        return
        [
            .. Directory.GetFiles(directory, "*.json")
                .OrderBy(static f => f, StringComparer.Ordinal)
                .Select(file => ReadPacket(file, expectedSplit)),
        ];
    }

    private static EvalPacket ReadPacket(string path, EvalSplit expectedSplit)
    {
        var raw = File.ReadAllText(path, Encoding.UTF8);
        var packet = JsonSerializer.Deserialize<EvalPacket>(raw, JsonOutputOptions.SnakeCaseCompact)
            ?? throw new InvalidDataException($"Empty evaluation packet: {path}");
        if (string.IsNullOrWhiteSpace(packet.Id))
        {
            throw new InvalidDataException($"Evaluation packet missing id: {path}");
        }

        return packet with { Split = expectedSplit };
    }
}
