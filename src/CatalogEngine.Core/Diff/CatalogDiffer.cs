namespace CatalogEngine.Diff;

/// <summary>Computes the <see cref="ChangeSet"/> that turns one snapshot into another.</summary>
public static class CatalogDiffer
{
    private static readonly string[] FixedFields = [ItemField.Code, ItemField.Series, ItemField.Name, ItemField.Type, ItemField.Currency];

    public static ChangeSet Compare(CatalogSnapshot oldSnapshot, CatalogSnapshot newSnapshot, DiffOptions? options = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(oldSnapshot);
        ArgumentNullException.ThrowIfNull(newSnapshot);
        options ??= DiffOptions.Default;
        if (options.PriceJumpThresholdPercent < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The price jump threshold must not be negative.");
        }

        var oldByKey = GroupByKey(oldSnapshot);
        var newByKey = GroupByKey(newSnapshot);
        var keys = oldByKey.Keys.Union(newByKey.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var renames = LikelyRenames(oldByKey, newByKey);

        var changes = new List<Change>();
        var unchanged = 0;

        foreach (var key in keys)
        {
            var before = oldByKey.GetValueOrDefault(key) ?? [];
            var after = newByKey.GetValueOrDefault(key) ?? [];

            if (before.Count > 1 || after.Count > 1)
            {
                changes.Add(Collision(key, before, after));
            }
            else if (before.Count == 0)
            {
                var rename = renames.GetValueOrDefault(key);
                changes.Add(Change.Added(after[0], FlagsForNewItem(after[0]) | RenameFlag(rename), RenameNote(rename, "removed")));
            }
            else if (after.Count == 0)
            {
                var rename = renames.GetValueOrDefault(key);
                changes.Add(Change.Removed(before[0], RenameFlag(rename), RenameNote(rename, "added")));
            }
            else
            {
                var fieldChanges = CompareItems(before[0], after[0], options);
                if (fieldChanges.Count == 0)
                {
                    unchanged++;
                }

                changes.AddRange(fieldChanges);
            }
        }

        var ordered = changes
            .OrderBy(c => c.Key, StringComparer.Ordinal)
            .ThenBy(c => ItemField.Rank(c.Field))
            .ThenBy(c => c.Field, StringComparer.Ordinal)
            .ToList();

        return new ChangeSet
        {
            CreatedUtc = (time ?? TimeProvider.System).GetUtcNow(),
            Old = SnapshotInfo.From(oldSnapshot),
            New = SnapshotInfo.From(newSnapshot),
            PriceJumpThresholdPercent = options.PriceJumpThresholdPercent,
            Changes = ordered,
            UnchangedCount = unchanged,
        };
    }

    /// <summary>Field-level differences between two items with the same key.</summary>
    public static IReadOnlyList<Change> CompareItems(CatalogItem before, CatalogItem after, DiffOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        options ??= DiffOptions.Default;

        var fields = FixedFields
            .Concat(before.Attributes.Keys.Union(after.Attributes.Keys).Order(StringComparer.Ordinal).Select(ItemField.Attribute))
            .Concat(before.Prices.Keys.Union(after.Prices.Keys).Order(StringComparer.Ordinal).Select(ItemField.Price));

        var changes = new List<Change>();
        foreach (var field in fields)
        {
            var oldValue = ItemField.Read(before, field);
            var newValue = ItemField.Read(after, field);
            if (string.Equals(oldValue, newValue, StringComparison.Ordinal))
            {
                continue;
            }

            var flags = ItemField.IsPrice(field, out var point)
                ? FlagsForPriceChange(before.Prices.TryGetValue(point, out var o) ? o : null, after.Prices.TryGetValue(point, out var n) ? n : null, options)
                : ChangeFlags.None;
            changes.Add(Change.FieldChanged(after.Key, field, oldValue, newValue, after.Source, flags));
        }

        return changes;
    }

    /// <summary>
    /// Pairs keys that exist on one side only and are equal once separators are removed ("NW01" and "NW 01"). Keys
    /// stay strict, because folding separators could merge two real products; the pair is flagged for review instead.
    /// Maps each paired key to the items on the other side.
    /// </summary>
    private static Dictionary<string, List<CatalogItem>> LikelyRenames(
        Dictionary<string, List<CatalogItem>> oldByKey,
        Dictionary<string, List<CatalogItem>> newByKey)
    {
        static string Compact(string key) => key.Replace(" ", string.Empty, StringComparison.Ordinal);

        var removed = oldByKey
            .Where(p => p.Value.Count == 1 && !newByKey.ContainsKey(p.Key))
            .ToLookup(p => Compact(p.Key), p => p.Value[0], StringComparer.Ordinal);

        var pairs = new Dictionary<string, List<CatalogItem>>(StringComparer.Ordinal);
        foreach (var (key, items) in newByKey.Where(p => p.Value.Count == 1 && !oldByKey.ContainsKey(p.Key)))
        {
            foreach (var counterpart in removed[Compact(key)])
            {
                pairs.TryAdd(key, []);
                pairs[key].Add(counterpart);
                pairs.TryAdd(counterpart.Key, []);
                pairs[counterpart.Key].Add(items[0]);
            }
        }

        return pairs;
    }

    private static ChangeFlags RenameFlag(List<CatalogItem>? counterparts) =>
        counterparts is null ? ChangeFlags.None : ChangeFlags.LikelyRename;

    private static string? RenameNote(List<CatalogItem>? counterparts, string otherSide)
    {
        if (counterparts is null)
        {
            return null;
        }

        var codes = string.Join(", ", counterparts.Select(i => $"'{i.Code}'").Order(StringComparer.Ordinal));
        return $"Differs from the {otherSide} {codes} only in separators: probably the same product with a reformatted code. Review both changes together; applying only one leaves a duplicate or deletes the product.";
    }

    private static ChangeFlags FlagsForNewItem(CatalogItem item)
    {
        var flags = ChangeFlags.None;
        if (item.Prices.Count == 0)
        {
            flags |= ChangeFlags.PriceMissing;
        }

        if (item.Prices.Values.Any(p => p == 0))
        {
            flags |= ChangeFlags.SuspiciousZero;
        }

        return flags;
    }

    private static ChangeFlags FlagsForPriceChange(decimal? oldPrice, decimal? newPrice, DiffOptions options)
    {
        if (newPrice is null)
        {
            return oldPrice is null ? ChangeFlags.None : ChangeFlags.PriceMissing;
        }

        var flags = newPrice == 0 ? ChangeFlags.SuspiciousZero : ChangeFlags.None;
        if (oldPrice is { } previous && previous != 0)
        {
            var percent = Math.Abs((newPrice.Value - previous) / previous * 100m);
            if (percent > options.PriceJumpThresholdPercent)
            {
                flags |= ChangeFlags.PriceJump;
            }
        }

        return flags;
    }

    private static Change Collision(string key, IReadOnlyList<CatalogItem> before, IReadOnlyList<CatalogItem> after)
    {
        var kind = before.Count == 0 ? ChangeKind.Added : after.Count == 0 ? ChangeKind.Removed : ChangeKind.Changed;
        var oldCandidates = Describe(before);
        var newCandidates = Describe(after);
        var sides = new List<string>();
        if (before.Count > 1)
        {
            sides.Add($"{before.Count} items in the old snapshot");
        }

        if (after.Count > 1)
        {
            sides.Add($"{after.Count} items in the new snapshot");
        }

        var note = $"Key '{key}' is ambiguous ({string.Join(", ", sides)}). Fix the source or the profile and diff again.";
        return Change.Collision(key, kind, oldCandidates, newCandidates, note);
    }

    private static string? Describe(IReadOnlyList<CatalogItem> items) =>
        items.Count == 0
            ? null
            : string.Join("; ", items.Select(i => $"{i.Code} ({i.Source})").Order(StringComparer.Ordinal));

    private static Dictionary<string, List<CatalogItem>> GroupByKey(CatalogSnapshot snapshot) =>
        snapshot.Items
            .GroupBy(i => i.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
}
