using Rig.Core.Otel;
using Rig.Core.Services;

namespace Rig.Core.Tests.Otel;

/// <summary>
/// <see cref="OtelMigration"/> moving an earlier collector's signal files into rig's data folder, and
/// <see cref="OtelService"/> telling an agent that runs another binary or config from rig's own. All in a temp folder.
/// </summary>
public sealed class OtelMigrationTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 11, 12, 0, 0, TimeSpan.Zero);

    private readonly TempDir temp = new();

    private string From => Path.Join(temp.Path, "earlier", "data");

    private string To => Path.Join(temp.Path, "rig", "data");

    public void Dispose() => temp.Dispose();

    [Fact]
    public void A_missing_earlier_folder_migrates_nothing()
    {
        var migrated = OtelMigration.Migrate(From, To, Now);

        Assert.True(migrated.Empty);
        Assert.False(Directory.Exists(To));
    }

    [Fact]
    public void Rig_s_own_folder_is_never_migrated_into_itself()
    {
        var active = Seed(To, "traces.jsonl", days: 1);

        var migrated = OtelMigration.Migrate(To + Path.DirectorySeparatorChar, To, Now);

        Assert.Same(Migrated.None, migrated);
        Assert.True(File.Exists(active));
    }

    [Fact]
    public void Kept_files_move_expired_ones_go_and_others_stay()
    {
        var active = Seed(From, "traces.jsonl", days: 1);
        var rotated = Seed(From, "logs-2026-11-10T08-00-00.000.jsonl", days: 1);
        var expiredActive = Seed(From, "metrics.jsonl", days: 8);
        var expiredRotated = Seed(From, "traces-2026-11-01T08-00-00.000.jsonl", days: 9);
        var other = Seed(From, "notes.jsonl", days: 30);

        var migrated = OtelMigration.Migrate(From, To, Now);

        var stamp = Now.UtcDateTime.AddDays(-1).ToString("yyyy-MM-dd'T'HH-mm-ss.fff", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal([Path.Join(To, "logs-2026-11-10T08-00-00.000.jsonl"), Path.Join(To, $"traces-{stamp}.jsonl")], migrated.Moved);
        Assert.Equal([expiredActive, expiredRotated], migrated.Pruned);
        Assert.Empty(migrated.Skipped);
        Assert.All(migrated.Moved, path => Assert.True(File.Exists(path)));
        Assert.All([active, rotated, expiredActive, expiredRotated], path => Assert.False(File.Exists(path)));
        Assert.True(File.Exists(other));
        Assert.False(File.Exists(Path.Join(To, "traces.jsonl")));
    }

    [Fact]
    public void A_file_rig_s_folder_already_has_is_left_where_it_was()
    {
        var earlier = Seed(From, "logs-2026-11-10T08-00-00.000.jsonl", days: 1);
        var ours = Seed(To, "logs-2026-11-10T08-00-00.000.jsonl", days: 1, text: "ours");

        var migrated = OtelMigration.Migrate(From, To, Now);

        Assert.Equal([earlier], migrated.Skipped);
        Assert.Empty(migrated.Moved);
        Assert.False(migrated.Empty);
        Assert.True(File.Exists(earlier));
        Assert.Equal("ours", File.ReadAllText(ours));
    }

    [Fact]
    public void An_agent_is_mismatched_unless_it_runs_rig_s_binary_and_config()
    {
        var launchd = new Launchd(new Fakes.FakeProc(), temp.Folder("agents"), "gui/501");
        var binary = Path.Join(temp.Path, "rig", "otelcol");
        var config = Path.Join(temp.Path, "rig", "otelcol.yaml");
        var log = Path.Join(temp.Path, "otelcol.log");
        var earlier = Path.Join(temp.Path, "earlier", "otelcol.yaml");

        Assert.Null(OtelService.Mismatched(launchd, binary, config));
        File.WriteAllBytes(OtelService.PlistPath(launchd), OtelService.Render(binary, config, log));
        Assert.Null(OtelService.Mismatched(launchd, binary, config));
        File.WriteAllBytes(OtelService.PlistPath(launchd), OtelService.Render(binary, earlier, log));
        Assert.Equal([binary, "--config", earlier], OtelService.Mismatched(launchd, binary, config));
        File.WriteAllText(OtelService.PlistPath(launchd), "not a plist");
        Assert.Equal([], OtelService.Mismatched(launchd, binary, config));
    }

    [Theory]
    [InlineData(new[] { "otelcol", "--config", "c.yaml" }, "c.yaml")]
    [InlineData(new[] { "otelcol", "--config" }, null)]
    [InlineData(new[] { "otelcol" }, null)]
    public void The_config_is_the_argument_after_dash_dash_config(string[] arguments, string? config) =>
        Assert.Equal(config, OtelService.ConfigOf(arguments));

    private static string Seed(string folder, string name, int days, string text = "{}")
    {
        _ = Directory.CreateDirectory(folder);
        var path = Path.Join(folder, name);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, Now.UtcDateTime.AddDays(-days));
        return path;
    }
}
