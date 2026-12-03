using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Rig.Core.Memory;
using Rig.Core.Tests.Fakes;
using Rig.Web.Tests.Fakes;

namespace Rig.Web.Tests;

/// <summary>The build gate's endpoints: agents ask before a shell command and are told to pass, go ahead or wait.</summary>
public sealed class GateRoutesTests : IAsyncLifetime
{
    private readonly EstateTree _tree = new();
    private RigWebHost? _host;
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        var gate = new BuildGate(BuildGateRules.Default(), 1, new FakeMemoryProbe(), TimeProvider.System);
        _host = await RigWebHost.CreateAsync(_tree.Settings(), gate: gate);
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
    public async Task A_command_that_is_not_a_build_passes()
    {
        var answer = await Ask("""{"ticket":"t1","session":"s1","command":"git status"}""");

        Assert.Equal("pass", (string?)answer["verdict"]);
    }

    [Fact]
    public async Task The_second_build_waits_and_status_names_the_first()
    {
        Assert.Equal("granted", (string?)(await Ask("""{"ticket":"t1","session":"s1","command":"dotnet build"}"""))["verdict"]);
        var second = await Ask("""{"ticket":"t2","session":"s2","command":"dotnet test"}""");

        Assert.Equal("wait", (string?)second["verdict"]);
        using var status = await _client.GetAsync(new Uri("/api/gate", UriKind.Relative), TestContext.Current.CancellationToken);
        var body = JsonNode.Parse(await status.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Contains("session s1", (string?)body["reason"], StringComparison.Ordinal);
        Assert.False(status.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task A_form_post_is_refused()
    {
        using var content = new StringContent("""{"ticket":"t1","session":"s1","command":"dotnet build"}""", Encoding.UTF8, "text/plain");
        using var response = await _client.PostAsync(new Uri("/api/gate/build", UriKind.Relative), content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Theory]
    [InlineData("""{"session":"s1","command":"dotnet build"}""")]
    [InlineData("""{"ticket":"","session":"s1","command":"dotnet build"}""")]
    [InlineData("not json")]
    public async Task A_body_that_is_not_a_request_is_a_bad_request(string body)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await _client.PostAsync(new Uri("/api/gate/build", UriKind.Relative), content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private async Task<JsonNode> Ask(string body)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await _client.PostAsync(new Uri("/api/gate/build", UriKind.Relative), content, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
    }
}
