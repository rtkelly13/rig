using Mono.Cecil;
using Mono.Cecil.Cil;
using Rig.Architecture.Tests.Fixtures;
using Rig.Architecture.Tests.Graph;

namespace Rig.Architecture.Tests;

/// <summary>
/// Structural guardrail against silent exception swallowing across <c>Rig.Core</c> and <c>Rig.Cli</c>.
/// A <c>catch</c> block must either rethrow/throw or observe the caught exception object (for example to log it or
/// return a failure value carrying it). Existing silent catches are pinned in <see cref="SilentCatchBaseline.Entries"/>
/// via <see cref="Ratchet"/> so no new silent catch can enter the codebase and fixing an existing one shrinks the list.
/// </summary>
public sealed class SilentCatchTests
{
    [Fact]
    public void Fixtures_distinguish_silent_catches_from_escalated_or_observed_ones()
    {
        var assembly = AssemblyDefinition.ReadAssembly(typeof(SilentCatchFixtures).Assembly.Location);
        var fixture = assembly.MainModule.Types.Single(t => t.FullName == typeof(SilentCatchFixtures).FullName);
        var all = AllNested([fixture]);

        var found = FindSilentCatches(all).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(
            [
                "Rig.Architecture.Tests.Fixtures.SilentCatchFixtures.SilentAsyncAwaitInCatchReturnsNull",
                "Rig.Architecture.Tests.Fixtures.SilentCatchFixtures.SilentAsyncCatchReturnsNull",
                "Rig.Architecture.Tests.Fixtures.SilentCatchFixtures.SilentAsyncFilteredCatchReturnsFalse",
                "Rig.Architecture.Tests.Fixtures.SilentCatchFixtures.SilentEmptyCatchReturnsFalse",
                "Rig.Architecture.Tests.Fixtures.SilentCatchFixtures.SilentFilteredCatchReturnsNull",
                "Rig.Architecture.Tests.Fixtures.SilentCatchFixtures.SilentTypedCatchReturnsNull",
            ],
            found);
    }

    [Fact]
    public void No_new_silent_catches_enter_Core_or_Cli()
    {
        var occurring = FindSilentCatches(Compiled.CoreAllTypes)
            .Concat(FindSilentCatches(Compiled.CliAllTypes))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        var (added, stale) = Ratchet.Compare(occurring, SilentCatchBaseline.Entries);

        Assert.True(
            added.Count == 0 && stale.Count == 0,
            $"""
            New silent catch block(s) (rethrow, log/observe the exception, or return a typed failure):
            {string.Join('\n', added)}
            Baseline entries that no longer occur; delete them from SilentCatchBaseline.cs:
            {string.Join('\n', stale)}
            """);
    }

    private static IEnumerable<string> FindSilentCatches(IEnumerable<TypeDefinition> types)
    {
        foreach (var type in types)
        {
            var owner = OutermostType(type);
            if (!owner.FullName.StartsWith("Rig.", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var method in type.Methods)
            {
                if (!method.HasBody || !method.Body.HasExceptionHandlers)
                {
                    continue;
                }

                if (method.Body.ExceptionHandlers.Any(handler => IsSilentCatch(method, handler)))
                {
                    yield return MethodKey(type, method);
                }
            }
        }
    }

    private static bool IsSilentCatch(MethodDefinition method, ExceptionHandler handler)
    {
        if (handler.HandlerType is not (ExceptionHandlerType.Catch or ExceptionHandlerType.Filter))
        {
            return false;
        }

        var body = Slice(method, handler.HandlerStart, handler.HandlerEnd);
        if (body.Count == 0)
        {
            return true;
        }

        if (body.Any(i => i.OpCode == OpCodes.Throw || i.OpCode == OpCodes.Rethrow))
        {
            return false;
        }

        // When an async method awaits inside a catch block, C# saves the caught exception into a local or
        // state-machine field inside HandlerStart..HandlerEnd, leaves the catch, and reads it later in MoveNext.
        var afterStart = Slice(method, handler.HandlerStart, null);

        // Check whether the caught exception pushed at HandlerStart is used directly or stored and later loaded.
        var (storedLocal, storedField) = CaptureExceptionTarget(body[0]);
        if (body[0].OpCode != OpCodes.Pop && storedLocal is null && storedField is null)
        {
            return false;
        }

        if (storedLocal is { } bodyLocal && ReadsLocal(afterStart.Skip(1), bodyLocal))
        {
            return false;
        }

        if (storedField is { } bodyField && ReadsField(afterStart.Skip(1), bodyField))
        {
            return false;
        }

        // For `catch (Exception ex) when (...)`, C# runs `isinst` and stores `ex` into a local or state-machine
        // field inside FilterStart..HandlerStart, then emits `pop` at HandlerStart and reuses that local/field
        // inside HandlerStart..HandlerEnd (or right after HandlerEnd when the catch block contains an `await`).
        if (handler.HandlerType == ExceptionHandlerType.Filter && handler.FilterStart is not null)
        {
            var filter = Slice(method, handler.FilterStart, handler.HandlerStart);
            foreach (var instruction in filter)
            {
                if (StoreLocalIndex(instruction) is { } filterLocal
                    && !IsBooleanLocal(method, filterLocal)
                    && ReadsLocal(afterStart, filterLocal))
                {
                    return false;
                }

                if ((instruction.OpCode == OpCodes.Stfld || instruction.OpCode == OpCodes.Stsfld)
                    && instruction.Operand is FieldReference filterField
                    && filterField.FieldType.FullName != "System.Boolean"
                    && ReadsField(afterStart, filterField.FullName))
                {
                    return false;
                }
            }
        }

        return true;
    }

    // Strips nop and coverlet instrumentation probes (`ldc.i4 <id>; call Coverlet.Core.Instrumentation.Tracker.*::RecordHit`).
    private static List<Instruction> Slice(MethodDefinition method, Instruction? start, Instruction? end)
    {
        var raw = new List<Instruction>();
        for (var cursor = start; cursor is not null && cursor != end; cursor = cursor.Next)
        {
            raw.Add(cursor);
        }

        var probes = raw
            .Where(IsCoverageProbe)
            .SelectMany(call => call.Previous is { } prev && IsLoadInt32(prev) ? new[] { prev, call } : [call])
            .ToHashSet();

        return [.. raw.Where(i => i.OpCode != OpCodes.Nop && !probes.Contains(i))];
    }

    private static (int? LocalIndex, string? FieldFullName) CaptureExceptionTarget(Instruction first)
    {
        if (StoreLocalIndex(first) is { } local)
        {
            return (local, null);
        }

        // In async state machines, `ldarg.0; stfld ...` isn't first because the exception is already on the stack;
        // C# stores the exception into a local first, then does `ldarg.0; ldloc <v>; stfld <f>`, so `ReadsLocal`
        // sees the local read. Still handle a direct `stsfld`/`stfld` defensively.
        if ((first.OpCode == OpCodes.Stfld || first.OpCode == OpCodes.Stsfld) && first.Operand is FieldReference field)
        {
            return (null, field.FullName);
        }

        return (null, null);
    }

    private static bool ReadsLocal(IEnumerable<Instruction> methodTail, int index)
    {
        // Walk from HandlerStart forward until the local slot is overwritten. If the local is copied into a
        // state-machine/closure field (`ldarg.0; ldloc <index>; stfld <f>`), track whether that field is read later
        // rather than counting the copy itself as observing the exception.
        var tail = methodTail.ToList();
        var copiedFields = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < tail.Count; i++)
        {
            if (StoreLocalIndex(tail[i]) == index)
            {
                break;
            }

            if (LoadLocalIndex(tail[i]) != index)
            {
                continue;
            }

            if (i + 1 < tail.Count && (tail[i + 1].OpCode == OpCodes.Stfld || tail[i + 1].OpCode == OpCodes.Stsfld)
                && tail[i + 1].Operand is FieldReference target)
            {
                _ = copiedFields.Add(target.FullName);
                continue;
            }

            return true;
        }

        return copiedFields.Any(field => ReadsField(tail, field));
    }

    private static bool IsBooleanLocal(MethodDefinition method, int index) =>
        index >= 0 && index < method.Body.Variables.Count
        && method.Body.Variables[index].VariableType.FullName == "System.Boolean";

    private static bool ReadsField(IEnumerable<Instruction> instructions, string fieldFullName) =>
        instructions.Any(i =>
            (i.OpCode == OpCodes.Ldfld || i.OpCode == OpCodes.Ldflda || i.OpCode == OpCodes.Ldsfld || i.OpCode == OpCodes.Ldsflda)
            && i.Operand is FieldReference field
            && string.Equals(field.FullName, fieldFullName, StringComparison.Ordinal));

    private static int? StoreLocalIndex(Instruction i) => i.OpCode.Code switch
    {
        Code.Stloc_0 => 0,
        Code.Stloc_1 => 1,
        Code.Stloc_2 => 2,
        Code.Stloc_3 => 3,
        Code.Stloc or Code.Stloc_S when i.Operand is VariableDefinition v => v.Index,
        _ => null,
    };

    private static int? LoadLocalIndex(Instruction i) => i.OpCode.Code switch
    {
        Code.Ldloc_0 => 0,
        Code.Ldloc_1 => 1,
        Code.Ldloc_2 => 2,
        Code.Ldloc_3 => 3,
        Code.Ldloc or Code.Ldloc_S or Code.Ldloca or Code.Ldloca_S when i.Operand is VariableDefinition v => v.Index,
        _ => null,
    };

    private static bool IsCoverageProbe(Instruction instruction) =>
        instruction.OpCode == OpCodes.Call
        && instruction.Operand is MethodReference { DeclaringType.Namespace: var ns }
        && ns.StartsWith("Coverlet.Core.Instrumentation.Tracker", StringComparison.Ordinal);

    private static bool IsLoadInt32(Instruction instruction) =>
        instruction.OpCode.Code is Code.Ldc_I4 or Code.Ldc_I4_S or Code.Ldc_I4_0 or Code.Ldc_I4_1 or Code.Ldc_I4_2
            or Code.Ldc_I4_3 or Code.Ldc_I4_4 or Code.Ldc_I4_5 or Code.Ldc_I4_6 or Code.Ldc_I4_7 or Code.Ldc_I4_8 or Code.Ldc_I4_M1;

    private static TypeDefinition OutermostType(TypeDefinition type)
    {
        var owner = type;
        while (owner.DeclaringType is not null && IsCompilerGenerated(owner))
        {
            owner = owner.DeclaringType;
        }

        return owner;
    }

    private static string MethodKey(TypeDefinition type, MethodDefinition method)
    {
        var owner = OutermostType(type);

        if (IsCompilerGenerated(type) && ExtractBracketedName(type.Name) is { } typeMethod)
        {
            return $"{owner.FullName}.{typeMethod}";
        }

        if (ExtractBracketedName(method.Name) is { } lambdaMethod)
        {
            return $"{owner.FullName}.{lambdaMethod}";
        }

        return $"{owner.FullName}.{method.Name}";
    }

    private static string? ExtractBracketedName(string name)
    {
        if (name is not ['<', ..])
        {
            return null;
        }

        var start = 0;
        while (start < name.Length && name[start] == '<')
        {
            start++;
        }

        var offset = name.AsSpan(start).IndexOf('>');
        return offset > 0 ? name.Substring(start, offset) : null;
    }

    private static bool IsCompilerGenerated(TypeDefinition type) =>
        type.Name is ['<', ..]
        || type.CustomAttributes.Any(attribute => attribute.AttributeType.FullName == typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute).FullName);

    private static IEnumerable<TypeDefinition> AllNested(IEnumerable<TypeDefinition> types) =>
        types.SelectMany(type => AllNested(type.NestedTypes).Prepend(type));
}
