#:property PublishAot=false
// Dedicated disposable git-backed estate memory adapter for `rig bots memory`.
// Speaks the Rig ProcessMemoryStore JSON stdin/stdout protocol against a dedicated machine-only git repo.
// Supports `--backend auto|br|bd|git-items`:
//   - `br`: delegates to `beads_rust` inside `--repo-dir`
//   - `bd`: delegates to upstream `beads` (Dolt) inside `--repo-dir`
//   - `git-items`: zero-dependency hash-ID one-file-per-item JSON DAG committed in `--repo-dir` (also `auto` fallback).
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

var repoDir = Environment.GetEnvironmentVariable("RIG_MEMORY_REPO") ?? Path.Combine("temp", "estate-memory");
var backend = "auto";
var syncRemote = false;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--repo-dir" when i + 1 < args.Length:
            repoDir = args[++i];
            break;
        case "--backend" when i + 1 < args.Length:
            backend = args[++i];
            break;
        case "--sync":
            syncRemote = true;
            break;
    }
}

var stdin = Console.In.ReadToEnd();
if (string.IsNullOrWhiteSpace(stdin))
{
    Console.WriteLine(JsonSerializer.Serialize(Array.Empty<object>()));
    return 0;
}

var jsonOpts = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    PropertyNameCaseInsensitive = true,
    WriteIndented = false,
};
jsonOpts.Converters.Add(new JsonStringEnumConverter());

using var doc = JsonDocument.Parse(stdin);
var root = doc.RootElement;
var op = root.TryGetProperty("op", out var opProp) ? opProp.GetString() ?? string.Empty : string.Empty;

var resolvedBackend = ResolveBackend(backend);
Directory.CreateDirectory(repoDir);

if (resolvedBackend is "br" or "bd")
{
    return RunBeadsBackend(resolvedBackend, repoDir, op, root, jsonOpts, syncRemote);
}

return RunGitItemsBackend(repoDir, op, root, jsonOpts, syncRemote);

static string ResolveBackend(string requested)
{
    if (!string.Equals(requested, "auto", StringComparison.OrdinalIgnoreCase))
    {
        return requested.ToLowerInvariant();
    }

    if (CommandExists("br"))
    {
        return "br";
    }

    if (CommandExists("bd"))
    {
        return "bd";
    }

    return "git-items";
}

static bool CommandExists(string name)
{
    var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
    foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
    {
        var candidate = Path.Combine(dir, OperatingSystem.IsWindows() ? $"{name}.exe" : name);
        if (File.Exists(candidate))
        {
            return true;
        }
    }

    return false;
}

static (int Code, string Out, string Err) Exec(string fileName, string workingDir, params string[] argv)
{
    var psi = new ProcessStartInfo
    {
        FileName = fileName,
        WorkingDirectory = workingDir,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
    };
    foreach (var arg in argv)
    {
        psi.ArgumentList.Add(arg);
    }

    using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {fileName}");
    var stdout = proc.StandardOutput.ReadToEnd();
    var stderr = proc.StandardError.ReadToEnd();
    proc.WaitForExit();
    return (proc.ExitCode, stdout, stderr);
}

static void EnsureGitRepo(string repoDir)
{
    if (Directory.Exists(Path.Combine(repoDir, ".git")))
    {
        return;
    }

    var init = Exec("git", repoDir, "init", "-b", "main");
    if (init.Code != 0)
    {
        // Fallback for older git versions without -b
        _ = Exec("git", repoDir, "init");
    }

    _ = Exec("git", repoDir, "config", "user.name", "rig-memory");
    _ = Exec("git", repoDir, "config", "user.email", "rig-memory@local");
    var markerPath = Path.Combine(repoDir, ".rig-memory-disposable");
    File.WriteAllText(markerPath, "Disposable machine-only estate memory repository managed by rig bots.\n", Encoding.UTF8);
    _ = Exec("git", repoDir, "add", ".rig-memory-disposable");
    _ = Exec("git", repoDir, "commit", "-m", "mem: initialize disposable estate memory");
}

static void MaybeGitSync(string repoDir, bool syncRemote, bool push)
{
    if (!syncRemote)
    {
        return;
    }

    var remotes = Exec("git", repoDir, "remote");
    if (remotes.Code != 0 || string.IsNullOrWhiteSpace(remotes.Out))
    {
        return;
    }

    if (!push)
    {
        _ = Exec("git", repoDir, "pull", "--rebase", "--autostash");
    }
    else
    {
        _ = Exec("git", repoDir, "push");
    }
}

static int RunGitItemsBackend(string repoDir, string op, JsonElement root, JsonSerializerOptions jsonOpts, bool syncRemote)
{
    EnsureGitRepo(repoDir);
    MaybeGitSync(repoDir, syncRemote, push: false);

    var itemsDir = Path.Combine(repoDir, "items");
    Directory.CreateDirectory(itemsDir);

    switch (op)
    {
        case "query":
        {
            var repoFilter = root.TryGetProperty("repo", out var rp) && rp.ValueKind == JsonValueKind.String ? rp.GetString() : null;
            var readyOnly = !root.TryGetProperty("ready_only", out var ro) || ro.GetBoolean();
            var limit = root.TryGetProperty("limit", out var lm) && lm.ValueKind == JsonValueKind.Number ? Math.Max(1, lm.GetInt32()) : 20;

            var all = LoadAllItems(itemsDir, jsonOpts);
            var filtered = FilterItems(all, repoFilter, readyOnly, limit);
            var json = JsonSerializer.Serialize(filtered, jsonOpts);
            Console.WriteLine(json);
            return 0;
        }
        case "upsert":
        {
            var itemEl = root.GetProperty("item");
            var repo = itemEl.GetProperty("repo").GetString() ?? "estate";
            var title = itemEl.GetProperty("title").GetString() ?? string.Empty;
            var priority = itemEl.TryGetProperty("priority", out var pr) && pr.ValueKind == JsonValueKind.String ? pr.GetString() ?? "P2" : "P2";
            var notes = itemEl.TryGetProperty("notes", out var nt) && nt.ValueKind == JsonValueKind.String ? nt.GetString() : null;
            var requestedId = itemEl.TryGetProperty("id", out var idp) && idp.ValueKind == JsonValueKind.String ? idp.GetString() : null;
            var tags = itemEl.TryGetProperty("tags", out var tg) && tg.ValueKind == JsonValueKind.Array
                ? JsonSerializer.Deserialize<string[]>(tg.GetRawText(), jsonOpts) ?? []
                : [];
            var edges = itemEl.TryGetProperty("edges", out var ed) && ed.ValueKind == JsonValueKind.Array
                ? JsonSerializer.Deserialize<EdgeDto[]>(ed.GetRawText(), jsonOpts) ?? []
                : [];

            var now = TimeProvider.System.GetUtcNow();
            var id = string.IsNullOrWhiteSpace(requestedId) ? GenerateId(repo, title, now) : requestedId!;
            var path = Path.Combine(itemsDir, $"{id}.json");
            var existing = File.Exists(path) ? JsonSerializer.Deserialize<ItemDto>(File.ReadAllText(path, Encoding.UTF8), jsonOpts) : null;

            var record = new ItemDto(
                id,
                repo,
                title,
                priority,
                existing?.Status ?? "Open",
                tags,
                edges,
                existing?.ClaimedBy,
                notes ?? existing?.Notes,
                existing?.CreatedAt ?? now,
                now);

            File.WriteAllText(path, JsonSerializer.Serialize(record, new JsonSerializerOptions(jsonOpts) { WriteIndented = true }) + "\n", Encoding.UTF8);
            CommitFile(repoDir, Path.Combine("items", $"{id}.json"), $"mem: upsert {id} [{repo}] {title}");
            MaybeGitSync(repoDir, syncRemote, push: true);
            var outJson = JsonSerializer.Serialize(record, jsonOpts);
            Console.WriteLine(outJson);
            return 0;
        }
        case "claim":
        {
            var id = root.GetProperty("id").GetString() ?? string.Empty;
            var worker = root.GetProperty("worker").GetString() ?? string.Empty;
            var path = Path.Combine(itemsDir, $"{id}.json");
            if (!File.Exists(path))
            {
                var notFound = JsonSerializer.Serialize(new { ok = false }, jsonOpts);
                Console.WriteLine(notFound);
                return 0;
            }

            var current = JsonSerializer.Deserialize<ItemDto>(File.ReadAllText(path, Encoding.UTF8), jsonOpts);
            if (current is null
                || !string.Equals(current.Status, "Open", StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(current.ClaimedBy) && !string.Equals(current.ClaimedBy, worker, StringComparison.OrdinalIgnoreCase)))
            {
                var busy = JsonSerializer.Serialize(new { ok = false }, jsonOpts);
                Console.WriteLine(busy);
                return 0;
            }

            var updated = current with { Status = "InProgress", ClaimedBy = worker, UpdatedAt = TimeProvider.System.GetUtcNow() };
            File.WriteAllText(path, JsonSerializer.Serialize(updated, new JsonSerializerOptions(jsonOpts) { WriteIndented = true }) + "\n", Encoding.UTF8);
            CommitFile(repoDir, Path.Combine("items", $"{id}.json"), $"mem: claim {id} by {worker}");
            MaybeGitSync(repoDir, syncRemote, push: true);
            var okJson = JsonSerializer.Serialize(new { ok = true }, jsonOpts);
            Console.WriteLine(okJson);
            return 0;
        }
        case "close":
        {
            var id = root.GetProperty("id").GetString() ?? string.Empty;
            var resolution = root.TryGetProperty("resolution", out var res) && res.ValueKind == JsonValueKind.String ? res.GetString() ?? string.Empty : string.Empty;
            var path = Path.Combine(itemsDir, $"{id}.json");
            if (!File.Exists(path))
            {
                var notFound = JsonSerializer.Serialize(new { ok = false }, jsonOpts);
                Console.WriteLine(notFound);
                return 0;
            }

            var current = JsonSerializer.Deserialize<ItemDto>(File.ReadAllText(path, Encoding.UTF8), jsonOpts);
            if (current is null || string.Equals(current.Status, "Closed", StringComparison.OrdinalIgnoreCase))
            {
                var alreadyClosed = JsonSerializer.Serialize(new { ok = false }, jsonOpts);
                Console.WriteLine(alreadyClosed);
                return 0;
            }

            var mergedNotes = string.IsNullOrWhiteSpace(resolution)
                ? current.Notes
                : (string.IsNullOrWhiteSpace(current.Notes) ? $"Resolution: {resolution}" : $"{current.Notes}\nResolution: {resolution}");
            var updated = current with { Status = "Closed", Notes = mergedNotes, UpdatedAt = TimeProvider.System.GetUtcNow() };
            File.WriteAllText(path, JsonSerializer.Serialize(updated, new JsonSerializerOptions(jsonOpts) { WriteIndented = true }) + "\n", Encoding.UTF8);
            CommitFile(repoDir, Path.Combine("items", $"{id}.json"), $"mem: close {id}");
            MaybeGitSync(repoDir, syncRemote, push: true);
            var okJson = JsonSerializer.Serialize(new { ok = true }, jsonOpts);
            Console.WriteLine(okJson);
            return 0;
        }
        default:
            Console.Error.WriteLine($"Unsupported memory op: {op}");
            return 2;
    }
}

static int RunBeadsBackend(string binary, string repoDir, string op, JsonElement root, JsonSerializerOptions jsonOpts, bool syncRemote)
{
    EnsureGitRepo(repoDir);
    if (!Directory.Exists(Path.Combine(repoDir, ".beads")))
    {
        var init = Exec(binary, repoDir, "init");
        if (init.Code != 0)
        {
            Console.Error.WriteLine(init.Err);
            return init.Code;
        }
    }

    MaybeGitSync(repoDir, syncRemote, push: false);

    switch (op)
    {
        case "query":
        {
            var readyOnly = !root.TryGetProperty("ready_only", out var ro) || ro.GetBoolean();
            var repoFilter = root.TryGetProperty("repo", out var rp) && rp.ValueKind == JsonValueKind.String ? rp.GetString() : null;
            var limit = root.TryGetProperty("limit", out var lm) && lm.ValueKind == JsonValueKind.Number ? Math.Max(1, lm.GetInt32()) : 20;

            var ran = readyOnly
                ? Exec(binary, repoDir, "ready", "--json")
                : Exec(binary, repoDir, "list", "--json");
            if (ran.Code != 0)
            {
                Console.Error.WriteLine(ran.Err);
                return ran.Code;
            }

            var mapped = MapBeadsList(ran.Out, repoFilter, limit);
            var json = JsonSerializer.Serialize(mapped, jsonOpts);
            Console.WriteLine(json);
            return 0;
        }
        case "upsert":
        {
            var itemEl = root.GetProperty("item");
            var repo = itemEl.GetProperty("repo").GetString() ?? "estate";
            var title = itemEl.GetProperty("title").GetString() ?? string.Empty;
            var priority = itemEl.TryGetProperty("priority", out var pr) && pr.ValueKind == JsonValueKind.String ? pr.GetString() ?? "P2" : "P2";
            var notes = itemEl.TryGetProperty("notes", out var nt) && nt.ValueKind == JsonValueKind.String ? nt.GetString() : null;
            var beadsPriority = priority.ToUpperInvariant() switch
            {
                "P0" => "0",
                "P1" => "1",
                "P2" => "2",
                "P3" => "3",
                _ => "2",
            };

            var cliArgs = new List<string> { "create", title, "-p", beadsPriority, "-l", $"repo:{repo}", "--json" };
            if (!string.IsNullOrWhiteSpace(notes))
            {
                cliArgs.Add("-d");
                cliArgs.Add(notes);
            }

            var created = Exec(binary, repoDir, [.. cliArgs]);
            if (created.Code != 0)
            {
                Console.Error.WriteLine(created.Err);
                return created.Code;
            }

            using var createdDoc = JsonDocument.Parse(created.Out);
            var id = createdDoc.RootElement.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty;

            if (itemEl.TryGetProperty("edges", out var ed) && ed.ValueKind == JsonValueKind.Array && !string.IsNullOrEmpty(id))
            {
                foreach (var edge in ed.EnumerateArray())
                {
                    var kind = edge.TryGetProperty("kind", out var k) ? k.GetString() ?? "related" : "related";
                    var target = edge.TryGetProperty("target_id", out var t) ? t.GetString() ?? string.Empty : string.Empty;
                    if (!string.IsNullOrEmpty(target))
                    {
                        _ = Exec(binary, repoDir, "dep", "add", id, target, "-t", kind);
                    }
                }
            }

            MaybeGitSync(repoDir, syncRemote, push: true);
            var now = TimeProvider.System.GetUtcNow();
            var dto = new ItemDto(id, repo, title, priority, "Open", [], [], null, notes, now, now);
            var outJson = JsonSerializer.Serialize(dto, jsonOpts);
            Console.WriteLine(outJson);
            return 0;
        }
        case "claim":
        {
            var id = root.GetProperty("id").GetString() ?? string.Empty;
            var worker = root.GetProperty("worker").GetString() ?? string.Empty;
            var ran = Exec(binary, repoDir, "update", id, "--claim", "--assignee", worker);
            MaybeGitSync(repoDir, syncRemote, push: true);
            var outJson = JsonSerializer.Serialize(new { ok = ran.Code == 0 }, jsonOpts);
            Console.WriteLine(outJson);
            return 0;
        }
        case "close":
        {
            var id = root.GetProperty("id").GetString() ?? string.Empty;
            var resolution = root.TryGetProperty("resolution", out var res) && res.ValueKind == JsonValueKind.String ? res.GetString() ?? string.Empty : string.Empty;
            var ran = string.IsNullOrWhiteSpace(resolution)
                ? Exec(binary, repoDir, "close", id)
                : Exec(binary, repoDir, "close", id, "--reason", resolution);
            MaybeGitSync(repoDir, syncRemote, push: true);
            var outJson = JsonSerializer.Serialize(new { ok = ran.Code == 0 }, jsonOpts);
            Console.WriteLine(outJson);
            return 0;
        }
        default:
            Console.Error.WriteLine($"Unsupported memory op: {op}");
            return 2;
    }
}

static List<ItemDto> MapBeadsList(string rawJson, string? repoFilter, int limit)
{
    var items = new List<ItemDto>();
    if (string.IsNullOrWhiteSpace(rawJson))
    {
        return items;
    }

    using var doc = JsonDocument.Parse(rawJson);
    if (doc.RootElement.ValueKind != JsonValueKind.Array)
    {
        return items;
    }

    foreach (var el in doc.RootElement.EnumerateArray())
    {
        var id = el.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty;
        var title = el.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? string.Empty : string.Empty;
        var statusRaw = el.TryGetProperty("status", out var sEl) ? sEl.GetString() ?? "open" : "open";
        var status = statusRaw.ToLowerInvariant() switch
        {
            "in_progress" or "inprogress" => "InProgress",
            "blocked" => "Blocked",
            "closed" => "Closed",
            _ => "Open",
        };
        var prioNum = el.TryGetProperty("priority", out var pEl) && pEl.ValueKind == JsonValueKind.Number ? pEl.GetInt32() : 2;
        var priority = $"P{Math.Clamp(prioNum, 0, 3).ToString(CultureInfo.InvariantCulture)}";

        var repo = "estate";
        var tags = new List<string>();
        if (el.TryGetProperty("labels", out var lbl) && lbl.ValueKind == JsonValueKind.Array)
        {
            foreach (var l in lbl.EnumerateArray())
            {
                var val = l.GetString() ?? string.Empty;
                if (val.StartsWith("repo:", StringComparison.OrdinalIgnoreCase))
                {
                    repo = val[5..];
                }
                else if (!string.IsNullOrEmpty(val))
                {
                    tags.Add(val);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(repoFilter) && !string.Equals(repo, repoFilter, StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        var claimedBy = el.TryGetProperty("assignee", out var aEl) && aEl.ValueKind == JsonValueKind.String ? aEl.GetString() : null;
        var notes = el.TryGetProperty("description", out var dEl) && dEl.ValueKind == JsonValueKind.String ? dEl.GetString() : null;
        items.Add(new ItemDto(id, repo, title, priority, status, tags, [], claimedBy, notes, null, null));
        if (items.Count >= limit)
        {
            break;
        }
    }

    return items;
}

static List<ItemDto> LoadAllItems(string itemsDir, JsonSerializerOptions jsonOpts)
{
    var list = new List<ItemDto>();
    foreach (var file in Directory.EnumerateFiles(itemsDir, "*.json", SearchOption.TopDirectoryOnly))
    {
        var item = JsonSerializer.Deserialize<ItemDto>(File.ReadAllText(file, Encoding.UTF8), jsonOpts);
        if (item is not null)
        {
            list.Add(item);
        }
    }

    return list;
}

static List<ItemDto> FilterItems(List<ItemDto> all, string? repoFilter, bool readyOnly, int limit)
{
    var byId = all.ToDictionary(static i => i.Id, StringComparer.OrdinalIgnoreCase);
    var blockedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    foreach (var item in all)
    {
        if (string.Equals(item.Status, "Closed", StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        foreach (var edge in item.Edges)
        {
            if (string.Equals(edge.Kind, "blocks", StringComparison.OrdinalIgnoreCase))
            {
                blockedIds.Add(edge.TargetId);
            }
            else if (string.Equals(edge.Kind, "blocked-by", StringComparison.OrdinalIgnoreCase)
                && (!byId.TryGetValue(edge.TargetId, out var blocker) || !string.Equals(blocker.Status, "Closed", StringComparison.OrdinalIgnoreCase)))
            {
                blockedIds.Add(item.Id);
            }
        }
    }

    return
    [
        .. all
            .Where(i => string.IsNullOrWhiteSpace(repoFilter) || string.Equals(i.Repo, repoFilter, StringComparison.OrdinalIgnoreCase))
            .Where(i => !readyOnly || (string.Equals(i.Status, "Open", StringComparison.OrdinalIgnoreCase) && !blockedIds.Contains(i.Id)))
            .OrderBy(static i => PriorityRank(i.Priority))
            .ThenBy(static i => i.CreatedAt ?? DateTimeOffset.MinValue)
            .ThenBy(static i => i.Id, StringComparer.Ordinal)
            .Take(limit),
    ];
}

static int PriorityRank(string priority) => priority.ToUpperInvariant() switch
{
    "P0" => 0,
    "P1" => 1,
    "P2" => 2,
    "P3" => 3,
    _ => 4,
};

static string GenerateId(string repo, string title, DateTimeOffset now)
{
    var nonce = RandomNumberGenerator.GetInt32(int.MaxValue).ToString(CultureInfo.InvariantCulture);
    var material = $"{repo}\n{title}\n{now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)}\n{nonce}";
    var hash = SHA256.HashData(Encoding.UTF8.GetBytes(material));
    return $"mem-{Convert.ToHexStringLower(hash.AsSpan(0, 4))}";
}

static void CommitFile(string repoDir, string relativePath, string message)
{
    _ = Exec("git", repoDir, "add", relativePath);
    _ = Exec("git", repoDir, "commit", "-m", message);
}

[System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Deserialized by System.Text.Json")]
internal sealed record EdgeDto(string Kind, string TargetId);

internal sealed record ItemDto(
    string Id,
    string Repo,
    string Title,
    string Priority,
    string Status,
    IReadOnlyList<string> Tags,
    IReadOnlyList<EdgeDto> Edges,
    string? ClaimedBy,
    string? Notes,
    DateTimeOffset? CreatedAt,
    DateTimeOffset? UpdatedAt);
