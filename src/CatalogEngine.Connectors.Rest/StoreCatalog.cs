using System.Collections.Immutable;
using System.Globalization;
using CatalogEngine.Connectors.Contract;
using CatalogEngine.Diff;
using CatalogEngine.Targets;

namespace CatalogEngine.Connectors.Rest;

/// <summary>
/// A store's snapshot indexed the way the engine sees it. Store keys are free text (section 3.1), engine keys are in
/// <see cref="CatalogKey"/> form, so every store key is mapped through <see cref="CatalogKey.Normalize"/>: an item the
/// engine created keeps its key unchanged, and an item the store created under its product code ("NW-01") meets the
/// supplier's row for the same code ("NW 01"). Writes always go to the store's own key.
/// </summary>
public sealed class StoreCatalog
{
    /// <summary>Problem code of a store key that has no engine form (nothing but separators).</summary>
    public const string UnmappedKeyCode = "target-key";

    private StoreCatalog(TargetSnapshot snapshot, IReadOnlyDictionary<string, IReadOnlyList<TargetItem>> byEngineKey, IReadOnlyList<string> unmapped)
    {
        Snapshot = snapshot;
        ByEngineKey = byEngineKey;
        UnmappedKeys = unmapped;
    }

    /// <summary>The snapshot as the store sent it.</summary>
    public TargetSnapshot Snapshot { get; }

    /// <summary>Store items (active and inactive) by engine key; more than one only when store keys fold together.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<TargetItem>> ByEngineKey { get; }

    /// <summary>Store keys that do not normalize to an engine key; such items are left out of the engine's view.</summary>
    public IReadOnlyList<string> UnmappedKeys { get; }

    /// <exception cref="CatalogEngineException">The snapshot breaks the contract (section 3 and 4).</exception>
    public static StoreCatalog From(TargetSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var violations = TargetValues.Validate(snapshot);
        if (violations.Count > 0)
        {
            throw new CatalogEngineException(
                $"The store's snapshot does not follow the Catalog Target API v1 ({violations.Count} problem(s)):"
                + Environment.NewLine + string.Join(Environment.NewLine, violations.Take(20).Select(v => "  - " + v)));
        }

        var byKey = new Dictionary<string, List<TargetItem>>(StringComparer.Ordinal);
        var unmapped = new List<string>();
        foreach (var item in snapshot.Items.OrderBy(i => i.Key, StringComparer.Ordinal))
        {
            if (!CatalogKey.TryNormalize(item.Key, out var key))
            {
                unmapped.Add(item.Key);
                continue;
            }

            if (!byKey.TryGetValue(key, out var list))
            {
                byKey[key] = list = [];
            }

            list.Add(item);
        }

        return new StoreCatalog(
            snapshot,
            byKey.ToDictionary(p => p.Key, p => (IReadOnlyList<TargetItem>)p.Value, StringComparer.Ordinal),
            unmapped);
    }

    /// <summary>
    /// The engine's view: active items only (an inactive item counts as removed), the locks of every item, and a
    /// warning for each store key that has no engine form.
    /// </summary>
    public CatalogSnapshot ToEngineSnapshot(string sourceName, DateTimeOffset readUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        var source = new SourceRef(sourceName);
        var items = new List<CatalogItem>();
        var locks = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (key, storeItems) in ByEngineKey.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            foreach (var item in storeItems.Where(i => i.Active))
            {
                items.Add(ToEngineItem(item, key, source));
            }

            // Locks of inactive items count too: "active" protects activating an item again (section 6).
            var entries = storeItems.SelectMany(i => i.Locks).Distinct(StringComparer.Ordinal).ToList();
            if (entries.Count > 0)
            {
                locks[key] = entries;
            }
        }

        var problems = UnmappedKeys
            .Select(k => Problem.Warning(
                UnmappedKeyCode,
                $"Store item '{k}' is left out: its key has no characters a catalog key keeps.",
                source: source))
            .ToList();

        return new CatalogSnapshot
        {
            CreatedUtc = Snapshot.GeneratedUtc ?? readUtc,
            Items = items,
            Problems = problems,
            Locks = locks,
        };
    }

    /// <summary>The engine item for a store item.</summary>
    /// <exception cref="CatalogEngineException">The item cannot be represented (a value the engine model refuses).</exception>
    public static CatalogItem ToEngineItem(TargetItem item, string engineKey, SourceRef source)
    {
        ArgumentNullException.ThrowIfNull(item);
        try
        {
            return new CatalogItem
            {
                Key = engineKey,
                Code = item.Code,
                Series = item.Series,
                Name = item.Name,
                Type = item.Type,
                Currency = item.Currency,
                Attributes = item.Attributes,
                Prices = item.Prices.ToImmutableSortedDictionary(
                    p => p.Key,
                    p => TargetValues.TryParseMoney(p.Value, out var amount)
                        ? amount
                        : throw new ArgumentException($"price '{p.Key}' is not a money string ('{p.Value}')."),
                    StringComparer.Ordinal),
                Source = source,
            };
        }
        catch (ArgumentException ex)
        {
            throw new CatalogEngineException($"Store item '{item.Key}' cannot be read: {ex.Message}", ex);
        }
    }

    /// <summary>The content of an engine item as the store creates it (section 5.1, <c>item</c>).</summary>
    public static NewTargetItem ToNewItem(CatalogItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new NewTargetItem
        {
            Code = item.Code,
            Series = item.Series,
            Name = item.Name,
            Type = item.Type,
            Attributes = item.Attributes.ToDictionary(StringComparer.Ordinal),
            Prices = item.Prices.ToDictionary(p => p.Key, p => Money.ToCanonicalString(p.Value), StringComparer.Ordinal),
            Currency = item.Currency,
        };
    }

    /// <summary>
    /// The wire changes that make the store hold what <paramref name="changes"/> describe. Old values come from the
    /// entry's recorded before states (what the engine read and verified, or, for a forced apply, what it read and
    /// decided to overwrite), so a store edit made since is caught by the store's own precondition check.
    /// </summary>
    internal Translation Translate(IReadOnlyList<Change> changes, JournalEntry entry)
    {
        var before = entry.Items.ToDictionary(t => t.Key, t => t.Before, StringComparer.Ordinal);
        var wire = new List<WireChange>();
        var conflicts = new List<ApplyConflict>();
        foreach (var change in changes)
        {
            var storeItems = ByEngineKey.GetValueOrDefault(change.Key) ?? [];
            var active = storeItems.Where(i => i.Active).ToList();
            var inactive = storeItems.Where(i => !i.Active).ToList();
            if (active.Count > 1 || (change.Kind == ChangeKind.Added && active.Count == 0 && inactive.Count > 1))
            {
                conflicts.Add(new ApplyConflict(
                    change.Id, change.Key, change.Field, null, string.Join(", ", storeItems.Select(i => i.Key)), CanForce: false,
                    "several store items share this key"));
                continue;
            }

            // A value the store locked after the comparison: the change was reviewed as unlocked and nobody chose to
            // overwrite the store's own edit (section 6). A rollback restores what a person applied and is not held.
            if (entry.Operation == JournalOperation.Apply
                && !change.Flags.HasFlag(ChangeFlags.TargetLocked)
                && TargetLocks.Covers(storeItems.SelectMany(i => i.Locks).Distinct(StringComparer.Ordinal).ToList(), change))
            {
                conflicts.Add(new ApplyConflict(
                    change.Id, change.Key, change.Field, change.Old, "locked", CanForce: false,
                    "the store locked this value after the comparison"));
                continue;
            }

            switch (change.Kind)
            {
                case ChangeKind.Changed when active.Count == 0:
                case ChangeKind.Removed when active.Count == 0:
                    conflicts.Add(new ApplyConflict(change.Id, change.Key, change.Field, change.Old, null, CanForce: false, "the item no longer exists in the store"));
                    break;

                case ChangeKind.Changed:
                    var old = before.GetValueOrDefault(change.Key) is { } item ? ItemField.Read(item, change.Field) : change.Old;
                    if (!TargetValues.ValuesEqual(change.Field, old, change.New))
                    {
                        wire.Add(new WireChange(TargetChange.Set(change.Id, active[0].Key, change.Field, old, change.New), change));
                    }

                    break;

                case ChangeKind.Removed:
                    wire.Add(new WireChange(TargetChange.Set(change.Id, active[0].Key, TargetApi.Fields.Active, "true", "false"), change));
                    break;

                case ChangeKind.Added when active.Count > 0:
                    conflicts.Add(new ApplyConflict(change.Id, change.Key, change.Field, "absent", active[0].Code, CanForce: false, "the item already exists in the store"));
                    break;

                case ChangeKind.Added when inactive.Count == 0:
                    wire.Add(new WireChange(TargetChange.Create(change.Id, change.Key, ToNewItem(change.Item!)), change));
                    break;

                case ChangeKind.Added:
                    // Nothing is deleted through the API: the key is still there, deactivated. Activate it and bring
                    // every field up to date (section 12).
                    var stored = inactive[0];
                    wire.Add(new WireChange(TargetChange.Set(change.Id, stored.Key, TargetApi.Fields.Active, "false", "true"), change));
                    var number = 0;
                    foreach (var (field, storeValue, engineValue) in Differences(stored, change.Item!))
                    {
                        number++;
                        var id = string.Create(CultureInfo.InvariantCulture, $"{change.Id}.{number}");
                        wire.Add(new WireChange(TargetChange.Set(id, stored.Key, field, storeValue, engineValue), change));
                    }

                    break;

                default:
                    throw new CatalogEngineException($"Change '{change.Id}' ({change.Kind} on '{change.Field}') cannot be sent to a store.");
            }
        }

        return new Translation(wire, conflicts);
    }

    /// <summary>Fields of a stored (inactive) item that differ from what the engine wants it to hold.</summary>
    private static IEnumerable<(string Field, string? StoreValue, string? EngineValue)> Differences(TargetItem stored, CatalogItem wanted)
    {
        var fields = new List<string> { TargetApi.Fields.Code, TargetApi.Fields.Series, TargetApi.Fields.Name, TargetApi.Fields.Type, TargetApi.Fields.Currency };
        fields.AddRange(stored.Attributes.Keys.Union(wanted.Attributes.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(TargetApi.Fields.Attribute));
        fields.AddRange(stored.Prices.Keys.Union(wanted.Prices.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(TargetApi.Fields.Price));
        foreach (var field in fields)
        {
            var storeValue = TargetValues.Read(stored, field);
            var engineValue = ItemField.Read(wanted, field);
            if (!TargetValues.ValuesEqual(field, storeValue, engineValue))
            {
                yield return (field, storeValue, engineValue);
            }
        }
    }
}

/// <summary>A wire change and the engine change it was made from.</summary>
internal sealed record WireChange(TargetChange Change, Change Source);

/// <summary>What <see cref="StoreCatalog.Translate"/> made of a list of engine changes.</summary>
internal sealed record Translation(IReadOnlyList<WireChange> Changes, IReadOnlyList<ApplyConflict> Conflicts);
