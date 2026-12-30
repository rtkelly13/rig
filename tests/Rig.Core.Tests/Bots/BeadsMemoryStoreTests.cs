using Rig.Core.Bots;
using Rig.Core.Processes;
using Rig.Core.Tests.Fakes;
using Rig.Core.Tests.Otel;

namespace Rig.Core.Tests.Bots;

/// <summary>Tests for <see cref="BeadsMemoryStore"/>, <see cref="LocalFallbackMemoryStore"/>, and <see cref="MemoryStoreFactory"/>.</summary>
public sealed class BeadsMemoryStoreTests : IDisposable
{
    private readonly TempDir _temp = new();

    private string DbPath => Path.Join(_temp.Path, "rig.db");

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task BeadsMemoryStore_runs_dolt_pull_before_reads_and_dolt_push_after_writes()
    {
        var ct = TestContext.Current.CancellationToken;
        var repoPath = "/code/rtkelly-labs/estate-memory";
        var proc = new FakeProc()
            .AnswerIn(repoPath, new Ran(0, "up to date\n", string.Empty), "bd", "dolt", "pull")
            .AnswerIn(repoPath, new Ran(0, "pushed\n", string.Empty), "bd", "dolt", "push")
            .AnswerIn(
                repoPath,
                new Ran(0, """[{"id":"em-kdn","title":"Wire Beads","status":"open","labels":["factory"],"description":"desc"}]""", string.Empty),
                "bd", "ready", "--json")
            .AnswerIn(repoPath, new Ran(0, """{"id":"em-999"}""", string.Empty), "bd", "create")
            .AnswerIn(repoPath, new Ran(0, string.Empty, string.Empty), "bd", "update");

        var store = new BeadsMemoryStore(proc, repoPath);
        Assert.Equal("beads", store.BackendName);

        var items = await store.ListReadyAsync("factory", ct);
        Assert.Single(items);
        Assert.Equal("em-kdn", items[0].Id);

        var createdId = await store.CreateFollowUpAsync("Follow up", "Check PR", ["shepherd"], ct);
        Assert.Equal("em-999", createdId);

        await store.RecordNoteAsync("em-999", "verified fix", ct);

        // Verify ordering: pull -> ready, create -> push, update -> push.
        var commands = proc.Requests.Select(r => string.Join(' ', r.Argv.Take(3))).ToArray();
        Assert.Equal("bd dolt pull", commands[0]);
        Assert.Equal("bd ready --json", commands[1]);
        Assert.Equal("bd create --title", commands[2]);
        Assert.Equal("bd dolt push", commands[3]);
        Assert.Equal("bd update em-999", commands[4]);
        Assert.Equal("bd dolt push", commands[5]);
        Assert.All(proc.Requests, r => Assert.Equal(repoPath, r.WorkingDirectory));
    }

    [Fact]
    public async Task LocalFallbackMemoryStore_persists_items_and_notes_in_sqlite_when_bd_is_missing()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        var proc = new FakeProc();

        var resolved = MemoryStoreFactory.Resolve(
            proc,
            beadsRepositoryPath: "/code/rtkelly-labs/estate-memory",
            fallbackDbPath: DbPath,
            findExecutable: _ => null,
            directoryExists: _ => true,
            clock: clock);

        Assert.IsType<LocalFallbackMemoryStore>(resolved);
        Assert.Equal("local-fallback", resolved.BackendName);

        Assert.True((await resolved.SyncPullAsync(ct)).Ok);
        var id = await resolved.CreateFollowUpAsync("Check failure", "CI failed on PR #42", ["shepherd", "ci"], ct);
        await resolved.RecordNoteAsync(id, "Escalated to Asking", ct);
        Assert.True((await resolved.SyncPushAsync(ct)).Ok);

        // Reload via a fresh instance to prove persistence in factory_events.
        var reloaded = new LocalFallbackMemoryStore(DbPath, clock);
        var all = await reloaded.ListReadyAsync(cancellationToken: ct);
        var item = Assert.Single(all);
        Assert.Equal(id, item.Id);
        Assert.Contains("Escalated to Asking", item.Description, StringComparison.Ordinal);

        Assert.Single(await reloaded.ListReadyAsync("shepherd", ct));
        Assert.Empty(await reloaded.ListReadyAsync("other-label", ct));
    }

    [Fact]
    public void MemoryStoreFactory_selects_BeadsMemoryStore_when_bd_and_repo_exist()
    {
        var store = MemoryStoreFactory.Resolve(
            new FakeProc(),
            beadsRepositoryPath: "/code/rtkelly-labs/estate-memory",
            fallbackDbPath: DbPath,
            findExecutable: name => name == "bd" ? "/opt/homebrew/bin/bd" : null,
            directoryExists: path => path == "/code/rtkelly-labs/estate-memory");

        Assert.IsType<BeadsMemoryStore>(store);
        Assert.Equal("beads", store.BackendName);
    }

    [Fact]
    public async Task BeadsMemoryStore_handles_empty_output_plain_ids_and_sync_failures()
    {
        var ct = TestContext.Current.CancellationToken;
        var repoPath = "/code/rtkelly-labs/estate-memory";

        // Empty / null ready list and plain-text create id.
        var okProc = new FakeProc()
            .AnswerIn(repoPath, new Ran(0, string.Empty, string.Empty), "bd", "dolt", "pull")
            .AnswerIn(repoPath, new Ran(0, string.Empty, string.Empty), "bd", "dolt", "push")
            .AnswerIn(repoPath, new Ran(0, "null\n", string.Empty), "bd", "ready", "--json")
            .AnswerIn(repoPath, new Ran(0, "em-plain-1 created\n", string.Empty), "bd", "create");
        var store = new BeadsMemoryStore(okProc, repoPath);
        Assert.Empty(await store.ListReadyAsync(cancellationToken: ct));
        Assert.Equal("em-plain-1", await store.CreateFollowUpAsync("Title", "Desc", null, ct));

        // Empty create stdout throws InvalidDataException.
        okProc.AnswerIn(repoPath, new Ran(0, "   ", string.Empty), "bd", "create");
        await Assert.ThrowsAsync<InvalidDataException>(() => store.CreateFollowUpAsync("Title", "Desc", null, ct));

        // Failed pull throws on ListReadyAsync.
        var failPullProc = new FakeProc()
            .AnswerIn(repoPath, new Ran(1, string.Empty, "network error"), "bd", "dolt", "pull");
        var failPullStore = new BeadsMemoryStore(failPullProc, repoPath);
        await Assert.ThrowsAsync<InvalidOperationException>(() => failPullStore.ListReadyAsync(cancellationToken: ct));

        // Failed push throws on RecordNoteAsync and CreateFollowUpAsync.
        var failPushProc = new FakeProc()
            .AnswerIn(repoPath, new Ran(0, string.Empty, string.Empty), "bd", "update")
            .AnswerIn(repoPath, new Ran(0, """{"id":"em-2"}""", string.Empty), "bd", "create")
            .AnswerIn(repoPath, new Ran(1, string.Empty, "push rejected"), "bd", "dolt", "push");
        var failPushStore = new BeadsMemoryStore(failPushProc, repoPath);
        await Assert.ThrowsAsync<InvalidOperationException>(() => failPushStore.RecordNoteAsync("em-2", "note", ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => failPushStore.CreateFollowUpAsync("Title", "Desc", ["a"], ct));

        // LocalFallbackMemoryStore appends multiple notes cleanly.
        var local = new LocalFallbackMemoryStore(DbPath);
        var id = await local.CreateFollowUpAsync("Item", "", ["x"], ct);
        await local.RecordNoteAsync(id, "first note", ct);
        await local.RecordNoteAsync(id, "second note", ct);
        var items = await local.ListReadyAsync(cancellationToken: ct);
        Assert.Contains("first note\nsecond note", items[0].Description, StringComparison.Ordinal);
    }
}
