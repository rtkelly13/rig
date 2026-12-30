using System.Text.Json;
using System.Text.Json.Serialization;
using Rig.Core.Processes;

namespace Rig.Core.Bots;

/// <summary>One work item stored in the factory memory backend (Beads or local fallback).</summary>
/// <param name="Id">Unique memory item identifier.</param>
/// <param name="Title">Short title of the item.</param>
/// <param name="Status">Lifecycle status (for example, <c>open</c> or <c>in_progress</c>).</param>
/// <param name="Labels">Labels attached to the item.</param>
/// <param name="Description">Optional longer description.</param>
public sealed record MemoryItem(
    string Id,
    string Title,
    string Status,
    IReadOnlyList<string> Labels,
    string? Description = null);

/// <summary>Result of pulling or pushing memory state with the backing store.</summary>
/// <param name="Ok">Whether the sync succeeded.</param>
/// <param name="Backend">Active backend name (<c>beads</c> or <c>local-fallback</c>).</param>
/// <param name="Detail">Diagnostic detail or output summary.</param>
public sealed record MemorySyncResult(bool Ok, string Backend, string Detail);

/// <summary>
/// Port for shared factory working memory (Beads <c>rtkelly-labs/estate-memory</c>, with local SQLite fallback
/// when <c>bd</c> is unavailable on the host).
/// </summary>
public interface IMemoryStore
{
    /// <summary>Name of the active backend (<c>beads</c> or <c>local-fallback</c>).</summary>
    string BackendName { get; }

    /// <summary>Pulls remote memory state before reads or claims.</summary>
    Task<MemorySyncResult> SyncPullAsync(CancellationToken cancellationToken = default);

    /// <summary>Lists ready work items, optionally filtered by <paramref name="label"/>.</summary>
    Task<IReadOnlyList<MemoryItem>> ListReadyAsync(string? label = null, CancellationToken cancellationToken = default);

    /// <summary>Records a note on an existing item and pushes state.</summary>
    Task RecordNoteAsync(string itemId, string note, CancellationToken cancellationToken = default);

    /// <summary>Creates a follow-up item and pushes state, returning the new item id.</summary>
    Task<string> CreateFollowUpAsync(
        string title,
        string description,
        IReadOnlyList<string>? labels = null,
        CancellationToken cancellationToken = default);

    /// <summary>Pushes local memory writes to the remote backend.</summary>
    Task<MemorySyncResult> SyncPushAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Upstream Beads (<c>bd</c>) implementation of <see cref="IMemoryStore"/> targeting <c>rtkelly-labs/estate-memory</c>.
/// Runs <c>bd dolt pull</c> before reads and <c>bd dolt push</c> after writes; never treats
/// <c>.beads/issues.jsonl</c> as source of truth.
/// </summary>
public sealed class BeadsMemoryStore : IMemoryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly IProc _proc;
    private readonly string _repositoryPath;
    private readonly string _bdExecutable;

    /// <summary>Creates a Beads memory store pointed at <paramref name="repositoryPath"/>.</summary>
    public BeadsMemoryStore(IProc proc, string repositoryPath, string bdExecutable = "bd")
    {
        ArgumentNullException.ThrowIfNull(proc);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(bdExecutable);
        _proc = proc;
        _repositoryPath = repositoryPath;
        _bdExecutable = bdExecutable;
    }

    /// <inheritdoc />
    public string BackendName => "beads";

    /// <inheritdoc />
    public async Task<MemorySyncResult> SyncPullAsync(CancellationToken cancellationToken = default)
    {
        var ran = await RunBdAsync(["dolt", "pull"], cancellationToken).ConfigureAwait(false);
        return new MemorySyncResult(
            ran.Ok,
            BackendName,
            ran.Ok ? (string.IsNullOrWhiteSpace(ran.Out) ? "pulled" : ran.Out.Trim()) : ran.Err.Trim());
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MemoryItem>> ListReadyAsync(string? label = null, CancellationToken cancellationToken = default)
    {
        var pull = await SyncPullAsync(cancellationToken).ConfigureAwait(false);
        if (!pull.Ok)
        {
            throw new InvalidOperationException($"bd dolt pull failed: {pull.Detail}");
        }

        List<string> args = ["ready", "--json"];
        if (!string.IsNullOrWhiteSpace(label))
        {
            args.Add("--label");
            args.Add(label.Trim());
        }

        var ran = await RunBdAsync(args, cancellationToken).ConfigureAwait(false);
        ran.EnsureOk([_bdExecutable, .. args]);

        var trimmed = ran.Out.Trim();
        if (trimmed.Length == 0 || trimmed == "null")
        {
            return [];
        }

        var rows = JsonSerializer.Deserialize<List<BeadsIssueWire>>(trimmed, JsonOptions) ?? [];
        var items = rows
            .Where(row => !string.IsNullOrWhiteSpace(row.Id))
            .Select(row => new MemoryItem(
                row.Id,
                row.Title ?? string.Empty,
                string.IsNullOrWhiteSpace(row.Status) ? "open" : row.Status,
                row.Labels ?? [],
                row.Description))
            .ToList();

        if (!string.IsNullOrWhiteSpace(label))
        {
            items = [.. items.Where(item => item.Labels.Contains(label.Trim(), StringComparer.OrdinalIgnoreCase))];
        }

        return items;
    }

    /// <inheritdoc />
    public async Task RecordNoteAsync(string itemId, string note, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        ArgumentException.ThrowIfNullOrWhiteSpace(note);

        string[] args = ["update", itemId.Trim(), "--notes", note];
        var ran = await RunBdAsync(args, cancellationToken).ConfigureAwait(false);
        ran.EnsureOk([_bdExecutable, .. args]);

        var push = await SyncPushAsync(cancellationToken).ConfigureAwait(false);
        if (!push.Ok)
        {
            throw new InvalidOperationException($"bd dolt push failed: {push.Detail}");
        }
    }

    /// <inheritdoc />
    public async Task<string> CreateFollowUpAsync(
        string title,
        string description,
        IReadOnlyList<string>? labels = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(description);

        List<string> args = ["create", "--title", title, "--description", description, "--json"];
        if (labels is not null)
        {
            foreach (var label in labels)
            {
                if (!string.IsNullOrWhiteSpace(label))
                {
                    args.Add("--label");
                    args.Add(label.Trim());
                }
            }
        }

        var ran = await RunBdAsync(args, cancellationToken).ConfigureAwait(false);
        ran.EnsureOk([_bdExecutable, .. args]);

        var createdId = ParseCreatedId(ran.Out);

        var push = await SyncPushAsync(cancellationToken).ConfigureAwait(false);
        if (!push.Ok)
        {
            throw new InvalidOperationException($"bd dolt push failed: {push.Detail}");
        }

        return createdId;
    }

    /// <inheritdoc />
    public async Task<MemorySyncResult> SyncPushAsync(CancellationToken cancellationToken = default)
    {
        var ran = await RunBdAsync(["dolt", "push"], cancellationToken).ConfigureAwait(false);
        return new MemorySyncResult(
            ran.Ok,
            BackendName,
            ran.Ok ? (string.IsNullOrWhiteSpace(ran.Out) ? "pushed" : ran.Out.Trim()) : ran.Err.Trim());
    }

    private Task<Ran> RunBdAsync(IReadOnlyList<string> args, CancellationToken cancellationToken) =>
        _proc.RunAsync(
            new ProcRequest([_bdExecutable, .. args])
            {
                WorkingDirectory = _repositoryPath,
            },
            cancellationToken);

    private static string ParseCreatedId(string stdout)
    {
        var trimmed = stdout.Trim();
        if (trimmed.Length > 0 && trimmed[0] == '{')
        {
            var wire = JsonSerializer.Deserialize<BeadsIssueWire>(trimmed, JsonOptions);
            if (!string.IsNullOrWhiteSpace(wire?.Id))
            {
                return wire.Id;
            }
        }

        if (trimmed.Length > 0)
        {
            return trimmed.Split(['\r', '\n', ' '], StringSplitOptions.RemoveEmptyEntries)[0];
        }

        throw new InvalidDataException("bd create did not return an issue id.");
    }

    private sealed record BeadsIssueWire(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("title")] string? Title,
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("labels")] List<string>? Labels,
        [property: JsonPropertyName("description")] string? Description);
}

/// <summary>
/// Local SQLite fallback implementation of <see cref="IMemoryStore"/> persisted in <c>factory_events</c> under stream
/// <c>memory/local</c>. Used only when upstream <c>bd</c> is not installed or no estate-memory checkout exists.
/// </summary>
public sealed class LocalFallbackMemoryStore : IMemoryStore
{
    private const string MemoryStream = "memory/local";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private readonly FactoryEventLedger _ledger;
    private readonly TimeProvider _clock;

    /// <summary>Creates a local fallback memory store backed by <paramref name="dbPath"/>.</summary>
    public LocalFallbackMemoryStore(string dbPath, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        _clock = clock ?? TimeProvider.System;
        _ledger = new FactoryEventLedger(dbPath, _clock);
    }

    /// <inheritdoc />
    public string BackendName => "local-fallback";

    /// <inheritdoc />
    public Task<MemorySyncResult> SyncPullAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new MemorySyncResult(true, BackendName, "local SQLite fallback (bd unavailable)"));

    /// <inheritdoc />
    public Task<IReadOnlyList<MemoryItem>> ListReadyAsync(string? label = null, CancellationToken cancellationToken = default)
    {
        var events = _ledger.ReadStream(MemoryStream);
        var items = new Dictionary<string, MemoryItem>(StringComparer.Ordinal);
        foreach (var ev in events)
        {
            if (ev.Kind == "memory_item_created")
            {
                var created = JsonSerializer.Deserialize<CreatedPayload>(ev.PayloadJson, JsonOptions);
                if (created is not null)
                {
                    items[created.Id] = new MemoryItem(created.Id, created.Title, "open", created.Labels, created.Description);
                }
            }
            else if (ev.Kind == "memory_note_recorded")
            {
                var note = JsonSerializer.Deserialize<NotePayload>(ev.PayloadJson, JsonOptions);
                if (note is not null && items.TryGetValue(note.ItemId, out var existing))
                {
                    var nextDescription = string.IsNullOrWhiteSpace(existing.Description)
                        ? note.Note
                        : $"{existing.Description}\n{note.Note}";
                    items[note.ItemId] = existing with { Description = nextDescription };
                }
            }
        }

        IEnumerable<MemoryItem> ready = items.Values.Where(item => item.Status.Equals("open", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(label))
        {
            var trimmed = label.Trim();
            ready = ready.Where(item => item.Labels.Contains(trimmed, StringComparer.OrdinalIgnoreCase));
        }

        return Task.FromResult<IReadOnlyList<MemoryItem>>([.. ready]);
    }

    /// <inheritdoc />
    public Task RecordNoteAsync(string itemId, string note, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        ArgumentException.ThrowIfNullOrWhiteSpace(note);

        var payload = JsonSerializer.Serialize(new NotePayload(itemId.Trim(), note), JsonOptions);
        _ = _ledger.Append(
            MemoryStream,
            "memory_note_recorded",
            "system",
            payload,
            $"memory:note:{itemId.Trim()}:{Guid.NewGuid():N}",
            _clock.GetUtcNow());
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<string> CreateFollowUpAsync(
        string title,
        string description,
        IReadOnlyList<string>? labels = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(description);

        var id = $"local-{Guid.NewGuid():N}"[..14];
        var labelList = labels is null ? new List<string>() : [.. labels.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim())];
        var payload = JsonSerializer.Serialize(new CreatedPayload(id, title, description, labelList), JsonOptions);
        _ = _ledger.Append(
            MemoryStream,
            "memory_item_created",
            "system",
            payload,
            $"memory:create:{id}",
            _clock.GetUtcNow());
        return Task.FromResult(id);
    }

    /// <inheritdoc />
    public Task<MemorySyncResult> SyncPushAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new MemorySyncResult(true, BackendName, "local SQLite fallback (bd unavailable)"));

    private sealed record CreatedPayload(string Id, string Title, string Description, List<string> Labels);

    private sealed record NotePayload(string ItemId, string Note);
}

/// <summary>Selects <see cref="BeadsMemoryStore"/> when <c>bd</c> is installed and a repo checkout exists, else <see cref="LocalFallbackMemoryStore"/>.</summary>
public static class MemoryStoreFactory
{
    /// <summary>Resolves the active <see cref="IMemoryStore"/> implementation for this host.</summary>
    public static IMemoryStore Resolve(
        IProc proc,
        string? beadsRepositoryPath,
        string fallbackDbPath,
        Func<string, string?>? findExecutable = null,
        Func<string, bool>? directoryExists = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(proc);
        ArgumentException.ThrowIfNullOrWhiteSpace(fallbackDbPath);

        var find = findExecutable ?? ProgramPath.Find;
        var exists = directoryExists ?? Directory.Exists;
        var bdPath = find("bd");
        if (!string.IsNullOrWhiteSpace(bdPath)
            && !string.IsNullOrWhiteSpace(beadsRepositoryPath)
            && exists(beadsRepositoryPath))
        {
            return new BeadsMemoryStore(proc, beadsRepositoryPath, bdPath);
        }

        return new LocalFallbackMemoryStore(fallbackDbPath, clock);
    }
}
