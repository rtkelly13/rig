using System.Runtime.CompilerServices;
using DotMake.CommandLine;
using Mono.Cecil;
using Mono.Cecil.Cil;
using NetArchTest.Rules;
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
    private static readonly System.Reflection.Assembly CliAssembly = System.Reflection.Assembly.Load("rig");
    private static readonly System.Reflection.Assembly CoreAssembly = typeof(ExitCode).Assembly;

    [Theory]
    [InlineData("Spectre.Console")]
    [InlineData("System.CommandLine")]
    [InlineData("Rig.Cli")]
    public void Core_has_zero_dependencies_on_presentation_layer(string presentation)
    {
        var result = Types.InAssembly(CoreAssembly)
            .ShouldNot()
            .HaveDependencyOn(presentation)
            .GetResult();

        Assert.True(result.IsSuccessful, Offenders(result));
    }

    [Fact]
    public void Options_classes_must_carry_CliCommand_attribute()
    {
        var result = Types.InAssembly(CliAssembly)
            .That().ArePublic()
            .And().AreClasses()
            .And().HaveNameEndingWith("Options", StringComparison.Ordinal)
            .Should().MeetCustomRule(new HasCliCommandAttributeRule())
            .GetResult();

        Assert.True(result.IsSuccessful, Offenders(result));
    }

    [Fact]
    public void CliCommand_guardrails_are_not_vacuous()
    {
        var commands = Types.InAssembly(CliAssembly)
            .That().MeetCustomRule(new HasCliCommandAttributeRule())
            .GetTypes()
            .ToList();

        Assert.True(commands.Count >= 20, $"Expected at least 20 [CliCommand] types in Rig.Cli, found {commands.Count}.");
    }

    [Fact]
    public void CliCommand_classes_must_implement_RunAsync_handler_contract()
    {
        var result = Types.InAssembly(CliAssembly)
            .That().MeetCustomRule(new HasCliCommandAttributeRule())
            .Should().MeetCustomRule(new ImplementsHandlerMethodRule())
            .GetResult();

        Assert.True(result.IsSuccessful, Offenders(result));
    }

    [Fact]
    public void CliCommand_classes_have_a_single_pure_ICliHandler_constructor()
    {
        var result = Types.InAssembly(CliAssembly)
            .That().MeetCustomRule(new HasCliCommandAttributeRule())
            .Should().MeetCustomRule(new SinglePureCliHandlerConstructorRule())
            .GetResult();

        Assert.True(result.IsSuccessful, $"Expected a single side-effect-free (ICliHandler<Self>) constructor on: {Offenders(result)}");
    }

    [Fact]
    public void CliCommand_classes_are_pure_schemas_with_auto_properties_only()
    {
        var result = Types.InAssembly(CliAssembly)
            .That().MeetCustomRule(new HasCliCommandAttributeRule())
            .Should().MeetCustomRule(new PureCliSchemaRule())
            .GetResult();

        Assert.True(result.IsSuccessful, $"Move behaviour, custom accessors, extra fields, and helper types out of [CliCommand] schemas: {Offenders(result)}");
    }

    [Fact]
    public void CliCommand_RunAsync_is_a_single_line_ICliHandler_passthrough()
    {
        var result = Types.InAssembly(CliAssembly)
            .That().MeetCustomRule(new HasCliCommandAttributeRule())
            .Should().MeetCustomRule(new PassthroughRunAsyncRule())
            .GetResult();

        Assert.True(result.IsSuccessful, $"RunAsync must only forward to ICliHandler<Self>.HandleAsync(this, context): {Offenders(result)}");
    }

    [Fact]
    public void CliCommand_classes_have_zero_domain_or_rendering_dependencies()
    {
        var result = Types.InAssembly(CliAssembly)
            .That().MeetCustomRule(new HasCliCommandAttributeRule())
            .Should().MeetCustomRule(new NoDomainDependenciesOnCliCommandRule())
            .GetResult();

        Assert.True(result.IsSuccessful, $"[CliCommand] schemas must not depend on domain or rendering types: {Offenders(result)}");
    }

    [Fact]
    public void Reconciliation_plans_must_implement_IPlan_contract()
    {
        var result = Types.InAssembly(CoreAssembly)
            .That().ResideInNamespaceStartingWith("Rig.Core.Reconciliation")
            .And().HaveNameEndingWith("Plan", StringComparison.Ordinal)
            .And().AreClasses()
            .Should().ImplementInterface(typeof(IPlan))
            .GetResult();

        Assert.True(result.IsSuccessful, Offenders(result));
    }

    [Fact]
    public void Reconciliation_changes_must_implement_IChange_contract()
    {
        var result = Types.InAssembly(CoreAssembly)
            .That().ResideInNamespaceStartingWith("Rig.Core.Reconciliation")
            .And().HaveNameEndingWith("Change", StringComparison.Ordinal)
            .And().AreClasses()
            .Should().ImplementInterface(typeof(IChange))
            .GetResult();

        Assert.True(result.IsSuccessful, Offenders(result));
    }

    [Fact]
    public void Neither_Core_nor_Cli_calls_raw_Console_Write_or_WriteLine()
    {
        var cliResult = Types.InAssembly(CliAssembly)
            .Should().MeetCustomRule(new NoRawConsoleWritesRule())
            .GetResult();

        var coreResult = Types.InAssembly(CoreAssembly)
            .Should().MeetCustomRule(new NoRawConsoleWritesRule())
            .GetResult();

        Assert.True(cliResult.IsSuccessful, $"Rig.Cli offenders: {Offenders(cliResult)}");
        Assert.True(coreResult.IsSuccessful, $"Rig.Core offenders: {Offenders(coreResult)}");
    }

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

    private sealed class HasCliCommandAttributeRule : ICustomRule
    {
        public bool MeetsRule(TypeDefinition type) => IsCliCommand(type);
    }

    private sealed class ImplementsHandlerMethodRule : ICustomRule
    {
        public bool MeetsRule(TypeDefinition type) =>
            type.Methods.Any(m =>
                m.IsPublic &&
                m.Name is "RunAsync" or "Run" &&
                (m.ReturnType.FullName == "System.Threading.Tasks.Task`1<System.Int32>" ||
                 m.ReturnType.FullName == "System.Int32"));
    }

    private sealed class SinglePureCliHandlerConstructorRule : ICustomRule
    {
        public bool MeetsRule(TypeDefinition type)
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
    }

    private sealed class PureCliSchemaRule : ICustomRule
    {
        public bool MeetsRule(TypeDefinition type) =>
            type.NestedTypes.All(IsCliCommand)
            && type.Fields.All(f =>
                !f.IsStatic
                && IsCompilerGenerated(f)
                && (IsCliHandlerFor(f.FieldType, type) || f.Name.EndsWith(">k__BackingField", StringComparison.Ordinal)))
            && type.Methods.All(m =>
                (m.IsConstructor && !m.IsStatic)
                || (m.IsSpecialName && (m.IsGetter || m.IsSetter) && IsCompilerGenerated(m))
                || (m.IsPublic && !m.IsStatic && m.Name == "RunAsync"));
    }

    private sealed class PassthroughRunAsyncRule : ICustomRule
    {
        public bool MeetsRule(TypeDefinition type)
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
    }

    private sealed class NoDomainDependenciesOnCliCommandRule : ICustomRule
    {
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

        public bool MeetsRule(TypeDefinition type)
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
    }

    private sealed class NoRawConsoleWritesRule : ICustomRule
    {
        public bool MeetsRule(TypeDefinition type)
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

    private static string Offenders(NetArchTest.Rules.TestResult result) =>
        string.Join(", ", result.FailingTypeNames ?? []);
}
