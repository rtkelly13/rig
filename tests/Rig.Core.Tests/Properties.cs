using FsCheck;
using FsCheck.Fluent;

namespace Rig.Core.Tests;

/// <summary>
/// Inputs for the property tests, each with a shrinker, so a failure is reported at its smallest form. FsCheck's own
/// <c>Gen.Choose(...).ToArbitrary()</c> and <c>Gen.Elements(...)</c> generate but do not shrink.
/// </summary>
internal static class Properties
{
    public static Arbitrary<bool> Bool => ArbMap.Default.ArbFor<bool>();

    /// <summary>An integer in the range, both ends included. Shrinks towards zero without leaving the range.</summary>
    public static Arbitrary<int> Int(int low, int high) =>
        Arb.From(Gen.Choose(low, high), value => ArbMap.Default.ArbFor<int>().Shrinker(value).Where(smaller => smaller >= low && smaller <= high));

    /// <summary>One of the values, each as likely as the others. Shrinks towards the first.</summary>
    public static Arbitrary<T> OneOf<T>(params T[] values) =>
        Int(0, values.Length - 1).Convert(index => values[index], value => Array.IndexOf(values, value));

    /// <summary>An array of the given lengths. Shrinks by dropping an item, then by shrinking one.</summary>
    public static Arbitrary<T[]> ArrayOf<T>(this Arbitrary<T> item, int minLength, int maxLength) =>
        Arb.From(
            from length in Gen.Choose(minLength, maxLength)
            from items in item.Generator.ArrayOf(length)
            select items,
            items => Enumerable.Range(0, items.Length > minLength ? items.Length : 0)
                .Select(drop => items.Where((_, index) => index != drop).ToArray())
                .Concat(Enumerable.Range(0, items.Length).SelectMany(at => item.Shrinker(items[at]).Select(smaller => Replace(items, at, smaller)))));

    public static void Check<T>(this Arbitrary<T> inputs, Action<T> property) =>
        Prop.ForAll(inputs, property).QuickCheckThrowOnFailure();

    public static void Check<T>(this Arbitrary<T> inputs, Func<T, bool> property) =>
        Prop.ForAll(inputs, property).QuickCheckThrowOnFailure();

    public static void Check<T1, T2>(Arbitrary<T1> first, Arbitrary<T2> second, Action<T1, T2> property) =>
        Prop.ForAll(first, second, property).QuickCheckThrowOnFailure();

    public static void Check<T1, T2, T3>(Arbitrary<T1> first, Arbitrary<T2> second, Arbitrary<T3> third, Action<T1, T2, T3> property) =>
        Prop.ForAll(first, second, third, property).QuickCheckThrowOnFailure();

    public static void Check<T1, T2, T3, T4>(Arbitrary<T1> first, Arbitrary<T2> second, Arbitrary<T3> third, Arbitrary<T4> fourth, Action<T1, T2, T3, T4> property) =>
        Prop.ForAll(first.Zip(second), third.Zip(fourth), (left, right) => property(left.Item1, left.Item2, right.Item1, right.Item2)).QuickCheckThrowOnFailure();

    /// <summary>
    /// Runs an asynchronous property over <paramref name="cases"/> inputs, one at a time. FsCheck waits on each
    /// case's task from this thread, so the cases run with no synchronization context: under xUnit's, their
    /// continuations would queue for the worker this call is holding, and never run.
    /// </summary>
    public static void Check<T>(this Arbitrary<T> inputs, Func<T, Task> property, int cases)
    {
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            Prop.ForAll(inputs, property).Check(FsCheck.Config.QuickThrowOnFailure.WithMaxTest(cases));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }

    private static T[] Replace<T>(T[] items, int at, T value)
    {
        var copy = (T[])items.Clone();
        copy[at] = value;
        return copy;
    }
}
