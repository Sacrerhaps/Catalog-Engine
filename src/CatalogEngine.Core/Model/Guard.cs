namespace CatalogEngine;

/// <summary>Invariant checks for collections that arrive from JSON documents written by people or other tools.</summary>
internal static class Guard
{
    /// <summary>
    /// Returns <paramref name="value"/> when it is a list without null entries. A null list or entry would otherwise
    /// surface much later as a NullReferenceException far from the document that caused it.
    /// </summary>
    /// <exception cref="ArgumentException">The list or one of its entries is null.</exception>
    public static IReadOnlyList<T> NoNullEntries<T>(IReadOnlyList<T>? value, string name)
        where T : class
    {
        if (value is null)
        {
            throw new ArgumentException($"'{name}' must be a list, not null.", name);
        }

        for (var i = 0; i < value.Count; i++)
        {
            if (value[i] is null)
            {
                throw new ArgumentException($"'{name}' entry {i} is null.", name);
            }
        }

        return value;
    }
}
