using ArchUnitNET.Loader;
using Mono.Cecil;
using Rig.Core;

namespace Rig.Architecture.Tests;

/// <summary>
/// Rig.Core and Rig.Cli as compiled, read once for the whole test assembly. ArchUnitNET's model answers what depends
/// on what; Mono.Cecil's types are for the rules that read members and method bodies, which that model does not keep.
/// </summary>
internal static class Compiled
{
    public static readonly System.Reflection.Assembly Core = typeof(ExitCode).Assembly;
    public static readonly System.Reflection.Assembly Cli = System.Reflection.Assembly.Load("rig");

    public static readonly ArchUnitNET.Domain.Architecture Architecture = new ArchLoader().LoadAssemblies(Core, Cli).Build();

    public static readonly IReadOnlyList<TypeDefinition> CoreTypes = TypesIn(Core);
    public static readonly IReadOnlyList<TypeDefinition> CliTypes = TypesIn(Cli);

    /// <summary>Every type in <see cref="Core"/>, including compiler-generated async state machines and closures.</summary>
    public static readonly IReadOnlyList<TypeDefinition> CoreAllTypes = AllTypesIn(Core);

    /// <summary>Every type in <see cref="Cli"/>, including compiler-generated async state machines and closures.</summary>
    public static readonly IReadOnlyList<TypeDefinition> CliAllTypes = AllTypesIn(Cli);

    /// <summary>
    /// Core's types that reference anything in <paramref name="root"/>, each with what it references. A reference
    /// in a signature, a field, a method body or an attribute counts.
    /// </summary>
    public static IReadOnlyList<string> CoreDependenciesOn(string root) =>
        Architecture.Types
            .Where(type => type.Assembly.FullName == Core.FullName)
            .SelectMany(type => type.Dependencies
                .Select(dependency => dependency.Target.FullName)
                .Where(target => target == root || target.StartsWith(root + ".", StringComparison.Ordinal))
                .Distinct()
                .Select(target => $"{type.FullName} → {target}"))
            .Order(StringComparer.Ordinal)
            .ToList();

    public static string Names(IEnumerable<TypeDefinition> types) => string.Join(", ", types.Select(type => type.FullName));

    // Every type the assembly declares in source, nested ones included: the compiler's own (closures, state machines,
    // <Module>) and anything nested in them are left out. Cecil reads a method body when it is first asked for, so the
    // assembly stays open for the life of the test process.
    private static List<TypeDefinition> TypesIn(System.Reflection.Assembly assembly) =>
        [.. Declared(AssemblyDefinition.ReadAssembly(assembly.Location).MainModule.Types)];

    private static List<TypeDefinition> AllTypesIn(System.Reflection.Assembly assembly) =>
        [.. AllNested(AssemblyDefinition.ReadAssembly(assembly.Location).MainModule.Types)];

    private static IEnumerable<TypeDefinition> AllNested(IEnumerable<TypeDefinition> types) =>
        types.SelectMany(type => AllNested(type.NestedTypes).Prepend(type));

    private static IEnumerable<TypeDefinition> Declared(IEnumerable<TypeDefinition> types) =>
        types.Where(type => !IsCompilerGenerated(type)).SelectMany(type => Declared(type.NestedTypes).Prepend(type));

    private static bool IsCompilerGenerated(TypeDefinition type) =>
        type.Name is ['<', ..]
        || type.CustomAttributes.Any(attribute => attribute.AttributeType.FullName == typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute).FullName);
}
