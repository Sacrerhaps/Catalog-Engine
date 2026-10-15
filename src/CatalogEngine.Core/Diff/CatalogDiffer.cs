namespace CatalogEngine.Diff;

/// <summary>Computes the <see cref="ChangeSet"/> that turns one snapshot into another.</summary>
public static class CatalogDiffer
{
    private static readonly string[] FixedFields = [ItemField.Code, ItemField.Series, ItemField.Name, ItemField.Type, ItemField.Currency];

    /// <exception cref="CatalogEngineException">
    /// A snapshot carries read errors (see <see cref="CatalogSnapshot.IsBlockingError"/>) and
    /// <see cref="DiffOptions.AllowSnapshotErrors"/> is not set.
    /// </exception>
    public static ChangeSet Compare(CatalogSnapshot oldSnapshot, CatalogSnapshot newSnapshot, DiffOptions? options = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(oldSnapshot);
        ArgumentNullException.ThrowIfNull(newSnapshot);
        options ??= DiffOptions.Default;
        if (options.PriceJumpThresholdPercent < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The price jump threshold must not be negative.");
        }

        if (!options.AllowSnapshotErrors)
        {
            ReadErrors.ThrowIfAny("diff", oldSnapshot.FindBlockingErrors(), newSnapshot.FindBlockingErrors());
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
                changes.Add(Change.Added(after[0], ChangeFlagRules.ForAddedItem(after[0]) | RenameFlag(rename), RenameNote(rename, "removed")));
            }
            else if (after.Count == 0)
            {
                var rename = renames.GetValueOrDefault(key);
                changes.Add(Change.Removed(before[0], ChangeFlags.Removed | RenameFlag(rename), RenameNote(rename, "added")));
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
            .Select(c => TargetLocks.Covers(oldSnapshot.Locks, c) ? Locked(c) : c)
            .OrderBy(c => c.Key, StringComparer.Ordinal)
            .ThenBy(c => ItemField.Rank(c.Field))
            .ThenBy(c => c.Field, StringComparer.Ordinal)
            .ToList();

        return new ChangeSet
        {
            CreatedUtc = (time ?? TimeProvider.System).GetUtcNow(),
            Old = SnapshotInfo.From(oldSnapshot) with { Locks = TargetLocks.Restrict(oldSnapshot.Locks, ordered.Select(c => c.Key).Distinct(StringComparer.Ordinal)) },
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

        // A currency change and the item's price changes form one unit: all flagged CurrencyChanged, applied
        // together, and never compared as amounts (22,001 TRY -> 650 USD is not a 97% drop).
        var currencyChanged = !string.Equals(before.Currency, after.Currency, StringComparison.Ordinal);
        var priceChanges = before.Prices.Keys.Union(after.Prices.Keys)
            .Select(ItemField.Price)
            .Count(f => !string.Equals(ItemField.Read(before, f), ItemField.Read(after, f), StringComparison.Ordinal));

        var changes = new List<Change>();
        foreach (var field in fields)
        {
            var oldValue = ItemField.Read(before, field);
            var newValue = ItemField.Read(after, field);
            if (string.Equals(oldValue, newValue, StringComparison.Ordinal))
            {
                continue;
            }

            if (field == ItemField.Currency)
            {
                changes.Add(Change.FieldChanged(after.Key, field, oldValue, newValue, after.Source, ChangeFlags.CurrencyChanged, CurrencyNote(oldValue, newValue, priceChanges)));
                continue;
            }

            var flags = ItemField.IsPrice(field, out var point)
                ? ChangeFlagRules.ForPriceChange(
                    before.Prices.TryGetValue(point, out var o) ? o : null,
                    after.Prices.TryGetValue(point, out var n) ? n : null,
                    options.PriceJumpThresholdPercent,
                    currencyChanged)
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
        var removed = oldByKey
            .Where(p => p.Value.Count == 1 && !newByKey.ContainsKey(p.Key))
            .ToLookup(p => ChangeFlagRules.WithoutSeparators(p.Key), p => p.Value[0], StringComparer.Ordinal);

        var pairs = new Dictionary<string, List<CatalogItem>>(StringComparer.Ordinal);
        foreach (var (key, items) in newByKey.Where(p => p.Value.Count == 1 && !oldByKey.ContainsKey(p.Key)))
        {
            foreach (var counterpart in removed[ChangeFlagRules.WithoutSeparators(key)])
            {
                pairs.TryAdd(key, []);
                pairs[key].Add(counterpart);
                pairs.TryAdd(counterpart.Key, []);
                pairs[counterpart.Key].Add(items[0]);
            }
        }

        return pairs;
    }

    /// <summary>
    /// Holds a change the target protects (a value set by hand in the store) for review. Only the old side's locks
    /// count: they belong to the catalog being changed.
    /// </summary>
    private static Change Locked(Change change)
    {
        const string note = "The target protects this value (set by hand in the store); it is only overwritten when a person approves it.";
        return change with
        {
            Flags = change.Flags | ChangeFlags.TargetLocked,
            Note = change.Note is null ? note : $"{change.Note} {note}",
        };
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

    private static string CurrencyNote(string? oldCurrency, string? newCurrency, int priceChanges) =>
        priceChanges == 0
            ? $"Prices are not converted: the same amounts would be read as {newCurrency} instead of {oldCurrency}."
            : $"Prices are not converted: this change and the item's {priceChanges} price change(s) are applied together or not at all.";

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
