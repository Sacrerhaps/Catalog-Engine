using System.Collections.Immutable;

namespace CatalogEngine.Diff;

/// <summary>
/// Fields a target protects: values a person set by hand in the store, which an import must not overwrite without
/// a second look. A target reports them per item key (<see cref="CatalogSnapshot.Locks"/>); the differ flags every
/// change that touches one with <see cref="ChangeFlags.TargetLocked"/>, so it is held for review like a price jump.
/// </summary>
/// <remarks>
/// A lock entry is an <see cref="ItemField"/> path (<c>name</c>, <c>price:List</c>, <c>attr:Color</c>...), or one of
/// the wider entries below. Entries that name no field the engine knows (a store-only field such as a description)
/// are kept but match no change.
/// </remarks>
public static class TargetLocks
{
    /// <summary>Every field of the item, and whether it is listed at all.</summary>
    public const string Item = ItemField.Item;

    /// <summary>Whether the item is listed: removing (deactivating) it, or adding it back.</summary>
    public const string Active = "active";

    /// <summary>Every price point, including points the item does not have yet.</summary>
    public const string AllPrices = ItemField.PricePrefix + "*";

    /// <summary>Every attribute, including attributes the item does not have yet.</summary>
    public const string AllAttributes = ItemField.AttributePrefix + "*";

    /// <summary>True when one of <paramref name="locks"/> covers what <paramref name="change"/> writes.</summary>
    /// <remarks>
    /// Added and removed items are covered by <see cref="Item"/> and <see cref="Active"/> only: removing an item whose
    /// price was set by hand deactivates it without overwriting that price, and removals are held anyway.
    /// </remarks>
    public static bool Covers(IReadOnlyList<string> locks, Change change)
    {
        ArgumentNullException.ThrowIfNull(locks);
        ArgumentNullException.ThrowIfNull(change);
        if (change.IsCollisionShaped)
        {
            return false;
        }

        foreach (var entry in locks)
        {
            if (entry == Item)
            {
                return true;
            }

            if (change.IsItemLevel)
            {
                if (entry == Active)
                {
                    return true;
                }

                continue;
            }

            if (entry == change.Field
                || (entry == AllPrices && ItemField.IsPrice(change.Field, out _))
                || (entry == AllAttributes && ItemField.IsAttribute(change.Field, out _)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when <paramref name="locks"/> (by item key) covers <paramref name="change"/>.</summary>
    public static bool Covers(IReadOnlyDictionary<string, IReadOnlyList<string>> locks, Change change)
    {
        ArgumentNullException.ThrowIfNull(locks);
        ArgumentNullException.ThrowIfNull(change);
        return locks.TryGetValue(change.Key, out var entries) && Covers(entries, change);
    }

    /// <summary>The locks of <paramref name="keys"/> only (a change set records the locks its changes were judged by).</summary>
    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> Restrict(
        IReadOnlyDictionary<string, IReadOnlyList<string>> locks,
        IEnumerable<string> keys)
    {
        var builder = ImmutableSortedDictionary.CreateBuilder<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (locks.TryGetValue(key, out var entries))
            {
                builder[key] = entries;
            }
        }

        return builder.ToImmutable();
    }

    /// <summary>
    /// Validates and normalizes a lock map: keys in <see cref="CatalogKey"/> form, entries trimmed, without
    /// duplicates and sorted ordinally (so serialization is byte-stable); keys without entries are dropped.
    /// </summary>
    /// <exception cref="ArgumentException">A key is not normalized, or an entry is null or empty.</exception>
    internal static ImmutableSortedDictionary<string, IReadOnlyList<string>> Normalize(
        IReadOnlyDictionary<string, IReadOnlyList<string>>? value,
        string name)
    {
        var builder = ImmutableSortedDictionary.CreateBuilder<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (key, entries) in value ?? ImmutableSortedDictionary<string, IReadOnlyList<string>>.Empty)
        {
            if (!CatalogKey.IsNormalized(key))
            {
                throw new ArgumentException($"'{name}': key '{key}' is not normalized; use CatalogKey.Normalize.", name);
            }

            if (entries is null)
            {
                throw new ArgumentException($"'{name}': the locks of '{key}' must be a list, not null.", name);
            }

            var cleaned = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry))
                {
                    throw new ArgumentException($"'{name}': '{key}' has an empty lock entry.", name);
                }

                cleaned.Add(entry.Trim());
            }

            if (cleaned.Count > 0)
            {
                builder[key] = cleaned.ToImmutableArray();
            }
        }

        return builder.ToImmutable();
    }
}
