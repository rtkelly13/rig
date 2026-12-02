using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Tests.Commands;

public sealed class CliServicesTests
{
    [Fact]
    public async Task Lookup_returns_the_registered_handler_and_null_for_unregistered_types()
    {
        var services = new CliServices().Handle<string>(value => value.Length);

        var handler = Assert.IsAssignableFrom<ICliHandler<string>>(services.GetService(typeof(ICliHandler<string>)));
        Assert.Equal(5, await handler.HandleAsync("hello", TestContext.Current.CancellationToken));
        Assert.Same(services, services.GetService(typeof(IServiceProvider)));
        Assert.Null(services.GetService(typeof(ICliHandler<int>)));
    }

    [Fact]
    public async Task Concurrent_async_scopes_do_not_bleed_across_parallel_flows()
    {
        var firstReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new CliServices().Handle<string>(_ => 10);
        var second = new CliServices().Handle<string>(_ => 20);

        static async Task<int> ProbeAsync(CliServices services, TaskCompletionSource mine, TaskCompletionSource other)
        {
            using var scope = CliServices.Use(services);
            mine.SetResult();
            await other.Task.WaitAsync(TestContext.Current.CancellationToken);
            var handler = (ICliHandler<string>)DotMake.CommandLine.Cli.Ext.GetServiceProvider()!.GetService(typeof(ICliHandler<string>))!;
            return await handler.HandleAsync("x", TestContext.Current.CancellationToken);
        }

        var results = await Task.WhenAll(
            ProbeAsync(first, firstReady, secondReady),
            ProbeAsync(second, secondReady, firstReady));
        Assert.Equal([10, 20], results);
    }
}
