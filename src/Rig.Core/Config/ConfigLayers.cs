namespace Rig.Core.Config;

/// <summary>How a list in an overlay's config file is laid over the same list in the checkout's.</summary>
public static class ConfigLayers
{
    /// <summary>
    /// <paramref name="declared"/> with each entry <paramref name="overlay"/> also names replaced where it stands, then
    /// the overlay's other entries. Names match whatever their case.
    /// </summary>
    /// <param name="declared">The checkout's entries.</param>
    /// <param name="overlay">The overlay's entries, which win.</param>
    /// <param name="name">An entry's name.</param>
    public static IReadOnlyList<T> ReplaceByName<T>(IReadOnlyList<T> declared, IReadOnlyList<T> overlay, Func<T, string> name)
    {
        ArgumentNullException.ThrowIfNull(declared);
        ArgumentNullException.ThrowIfNull(overlay);
        ArgumentNullException.ThrowIfNull(name);
        var replacements = overlay.ToLookup(name, StringComparer.OrdinalIgnoreCase);
        var standing = declared.ToLookup(name, StringComparer.OrdinalIgnoreCase);
        return
        [
            .. standing.SelectMany(same => replacements.Contains(same.Key) ? replacements[same.Key] : same),
            .. overlay.Where(entry => !standing.Contains(name(entry))),
        ];
    }

    /// <summary><paramref name="entries"/> without those <paramref name="other"/> also names, whatever their case.</summary>
    public static IReadOnlyList<T> WithoutNamed<T>(IReadOnlyList<T> entries, IReadOnlyList<T> other, Func<T, string> name)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(other);
        ArgumentNullException.ThrowIfNull(name);
        return [.. entries.ExceptBy(other.Select(name), name, StringComparer.OrdinalIgnoreCase)];
    }
}
