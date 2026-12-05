using System.Runtime.CompilerServices;
using DotMake.CommandLine;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Rig.Core;
using Rig.Core.Reconciliation;

namespace Rig.Architecture.Tests;

/// <summary>
/// Architectural quality gates and shape analysis enforcing ADR 0023, Spectre.Console presentation,
/// pure declarative CLI schemas decoupled from behaviour via <c>ICliHandler&lt;T&gt;</c>,
/// and reconciliation contracts across Rig.Cli and Rig.Core.
/// </summary>
public sealed class CliArchitectureTests
{
    [Theory]
    [InlineData("Spectre.Console")]
    [InlineData("System.CommandLine")]
    [InlineData("Rig.Cli")]
    public void Core_has_zero_dependencies_on_presentation_layer(string presentation)
    {
        var offenders = Compiled.CoreDependenciesOn(presentation);

        Assert.True(offenders.Count == 0, string.Join(", ", offenders));
    }

    [Fact]
    public void Options_classes_must_carry_CliCommand_attribute()
    {
        var offenders = Compiled.CliTypes
            .Where(type => (type.IsPublic || type.IsNestedPublic) && type.IsClass && type.Name.EndsWith("Options", StringComparison.Ordinal))
            .Where(type => !IsCliCommand(type));

        Assert.True(!offenders.Any(), Compiled.Names(offenders));
    }

    [Fact]
    public void CliCommand_guardrails_are_not_vacuous()
    {
        var commands = CliCommands().ToList();

        Assert.True(commands.Count >= 20, $"Expected at least 20 [CliCommand] types in Rig.Cli, found {commands.Count}.");
    }

    [Fact]
    public void CliCommand_classes_must_implement_RunAsync_handler_contract()
    {
        var offenders = CliCommands().Where(type => !ImplementsHandlerMethod(type));

        Assert.True(!offenders.Any(), Compiled.Names(offenders));
    }

    [Fact]
    public void CliCommand_classes_have_a_single_pure_ICliHandler_constructor()
    {
        var offenders = CliCommands().Where(type => !HasSinglePureCliHandlerConstructor(type));

        Assert.True(!offenders.Any(), $"Expected a single side-effect-free (ICliHandler<Self>) constructor on: {Compiled.Names(offenders)}");
    }

    [Fact]
    public void CliCommand_classes_are_pure_schemas_with_auto_properties_only()
    {
        var offenders = CliCommands().Where(type => !IsPureCliSchema(type));

        Assert.True(!offenders.Any(), $"Move behaviour, custom accessors, extra fields, and helper types out of [CliCommand] schemas: {Compiled.Names(offenders)}");
    }

    [Fact]
    public void CliCommand_RunAsync_is_a_single_line_ICliHandler_passthrough()
    {
        var offenders = CliCommands().Where(type => !HasPassthroughRunAsync(type));

        Assert.True(!offenders.Any(), $"RunAsync must only forward to ICliHandler<Self>.HandleAsync(this, context): {Compiled.Names(offenders)}");
    }

    [Fact]
    public void CliCommand_classes_have_zero_domain_or_rendering_dependencies()
    {
        var offenders = CliCommands().Where(type => !HasNoDomainDependencies(type));

        Assert.True(!offenders.Any(), $"[CliCommand] schemas must not depend on domain or rendering types: {Compiled.Names(offenders)}");
    }

    [Fact]
    public void Reconciliation_plans_must_implement_IPlan_contract()
    {
        var offenders = ReconciliationClasses("Plan").Where(type => !Implements(type, typeof(IPlan)));

        Assert.True(!offenders.Any(), Compiled.Names(offenders));
    }

    [Fact]
    public void Reconciliation_changes_must_implement_IChange_contract()
    {
        var offenders = ReconciliationClasses("Change").Where(type => !Implements(type, typeof(IChange)));

        Assert.True(!offenders.Any(), Compiled.Names(offenders));
    }

    [Fact]
    public void Neither_Core_nor_Cli_calls_raw_Console_Write_or_WriteLine()
    {
        var cliOffenders = Compiled.CliTypes.Where(type => !HasNoRawConsoleWrites(type));
        var coreOffenders = Compiled.CoreTypes.Where(type => !HasNoRawConsoleWrites(type));

        Assert.True(!cliOffenders.Any(), $"Rig.Cli offenders: {Compiled.Names(cliOffenders)}");
        Assert.True(!coreOffenders.Any(), $"Rig.Core offenders: {Compiled.Names(coreOffenders)}");
    }

    private static IEnumerable<TypeDefinition> CliCommands() => Compiled.CliTypes.Where(IsCliCommand);

    private static IEnumerable<TypeDefinition> ReconciliationClasses(string suffix) =>
        Compiled.CoreTypes.Where(type =>
            type.IsClass
            && (type.Namespace == "Rig.Core.Reconciliation" || type.Namespace.StartsWith("Rig.Core.Reconciliation.", StringComparison.Ordinal))
            && type.Name.EndsWith(suffix, StringComparison.Ordinal));

    private static bool Implements(TypeDefinition type, Type contract) =>
        type.Interfaces.Any(implemented => implemented.InterfaceType.FullName == contract.FullName);

    private static bool IsCliCommand(TypeDefinition type) =>
        type.CustomAttributes.Any(a => a.AttributeType.FullName == typeof(CliCommandAttribute).FullName);

    private static bool IsCompilerGenerated(ICustomAttributeProvider member) =>
        member.CustomAttributes.Any(a => a.AttributeType.FullName == typeof(CompilerGeneratedAttribute).FullName);

    private static bool IsCliHandlerFor(TypeReference candidate, TypeDefinition commandType) =>
        candidate is GenericInstanceType generic
        && generic.ElementType.FullName == "Rig.Cli.Commands.ICliHandler`1"
        && generic.GenericArguments.Count == 1
        && generic.GenericArguments[0].FullName == commandType.FullName;

    /// <summary>
    /// The method's own IL, without the hit probes coverlet weaves in when the suite runs under
    /// <c>--coverlet</c>: each is <c>ldc.i4 &lt;id&gt;; call Coverlet.Core.Instrumentation.Tracker.*::RecordHit</c>.
    /// Only that pair is dropped, so any other call still counts against the purity rules.
    /// </summary>
    private static List<Instruction> ProductInstructions(MethodDefinition method)
    {
        var probes = method.Body.Instructions
            .Where(IsCoverageProbe)
            .SelectMany(call => call.Previous is { } index && IsLoadInt32(index) ? new[] { index, call } : [call])
            .ToHashSet();

        return [.. method.Body.Instructions.Where(i => !probes.Contains(i))];
    }

    private static bool IsCoverageProbe(Instruction instruction) =>
        instruction.OpCode == OpCodes.Call
        && instruction.Operand is MethodReference { DeclaringType.Namespace: var ns }
        && ns.StartsWith("Coverlet.Core.Instrumentation.Tracker", StringComparison.Ordinal);

    private static bool IsLoadInt32(Instruction instruction) =>
        instruction.OpCode.Code is Code.Ldc_I4 or Code.Ldc_I4_S or Code.Ldc_I4_0 or Code.Ldc_I4_1 or Code.Ldc_I4_2
            or Code.Ldc_I4_3 or Code.Ldc_I4_4 or Code.Ldc_I4_5 or Code.Ldc_I4_6 or Code.Ldc_I4_7 or Code.Ldc_I4_8 or Code.Ldc_I4_M1;

    private static bool HasControlFlowOrAllocation(MethodDefinition method) =>
        !method.HasBody
        || method.Body.HasExceptionHandlers
        || ProductInstructions(method).Any(i =>
            i.OpCode.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch
            || i.OpCode == OpCodes.Newobj
            || i.OpCode == OpCodes.Calli);

    private static bool ImplementsHandlerMethod(TypeDefinition type) =>
        type.Methods.Any(m =>
            m.IsPublic &&
            m.Name is "RunAsync" or "Run" &&
            (m.ReturnType.FullName == "System.Threading.Tasks.Task`1<System.Int32>" ||
             m.ReturnType.FullName == "System.Int32"));

    private static bool HasSinglePureCliHandlerConstructor(TypeDefinition type)
    {
        var constructors = type.Methods.Where(m => m.IsConstructor && !m.IsStatic).ToList();
        if (constructors.Count != 1
            || constructors[0].Parameters.Count != 1
            || !IsCliHandlerFor(constructors[0].Parameters[0].ParameterType, type))
        {
            return false;
        }

        var ctor = constructors[0];
        if (HasControlFlowOrAllocation(ctor))
        {
            return false;
        }

        var calls = ProductInstructions(ctor)
            .Where(i => i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt)
            .Select(i => i.Operand as MethodReference);

        return calls.All(target =>
            target is { DeclaringType.FullName: "System.Object", Name: ".ctor" }
            || target is { DeclaringType.FullName: "System.Array", Name: "Empty" });
    }

    private static bool IsPureCliSchema(TypeDefinition type) =>
        type.NestedTypes.All(IsCliCommand)
        && type.Fields.All(f =>
            !f.IsStatic
            && IsCompilerGenerated(f)
            && (IsCliHandlerFor(f.FieldType, type) || f.Name.EndsWith(">k__BackingField", StringComparison.Ordinal)))
        && type.Methods.All(m =>
            (m.IsConstructor && !m.IsStatic)
            || (m.IsSpecialName && (m.IsGetter || m.IsSetter) && IsCompilerGenerated(m))
            || (m.IsPublic && !m.IsStatic && m.Name == "RunAsync"));

    private static bool HasPassthroughRunAsync(TypeDefinition type)
    {
        var runAsync = type.Methods.SingleOrDefault(m => m.IsPublic && !m.IsStatic && m.Name == "RunAsync");
        if (runAsync is null || HasControlFlowOrAllocation(runAsync))
        {
            return false;
        }

        var ops = ProductInstructions(runAsync).Where(i => i.OpCode != OpCodes.Nop).ToList();
        return ops.Count == 6
            && ops[0].OpCode == OpCodes.Ldarg_0
            && ops[1].OpCode == OpCodes.Ldfld && ops[1].Operand is FieldReference field && IsCliHandlerFor(field.FieldType, type)
            && ops[2].OpCode == OpCodes.Ldarg_0
            && ops[3].OpCode == OpCodes.Ldarg_1
            && ops[4].OpCode == OpCodes.Callvirt && ops[4].Operand is MethodReference { Name: "HandleAsync" } target && IsCliHandlerFor(target.DeclaringType, type)
            && ops[5].OpCode == OpCodes.Ret;
    }

    private static readonly string[] ForbiddenPrefixes =
    [
        "Rig.Core.",
        "Rig.Image.",
        "Rig.Web.",
        "Spectre.Console",
        "System.CommandLine",
        "System.Net.Http",
        "Microsoft.Data.Sqlite",
    ];

    private static bool HasNoDomainDependencies(TypeDefinition type)
    {
        var referenced = type.Fields.Select(f => f.FieldType)
            .Concat(type.Properties.Select(p => p.PropertyType))
            .Concat(type.Methods.SelectMany(m => m.Parameters.Select(p => p.ParameterType).Append(m.ReturnType)));

        return referenced.SelectMany(Flatten).All(name => !ForbiddenPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)));
    }

    private static IEnumerable<string> Flatten(TypeReference type)
    {
        yield return type.FullName;

        if (type is GenericInstanceType generic)
        {
            yield return generic.ElementType.FullName;
            foreach (var argument in generic.GenericArguments)
            {
                foreach (var nested in Flatten(argument))
                {
                    yield return nested;
                }
            }
        }
        else if (type is TypeSpecification spec)
        {
            foreach (var nested in Flatten(spec.ElementType))
            {
                yield return nested;
            }
        }
    }

    private static bool HasNoRawConsoleWrites(TypeDefinition type)
    {
        foreach (var method in type.Methods)
        {
            if (!method.HasBody)
            {
                continue;
            }

            foreach (var instr in method.Body.Instructions)
            {
                if (instr.Operand is MethodReference mr &&
                    mr.DeclaringType.FullName == "System.Console" &&
                    mr.Name is "WriteLine" or "Write")
                {
                    return false;
                }
            }
        }

        return true;
    }
}
