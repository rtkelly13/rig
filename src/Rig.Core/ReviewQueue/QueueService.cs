namespace Rig.Core.ReviewQueue;

/// <summary>Serialized triage operations, shared by the CLI and web UI.</summary>
/// <param name="store">Local snapshots and history.</param>
/// <param name="source">Observed GitHub state.</param>
/// <param name="output">The local, regenerable Markdown queue.</param>
public sealed class QueueService(QueueStore store, IQueueSource source, string output) : IDisposable
{
    private static readonly string[] Kinds = ["pr", "issue"];
    private readonly SemaphoreSlim _serial = new(1, 1);
    private int _done;
    private int _total;

    /// <summary>How many GitHub reads a refresh runs at once.</summary>
    public const int Concurrency = 4;

    /// <inheritdoc/>
    public void Dispose() => _serial.Dispose();

    /// <summary>Fetch every observation before committing; a failed GitHub read leaves snapshots and Markdown alone.</summary>
    public async Task<IReadOnlyList<QueueEntry>> RefreshAsync(string registry, CancellationToken cancellationToken = default)
    {
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Initialize the database before observing, as the previous command did.
            store.Read();
            var repos = source.Repositories(registry);
            Interlocked.Exchange(ref _done, 0);
            Volatile.Write(ref _total, repos.Count);
            var fetched = new IReadOnlyList<QueueItem>[repos.Count];
            await Bounded(repos.Count, async (index, token) =>
            {
                var found = new List<QueueItem>();
                foreach (var kind in Kinds)
                {
                    found.AddRange(await source.FetchAsync(repos[index], kind, token).ConfigureAwait(false));
                }

                fetched[index] = found;
                Interlocked.Increment(ref _done);
            }, cancellationToken).ConfigureAwait(false);
            var items = fetched.SelectMany(found => found).ToList();

            var references = items.Select(item => item.Reference).ToHashSet(StringComparer.Ordinal);
            var previous = store.Read();
            items.AddRange(previous
                .Where(entry => !repos.Contains(entry.Item.Repo, StringComparer.Ordinal) && entry.Item.InScope)
                .Select(entry => entry.Item with { InScope = false }));
            var missing = previous
                .Where(entry => repos.Contains(entry.Item.Repo, StringComparer.Ordinal) && entry.Item.State == "OPEN" && !references.Contains(entry.Item.Reference))
                .Select(entry => entry.Item)
                .ToList();
            var observed = new QueueItem[missing.Count];
            await Bounded(missing.Count, async (index, token) =>
                observed[index] = await source.ObserveAsync(missing[index], token).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            items.AddRange(observed);

            var retained = previous.Where(entry => entry.Events.Any(e => e.Action is "archived" or "reviewed" or "changes_requested"))
                .Select(entry => entry.Item.Reference).ToHashSet(StringComparer.Ordinal);
            var active = items.Where(item => item.InScope && retained.Contains(item.Reference)).ToList();
            var discussions = new DiscussionImport[active.Count];
            await Bounded(active.Count, async (index, token) =>
                discussions[index] = new DiscussionImport(active[index], await source.ActivityAsync(active[index], token).ConfigureAwait(false)), cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            store.Update(writer =>
            {
                writer.Save(items);
                foreach (var discussion in discussions)
                {
                    writer.ImportActivity(discussion.Item, discussion.Activity);
                }
            });
            return Project();
        }
        finally
        {
            Volatile.Write(ref _total, 0);
            _serial.Release();
        }
    }

    /// <summary>How far the running refresh has got through its repositories; null when none is running.</summary>
    public RefreshProgress? Progress => Volatile.Read(ref _total) is > 0 and var total ? new RefreshProgress(Volatile.Read(ref _done), total) : null;

    // GitHub's secondary limits punish bursts, so reads overlap only a few at a time.
    private static Task Bounded(int count, Func<int, CancellationToken, ValueTask> body, CancellationToken cancellationToken) =>
        Parallel.ForEachAsync(
            Enumerable.Range(0, count),
            new ParallelOptions { MaxDegreeOfParallelism = Concurrency, CancellationToken = cancellationToken },
            body);

    /// <summary>One bounded observation of a selected item; callers own the polling lifecycle.</summary>
    public async Task<QueueItem> WatchAsync(string repo, int number, CancellationToken cancellationToken = default)
    {
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previous = store.Read().FirstOrDefault(entry => entry.Item.Repo == repo && entry.Item.Number == number)?.Item
                ?? throw new ArgumentException("Unknown triage item");
            var item = await source.ObserveAsync(previous, cancellationToken).ConfigureAwait(false);
            var activity = await source.ActivityAsync(item, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            store.Update(writer =>
            {
                writer.Save([item]);
                writer.ImportActivity(item, activity);
            });
            Project();
            return item;
        }
        finally
        {
            _serial.Release();
        }
    }

    /// <summary>Reviews first observe and project the live head. A stale decision is refused after retaining that observation.</summary>
    public async Task RecordAsync(QueueInteraction request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (request.Action is "reviewed" or "changes_requested")
            {
                var previous = store.Read().FirstOrDefault(entry => entry.Item.Repo == request.Repo && entry.Item.Number == request.Number)?.Item
                    ?? throw new ArgumentException("Unknown triage item");
                var observed = await source.ObserveAsync(previous, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                store.Update(writer => writer.Save([observed]));
                Project();
            }

            cancellationToken.ThrowIfCancellationRequested();
            store.Update(writer => writer.Interact(request));
            Project();
        }
        finally
        {
            _serial.Release();
        }
    }

    private IReadOnlyList<QueueEntry> Project()
    {
        IReadOnlyList<QueueEntry> result = [];
        store.Update(writer =>
        {
            result = writer.Read();
            QueueProjection.Export(output, result);
        });
        return result;
    }

    private sealed record DiscussionImport(QueueItem Item, IReadOnlyList<QueueActivity> Activity);
}
