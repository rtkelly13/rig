using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Tests.Commands;

public sealed class CliServicesTests
{
    [Fact]
    public void Lookup_returns_the_registered_instance_and_null_for_unregistered_types()
    {
        var streams = new CliStreams(TextWriter.Null, TextWriter.Null);
        var services = new CliServices().Add(streams);

        Assert.Same(streams, services.GetService(typeof(CliStreams)));
        Assert.Same(services, services.GetService(typeof(IServiceProvider)));
        Assert.Null(services.GetService(typeof(string)));
    }

    [Fact]
    public async Task Concurrent_async_scopes_do_not_bleed_across_parallel_flows()
    {
        var firstReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new CliServices().Add("alpha");
        var second = new CliServices().Add("beta");

        static async Task<string?> ProbeAsync(CliServices services, TaskCompletionSource mine, TaskCompletionSource other)
        {
            using var scope = CliServices.Use(services);
            mine.SetResult();
            await other.Task.WaitAsync(TestContext.Current.CancellationToken);
            return (string?)DotMake.CommandLine.Cli.Ext.GetServiceProvider()?.GetService(typeof(string));
        }

        var results = await Task.WhenAll(
            ProbeAsync(first, firstReady, secondReady),
            ProbeAsync(second, secondReady, firstReady));
        Assert.Equal(["alpha", "beta"], results);
    }
}
