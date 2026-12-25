using System.Net;
using System.Text.Json.Nodes;
using Rig.Core.Roots;
using Rig.Web.Tests.Fakes;

namespace Rig.Web.Tests;

/// <summary>The host's own endpoints, answered as the recorded server answered them.</summary>
public sealed class HostRoutesTests : IAsyncLifetime
{
    private readonly EstateTree _tree = new();
    private RigWebHost? _host;
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await RigWebHost.CreateAsync(_tree.Settings());
        await _host.StartAsync(TestContext.Current.CancellationToken);
        _client = new HttpClient { BaseAddress = _host.Address };
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        _tree.Dispose();
    }

    [Fact]
    public async Task Estate_matches_the_recorded_answer()
    {
        using var response = await _client.GetAsync(new Uri("/api/estate", UriKind.Relative), TestContext.Current.CancellationToken);

        var recorded = JsonNode.Parse(await File.ReadAllTextAsync(Path.Join(AppContext.BaseDirectory, "Recorded", "estate.json"), TestContext.Current.CancellationToken));
        var actual = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(JsonNode.DeepEquals(recorded, actual), actual?.ToJsonString());
        Assert.Equal("application/json; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"), "the cards name private repositories, so no other site may read them");
    }

    [Fact]
    public async Task The_estate_says_what_is_wrong_when_the_overlay_folder_goes_missing_while_it_runs()
    {
        var own = Path.Join(_tree.Root, "own");
        Directory.CreateDirectory(own);
        await using var host = await RigWebHost.CreateAsync(_tree.Settings() with { Overlay = ConfigOverlay.Resolve(own, _tree.Root, _tree.Root) }, cancellationToken: TestContext.Current.CancellationToken);
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = new HttpClient { BaseAddress = host.Address };

        using var before = await client.GetAsync(new Uri("/api/estate", UriKind.Relative), TestContext.Current.CancellationToken);
        Directory.Delete(own);
        using var after = await client.GetAsync(new Uri("/api/estate", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, after.StatusCode);
        var body = JsonNode.Parse(await after.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Contains(own, (string?)body["error"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Status_names_the_environment_port_and_database()
    {
        using var response = await _client.GetAsync(new Uri("/api/status", UriKind.Relative), TestContext.Current.CancellationToken);

        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal("PREVIEW", (string?)body["environment"]);
        Assert.Equal(_host!.Address.Port, (int?)body["port"]);
        Assert.True((bool?)body["is_preview"]);
        Assert.Equal(Path.Join(_tree.Root, "rig.db"), (string?)body["db_path"]);
        AssertOpenJson(response);
    }

    [Fact]
    public async Task Mtime_is_zero_without_frontend_files()
    {
        using var response = await _client.GetAsync(new Uri("/api/dev/mtime", UriKind.Relative), TestContext.Current.CancellationToken);

        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal(0.0, (double?)body["mtime"]);
        Assert.Equal(0.0, (double?)body["css_mtime"]);
        Assert.True((bool?)body["is_preview"]);
        AssertOpenJson(response);
    }

    [Fact]
    public async Task Mtime_reports_the_newest_watched_file_and_the_newest_stylesheet()
    {
        _tree.Write("templates/index.html", "<html>");
        _tree.Write("templates/app_assets/app.css", "body{}");
        var html = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);
        var css = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        File.SetLastWriteTimeUtc(Path.Join(_tree.Templates, "index.html"), html.UtcDateTime);
        File.SetLastWriteTimeUtc(Path.Join(_tree.Templates, "app_assets", "app.css"), css.UtcDateTime);

        using var response = await _client.GetAsync(new Uri("/api/dev/mtime", UriKind.Relative), TestContext.Current.CancellationToken);

        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal(html.ToUnixTimeSeconds(), (double?)body["mtime"]);
        Assert.Equal(css.ToUnixTimeSeconds(), (double?)body["css_mtime"]);
    }

    [Fact]
    public async Task A_path_nobody_owns_is_a_404()
    {
        using var response = await _client.GetAsync(new Uri("/api/nothing", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Backup_writes_a_copy_beside_the_shared_database()
    {
        using (var connection = Rig.Core.Storage.RigDatabase.Open(Path.Join(_tree.Root, "rig.db")))
        {
            Assert.NotNull(connection);
        }

        using var response = await _client.PostAsync(new Uri("/api/db/backup", UriKind.Relative), content: null, TestContext.Current.CancellationToken);

        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok", (string?)body["status"]);
        var file = (string?)body["backup_file"];
        Assert.NotNull(file);
        Assert.StartsWith(Path.Join(_tree.Root, "backups"), file, StringComparison.Ordinal);
        Assert.True(File.Exists(file));
        AssertOpenJson(response);
    }

    [Fact]
    public async Task Backup_failure_is_a_500_envelope()
    {
        using (Rig.Core.Storage.RigDatabase.Open(Path.Join(_tree.Root, "rig.db")))
        {
        }

        await File.WriteAllTextAsync(Path.Join(_tree.Root, "backups"), "not a directory", TestContext.Current.CancellationToken);

        using var response = await _client.PostAsync(new Uri("/api/db/backup", UriKind.Relative), content: null, TestContext.Current.CancellationToken);

        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("Database backup failed", (string?)body["error"], StringComparison.Ordinal);
    }

    private static void AssertOpenJson(HttpResponseMessage response)
    {
        Assert.Equal("application/json; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Equal("*", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.Null(response.Headers.CacheControl);
    }
}
