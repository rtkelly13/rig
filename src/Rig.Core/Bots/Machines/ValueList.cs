using System.Collections;

namespace Rig.Core.Bots.Machines;

/// <summary>Factory helpers for <see cref="ValueList{T}"/>.</summary>
public static class ValueList
{
    /// <summary>Returns an empty <see cref="ValueList{T}"/>.</summary>
    public static ValueList<T> Empty<T>() => new([]);

    /// <summary>Creates a <see cref="ValueList{T}"/> containing <paramref name="items"/>.</summary>
    public static ValueList<T> Of<T>(params T[] items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return new ValueList<T>(items);
    }
}

/// <summary>
/// Immutable list with structural value equality, so pure machine state records compare by value on fold and replay.
/// </summary>
/// <typeparam name="T">Element type.</typeparam>
public sealed class ValueList<T> : IReadOnlyList<T>, IEquatable<ValueList<T>>
{
    private readonly T[] _items;

    /// <summary>Creates a list copying <paramref name="items"/>.</summary>
    public ValueList(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = [.. items];
    }

    private ValueList(T[] items) => _items = items;

    /// <inheritdoc />
    public int Count => _items.Length;

    /// <inheritdoc />
    public T this[int index] => _items[index];

    /// <summary>Returns a new list with <paramref name="item"/> appended.</summary>
    public ValueList<T> Add(T item) => new([.. _items, item]);

    /// <summary>Returns a new list with <paramref name="items"/> appended.</summary>
    public ValueList<T> Concat(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return new([.. _items, .. items]);
    }

    /// <summary>Whether <paramref name="item"/> is contained in this list.</summary>
    public bool Contains(T item, IEqualityComparer<T>? comparer = null) =>
        _items.Contains(item, comparer ?? EqualityComparer<T>.Default);

    /// <inheritdoc />
    public bool Equals(ValueList<T>? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null || _items.Length != other._items.Length)
        {
            return false;
        }

        var comparer = EqualityComparer<T>.Default;
        for (var i = 0; i < _items.Length; i++)
        {
            if (!comparer.Equals(_items[i], other._items[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is ValueList<T> other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        for (var i = 0; i < _items.Length; i++)
        {
            hash.Add(_items[i]);
        }

        return hash.ToHashCode();
    }

    /// <inheritdoc />
    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)_items).GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
}

/// <summary>
/// Immutable, sorted string set with ordinal structural value equality for pure machine states and projections.
/// </summary>
public sealed class ValueStringSet : IReadOnlyCollection<string>, IEquatable<ValueStringSet>
{
    private readonly string[] _items;

    /// <summary>An empty string set.</summary>
    public static ValueStringSet Empty { get; } = new([], default(SortedTag));

    /// <summary>Creates a deduplicated, ordinally sorted set from <paramref name="items"/>.</summary>
    public ValueStringSet(IEnumerable<string> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = [.. items.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    private ValueStringSet(string[] sortedUniqueItems, SortedTag _) => _items = sortedUniqueItems;

    private readonly struct SortedTag;

    /// <inheritdoc />
    public int Count => _items.Length;

    /// <summary>Creates a set from <paramref name="items"/>.</summary>
    public static ValueStringSet Of(params string[] items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Length == 0 ? Empty : new ValueStringSet((IEnumerable<string>)items);
    }

    /// <summary>Whether <paramref name="value"/> is in this set (ordinal comparison).</summary>
    public bool Contains(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Array.BinarySearch(_items, value, StringComparer.Ordinal) >= 0;
    }

    /// <summary>Whether <paramref name="value"/> is in this set using case-insensitive ordinal comparison.</summary>
    public bool ContainsIgnoreCase(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return _items.Any(item => item.Equals(value, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Returns a new set containing <paramref name="value"/>.</summary>
    public ValueStringSet Add(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Contains(value) ? this : new ValueStringSet((IEnumerable<string>)[.. _items, value]);
    }

    /// <summary>Returns a new set without <paramref name="value"/>.</summary>
    public ValueStringSet Remove(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return !Contains(value) ? this : new ValueStringSet(_items.Where(item => !item.Equals(value, StringComparison.Ordinal)).ToArray(), default(SortedTag));
    }

    /// <summary>Whether every element of this set is also present in <paramref name="other"/>.</summary>
    public bool IsSubsetOf(ValueStringSet other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return _items.All(other.Contains);
    }

    /// <inheritdoc />
    public bool Equals(ValueStringSet? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null || _items.Length != other._items.Length)
        {
            return false;
        }

        for (var i = 0; i < _items.Length; i++)
        {
            if (!_items[i].Equals(other._items[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is ValueStringSet other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        for (var i = 0; i < _items.Length; i++)
        {
            hash.Add(_items[i], StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }

    /// <inheritdoc />
    public IEnumerator<string> GetEnumerator() => ((IEnumerable<string>)_items).GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
}
