using System.Runtime.CompilerServices;
using DotMake.CommandLine;

namespace Rig.Cli.Commands;

/// <summary>
/// Executes one parsed DotMake command declaration and returns its CLI exit code.
/// Keeping DotMake DI to this single boundary keeps <c>[CliCommand]</c> classes pure option/argument schemas and keeps
/// behaviour and dependency wiring in dedicated handler classes.
/// </summary>
/// <typeparam name="TCommand">The parsed command declaration.</typeparam>
internal interface ICliHandler<in TCommand>
{
    /// <summary>Runs <paramref name="command"/> and returns the process exit code.</summary>
    Task<int> HandleAsync(TCommand command, CliContext context);
}

/// <summary>
/// Shallow handler map for DotMake's built-in DI: maps each <see cref="ICliHandler{TCommand}"/> to its handler
/// instance, scoped to the current async flow via <see cref="AsyncLocal{T}"/> so parallel tests never collide.
/// </summary>
internal sealed class CliServices : IServiceProvider
{
    private static readonly AsyncLocal<IServiceProvider?> Current = new();
    private readonly Dictionary<Type, object> _instances = [];

    /// <summary>Registers <paramref name="handler"/> for <typeparamref name="TCommand"/>.</summary>
    public CliServices Handle<TCommand>(ICliHandler<TCommand> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _instances[typeof(ICliHandler<TCommand>)] = handler;
        return this;
    }

    /// <summary>Registers an async context-aware delegate handler for <typeparamref name="TCommand"/>.</summary>
    public CliServices Handle<TCommand>(Func<TCommand, CliContext, Task<int>> handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        _instances[typeof(ICliHandler<TCommand>)] = new ContextDelegateHandler<TCommand>(handle);
        return this;
    }

    /// <summary>Registers an async delegate handler for <typeparamref name="TCommand"/>.</summary>
    public CliServices Handle<TCommand>(Func<TCommand, CancellationToken, Task<int>> handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        _instances[typeof(ICliHandler<TCommand>)] = new AsyncDelegateHandler<TCommand>(handle);
        return this;
    }

    /// <summary>Registers a synchronous delegate handler for <typeparamref name="TCommand"/>.</summary>
    public CliServices Handle<TCommand>(Func<TCommand, int> handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        _instances[typeof(ICliHandler<TCommand>)] = new SyncDelegateHandler<TCommand>(handle);
        return this;
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceType == typeof(IServiceProvider) ? this : _instances.GetValueOrDefault(serviceType);
    }

    /// <summary>Activates <paramref name="services"/> for the current async flow until the returned scope is disposed.</summary>
    internal static IDisposable Use(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var previous = Current.Value;
        Current.Value = services;
        return new Scope(previous);
    }

    // Registered once for the process; delegates every ActivatorUtilities lookup to the current async flow's scope.
    [ModuleInitializer]
    internal static void Register() => DotMake.CommandLine.Cli.Ext.SetServiceProvider(new AmbientProvider());

    private sealed class AmbientProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => Current.Value?.GetService(serviceType);
    }

    private sealed class Scope(IServiceProvider? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }

    private sealed class ContextDelegateHandler<TCommand>(Func<TCommand, CliContext, Task<int>> handle) : ICliHandler<TCommand>
    {
        public Task<int> HandleAsync(TCommand command, CliContext context) => handle(command, context);
    }

    private sealed class AsyncDelegateHandler<TCommand>(Func<TCommand, CancellationToken, Task<int>> handle) : ICliHandler<TCommand>
    {
        public Task<int> HandleAsync(TCommand command, CliContext context) => handle(command, context.CancellationToken);
    }

    private sealed class SyncDelegateHandler<TCommand>(Func<TCommand, int> handle) : ICliHandler<TCommand>
    {
        public Task<int> HandleAsync(TCommand command, CliContext context) => Task.FromResult(handle(command));
    }
}
