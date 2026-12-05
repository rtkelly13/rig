namespace Rig.Architecture.Tests;

/// <summary>
/// rig's layer rules, which replace import-linter's contracts (ADR 0022). Project references stop a lower
/// layer referencing a higher one at all; these catch what references cannot, such as a core type reaching
/// for a console or command-line library it can see transitively.
/// </summary>
public sealed class LayerTests
{
    [Theory]
    [InlineData("Spectre.Console")]
    [InlineData("System.CommandLine")]
    [InlineData("Rig.Cli")]
    [InlineData("Microsoft.AspNetCore")]
    [InlineData("Rig.Web")]
    public void Core_does_not_depend_on_presentation(string presentation)
    {
        var offenders = Compiled.CoreDependenciesOn(presentation);

        Assert.True(offenders.Count == 0, string.Join(", ", offenders));
    }

    [Fact]
    public void Core_types_live_under_the_core_namespace()
    {
        // Coverage runs add coverlet's tracker types, which are not rig's. CsWin32 generates its interop into
        // Windows.Win32, internal, and offers no way to move it. The compiler's own types, such as <>z__ReadOnlyArray
        // for collection expressions, are already left out of Compiled.CoreTypes.
        var offenders = Compiled.CoreTypes
            .Select(Outermost)
            .Where(type => !type.Namespace.StartsWith("Coverlet", StringComparison.Ordinal)
                && !type.Namespace.StartsWith("Windows.Win32", StringComparison.Ordinal)
                && !type.Namespace.StartsWith("Rig.Core", StringComparison.Ordinal))
            .Distinct();

        Assert.True(!offenders.Any(), Compiled.Names(offenders));
    }

    // A nested type has no namespace of its own; the type around it says where it lives.
    private static Mono.Cecil.TypeDefinition Outermost(Mono.Cecil.TypeDefinition type)
    {
        var outer = type;
        while (outer.DeclaringType is { } declaring)
        {
            outer = declaring;
        }

        return outer;
    }
}
