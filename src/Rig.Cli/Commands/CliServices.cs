using System.Runtime.CompilerServices;
using DotMake.CommandLine;

namespace Rig.Cli.Commands;

/// <summary>The stdout and stderr writers a CLI command writes to.</summary>
/// <param name="Output">Standard output.</param>
/// <param name="Error">Standard error.</param>
internal sealed record CliStreams(TextWriter Output, TextWriter Error);

/// <summary>
/// Shallow dependency map for DotMake's built-in DI: a flat dictionary of already-constructed instances, scoped to the
/// current async flow via <see cref="AsyncLocal{T}"/> so parallel tests never share ambient state.
/// </summary>
internal sealed class CliServices : IServiceProvider
{
    private static readonly AsyncLocal<IServiceProvider?> Current = new();
    private readonly Dictionary<Type, object> _instances = [];

    /// <summary>Registers <paramref name="instance"/> under <typeparamref name="T"/>.</summary>
    public CliServices Add<T>(T instance)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(instance);
        _instances[typeof(T)] = instance;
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
}
