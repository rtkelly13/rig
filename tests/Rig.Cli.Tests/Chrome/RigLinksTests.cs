using System.CommandLine;
using Rig.Cli.Chrome;
using Rig.Core.Chrome;

namespace Rig.Cli.Tests.Chrome;

/// <summary>
/// <see cref="RigLinks"/> and <c>rig open</c> over a stub router: when a page is routed, when it falls back to the default
/// browser, and what is reported. <see cref="LinkRouter"/>'s own tests hold the window logic.
/// </summary>
public sealed class RigLinksTests : IDisposable
{
    private static readonly Uri Page = new("https://github.com/rtkelly13/rig");

    private readonly List<Uri> _routed = [];
    private readonly List<Uri> _fallback = [];
    private readonly StringWriter _log = new();

    public void Dispose() => _log.Dispose();

    [Fact]
    public void A_routed_page_that_lands_is_not_opened_again_or_logged()
    {
        var outcome = Links(page => Route(page, new LinkOutcome(true, "opened in Rig links"))).Open(Page);

        Assert.Equal(new LinkOutcome(true, "opened in Rig links"), outcome);
        Assert.Equal([Page], _routed);
        Assert.Empty(_fallback);
        Assert.Empty(_log.ToString());
    }

    [Fact]
    public void A_routed_page_that_does_not_land_is_logged_but_not_opened_twice()
    {
        var outcome = Links(page => Route(page, new LinkOutcome(false, "2 tabs opened at once"))).Open(Page);

        Assert.False(outcome.Landed);
        Assert.Empty(_fallback);
        Assert.Equal("rig links: 2 tabs opened at once" + Environment.NewLine, _log.ToString());
    }

    [Fact]
    public void A_failing_router_falls_back_to_the_default_browser()
    {
        var outcome = Links(_ => throw new InvalidOperationException("Chrome is not running")).Open(Page);

        Assert.Equal(new LinkOutcome(false, "opened in the default browser"), outcome);
        Assert.Equal([Page], _fallback);
        Assert.Contains("could not route https://github.com/rtkelly13/rig: Chrome is not running; using the default browser.", _log.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_router_or_for_a_non_web_page_the_default_browser_opens_it()
    {
        var file = new Uri("file:///tmp/report.html");
        var routed = Links(page => Route(page, new LinkOutcome(true, "opened in Rig links")));

        _ = new RigLinks(() => null, _fallback.Add, _log).Open(Page);
        _ = routed.Open(file);

        Assert.Equal([Page, file], _fallback);
        Assert.Empty(_routed);
    }

    [Fact]
    public void The_router_is_built_once_on_first_use()
    {
        var builds = 0;
        var links = new RigLinks(
            () =>
            {
                builds++;
                return page => Route(page, new LinkOutcome(true, "opened in Rig links"));
            },
            _fallback.Add,
            _log);

        Assert.Equal(0, builds);
        _ = links.Open(Page);
        _ = links.Open(Page);

        Assert.Equal(1, builds);
        Assert.Equal([Page, Page], _routed);
    }

    [Fact]
    public async Task Open_reports_where_the_page_went()
    {
        var (code, output, error) = await RunAsync("https://github.com/rtkelly13/rig");

        Assert.Equal(0, code);
        Assert.Equal("opened in Rig links\n", output);
        Assert.Empty(error);
    }

    [Fact]
    public async Task Open_refuses_a_relative_address()
    {
        var (code, output, error) = await RunAsync("github.com/rtkelly13/rig");

        Assert.Equal(2, code);
        Assert.Empty(output);
        Assert.Equal("rig open: not an absolute address: github.com/rtkelly13/rig\n", error);
        Assert.Empty(_routed);
    }

    private LinkOutcome Route(Uri page, LinkOutcome outcome)
    {
        _routed.Add(page);
        return outcome;
    }

    private RigLinks Links(Func<Uri, LinkOutcome> route) => new(() => route, _fallback.Add, _log);

    private async Task<(int Code, string Output, string Error)> RunAsync(string address)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var command = new OpenCommand(Links(page => Route(page, new LinkOutcome(true, "opened in Rig links"))), output, error);
        var code = await new RootCommand { command.Build() }.Parse(["open", address]).InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
