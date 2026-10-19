using CatalogEngine.Diff;
using CatalogEngine.Targets;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Targets;

public class ChangeApplierTests
{
    private readonly ManualTime _time = new();

    private static CatalogSnapshot Old() => Catalog.Snapshot(
        Catalog.Item("NW 01", 310m, name: "Aria Task Chair"),
        Catalog.Item("NW 02", 355m),
        Catalog.Item("NW 20", 210m),
        Catalog.Item("NW 50", 180m));

    private static CatalogSnapshot New() => Catalog.Snapshot(
        Catalog.Item("NW 01", 325m, name: "Aria Task Chair II", source: Catalog.Source(page: 2)),
        Catalog.Item("NW 02", 355m),
        Catalog.Item("NW 40", 640m),
        Catalog.Item("NW 50", 190m),
        Catalog.Item("NW-50", 230m));

    private ChangeApplier Applier => new(_time);

    [Fact]
    public void Applies_every_non_blocked_change_and_journals_before_and_after()
    {
        var target = new InMemoryTarget(Old());
        var changeSet = CatalogDiffer.Compare(Old(), New());

        var entry = Applier.Apply(target, changeSet, null, "alice");

        var catalog = target.GetSnapshot().ToDictionary();
        Assert.Equal(["NW 01", "NW 02", "NW 40", "NW 50"], catalog.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(325m, catalog["NW 01"].Prices["List"]);
        Assert.Equal("Aria Task Chair II", catalog["NW 01"].Name);
        Assert.Equal(Catalog.Source(page: 2), catalog["NW 01"].Source);
        Assert.Equal(180m, catalog["NW 50"].Prices["List"]);

        Assert.Equal(JournalOperation.Apply, entry.Operation);
        Assert.Equal("alice", entry.Actor);
        Assert.Equal(Catalog.Epoch, entry.Utc);
        Assert.False(entry.Forced);
        Assert.Matches(@"^20260115T093000000Z-[0-9a-f]{6}$", entry.Id);
        Assert.Equal(changeSet.Changes.Where(c => !c.IsBlocked).Select(c => c.Id), entry.Changes.Select(c => c.Id));
        Assert.Equal(["NW 01", "NW 20", "NW 40"], entry.Items.Select(t => t.Key));
        Assert.Equal(310m, entry.Items[0].Before!.Prices["List"]);
        Assert.Equal(325m, entry.Items[0].After!.Prices["List"]);
        Assert.Null(entry.Items[1].After);
        Assert.Null(entry.Items[2].Before);
        Assert.Equal(changeSet.New.SourceFiles, entry.SourceFiles);
        Assert.Single(target.GetJournal());
    }

    [Fact]
    public void Applies_only_the_selected_subset()
    {
        var target = new InMemoryTarget(Old());
        var changeSet = CatalogDiffer.Compare(Old(), New());
        var price = changeSet.Changes.Single(c => c.Key == "NW 01" && c.Field == "price:List");

        var entry = Applier.Apply(target, changeSet, [price.Id], "alice");

        var item = target.GetSnapshot().ToDictionary()["NW 01"];
        Assert.Equal(325m, item.Prices["List"]);
        Assert.Equal("Aria Task Chair", item.Name);
        Assert.Single(entry.Changes);
        Assert.True(target.GetSnapshot().ToDictionary().ContainsKey("NW 20"));
    }

    [Fact]
    public void Rejects_unknown_blocked_and_empty_selections()
    {
        var target = new InMemoryTarget(Old());
        var changeSet = CatalogDiffer.Compare(Old(), New());
        var blocked = changeSet.Changes.Single(c => c.IsBlocked);

        var unknown = Assert.Throws<CatalogEngineException>(() => Applier.Apply(target, changeSet, ["ffffffffffffffff", "0000000000000000"], "alice"));
        Assert.Contains("0000000000000000, ffffffffffffffff", unknown.Message, StringComparison.Ordinal);

        var refused = Assert.Throws<CatalogEngineException>(() => Applier.Apply(target, changeSet, [blocked.Id], "alice"));
        Assert.Contains("Blocked", refused.Message, StringComparison.Ordinal);

        var onlyBlocked = changeSet with { Changes = [blocked] };
        Assert.Throws<CatalogEngineException>(() => Applier.Apply(target, onlyBlocked, null, "alice"));
        Assert.Throws<CatalogEngineException>(() => Applier.Apply(target, changeSet, [" "], "alice"));
        Assert.Throws<ArgumentException>(() => Applier.Apply(target, changeSet, null, " "));

        Assert.Empty(target.GetJournal());
        Assert.Equal(Old().Items, target.GetSnapshot().Items);
    }

    [Fact]
    public void Rejects_changes_edited_after_the_diff()
    {
        var target = new InMemoryTarget(Old());
        var changeSet = CatalogDiffer.Compare(Old(), New());
        var tampered = changeSet with
        {
            Changes = changeSet.Changes.Select(c => c.Field == "price:List" && c.Key == "NW 01" ? c with { New = "1" } : c).ToList(),
        };

        var error = Assert.Throws<CatalogEngineException>(() => Applier.Apply(target, tampered, null, "alice"));
        Assert.Contains("edited after the diff", error.Message, StringComparison.Ordinal);
        Assert.Empty(target.GetJournal());
    }

    [Fact]
    public void Rejects_malformed_and_duplicate_changes()
    {
        var target = new InMemoryTarget(Old());
        var item = Catalog.Item("NW 77", 1m);
        var mismatched = Change.Added(item) with { Key = "NW 78" };
        mismatched = mismatched with { Id = mismatched.ComputeId() };
        var malformed = CatalogDiffer.Compare(Old(), Old()) with { Changes = [mismatched] };
        Assert.Contains("malformed", Assert.Throws<CatalogEngineException>(() => Applier.Apply(target, malformed, null, "a")).Message, StringComparison.Ordinal);

        var added = Change.Added(item);
        var duplicated = CatalogDiffer.Compare(Old(), Old()) with { Changes = [added, added] };
        Assert.Contains("More than one", Assert.Throws<CatalogEngineException>(() => Applier.Apply(target, duplicated, null, "a")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_to_apply_over_a_diverged_target()
    {
        var target = new InMemoryTarget(Old());
        var changeSet = CatalogDiffer.Compare(Old(), New());
        var edited = Old().Items.Select(i => i.Key == "NW 01" ? i with { Prices = new Dictionary<string, decimal> { ["List"] = 315m } } : i).ToList();
        target.Overwrite(Old() with { Items = edited });

        var error = Assert.Throws<ApplyConflictException>(() => Applier.Apply(target, changeSet, null, "alice"));

        var conflict = Assert.Single(error.Conflicts);
        Assert.Equal(("NW 01", "price:List", "310", "315", true), (conflict.Key, conflict.Field, conflict.Expected, conflict.Actual, conflict.CanForce));
        Assert.Contains("diverged", error.Message, StringComparison.Ordinal);
        Assert.Contains("NW 01 price:List", error.Message, StringComparison.Ordinal);
        Assert.Empty(target.GetJournal());
        Assert.Equal(315m, target.GetSnapshot().ToDictionary()["NW 01"].Prices["List"]);
    }

    [Fact]
    public void Force_overrides_value_conflicts_and_rollback_restores_the_actual_previous_value()
    {
        var target = new InMemoryTarget(Old());
        var changeSet = CatalogDiffer.Compare(Old(), New());
        var price = changeSet.Changes.Single(c => c.Key == "NW 01" && c.Field == "price:List");
        var edited = Old().Items.Select(i => i.Key == "NW 01" ? i with { Prices = new Dictionary<string, decimal> { ["List"] = 315m } } : i).ToList();
        target.Overwrite(Old() with { Items = edited });

        var entry = Applier.Apply(target, changeSet, [price.Id], "alice", new ApplyOptions { Force = true });

        Assert.True(entry.Forced);
        Assert.Equal(315m, Assert.Single(entry.Items).Before!.Prices["List"]);
        Assert.Equal(325m, target.GetSnapshot().ToDictionary()["NW 01"].Prices["List"]);

        Applier.Rollback(target, entry.Id, "alice");
        Assert.Equal(315m, target.GetSnapshot().ToDictionary()["NW 01"].Prices["List"]);
    }

    [Fact]
    public void Structural_conflicts_cannot_be_forced()
    {
        var changeSet = CatalogDiffer.Compare(Old(), New());
        var force = new ApplyOptions { Force = true };

        // NW 40 already exists and NW 01 is gone: both make the change set meaningless.
        var diverged = new InMemoryTarget(Old() with
        {
            Items = Old().Items.Where(i => i.Key != "NW 01").Append(Catalog.Item("NW 40", 1m)).ToList(),
        });

        var error = Assert.Throws<ApplyConflictException>(() => Applier.Apply(diverged, changeSet, null, "alice", force));
        Assert.Contains(error.Conflicts, c => c.Key == "NW 40" && !c.CanForce);
        Assert.Contains(error.Conflicts, c => c.Key == "NW 01" && !c.CanForce);
        Assert.Contains("cannot be forced", error.Message, StringComparison.Ordinal);
        Assert.Empty(diverged.GetJournal());
    }

    [Fact]
    public void Removing_a_modified_item_is_a_forceable_conflict()
    {
        var changeSet = CatalogDiffer.Compare(Old(), New());
        var removal = changeSet.Removed.Single();
        var target = new InMemoryTarget(Old() with
        {
            Items = Old().Items.Select(i => i.Key == "NW 20" ? i with { Name = "Renamed" } : i).ToList(),
        });

        var conflict = Assert.Single(Assert.Throws<ApplyConflictException>(() => Applier.Apply(target, changeSet, [removal.Id], "a")).Conflicts);
        Assert.True(conflict.CanForce);

        var entry = Applier.Apply(target, changeSet, [removal.Id], "a", new ApplyOptions { Force = true });
        Assert.Equal("Renamed", Assert.Single(entry.Items).Before!.Name);

        Applier.Rollback(target, entry.Id, "a");
        Assert.Equal("Renamed", target.GetSnapshot().ToDictionary()["NW 20"].Name);
    }

    [Fact]
    public void Rollback_restores_the_exact_previous_catalog()
    {
        var original = Old();
        var target = new InMemoryTarget(original);
        var applied = Applier.Apply(target, CatalogDiffer.Compare(Old(), New()), null, "alice");
        _time.Advance(TimeSpan.FromHours(1));

        var rollback = Applier.Rollback(target, applied.Id, "bob");

        Assert.Equal(original.Items, target.GetSnapshot().Items);
        Assert.Equal(JournalOperation.Rollback, rollback.Operation);
        Assert.Equal(applied.Id, rollback.Reverts);
        Assert.Equal("bob", rollback.Actor);
        Assert.Equal(Catalog.Epoch.AddHours(1), rollback.Utc);
        Assert.Equal(applied.Changes.Count, rollback.Changes.Count);
        Assert.Equal(applied.Items.Select(t => (t.Key, t.Before, t.After)), rollback.Items.Select(t => (t.Key, t.After, t.Before)));
        Assert.Equal(2, target.GetJournal().Count);
    }

    [Fact]
    public void Rollback_is_refused_when_the_target_diverged_unless_forced()
    {
        var target = new InMemoryTarget(Old());
        var applied = Applier.Apply(target, CatalogDiffer.Compare(Old(), New()), null, "alice");
        var current = target.GetSnapshot();
        target.Overwrite(current with
        {
            Items = current.Items.Select(i => i.Key == "NW 01" ? i with { Prices = new Dictionary<string, decimal> { ["List"] = 999m } } : i).ToList(),
        });

        var error = Assert.Throws<ApplyConflictException>(() => Applier.Rollback(target, applied.Id, "bob"));
        var conflict = Assert.Single(error.Conflicts);
        Assert.Equal(("price:List", "325", "999"), (conflict.Field, conflict.Expected, conflict.Actual));
        Assert.Contains("roll back", error.Message, StringComparison.Ordinal);
        Assert.Single(target.GetJournal());

        var forced = Applier.Rollback(target, applied.Id, "bob", new ApplyOptions { Force = true });
        Assert.True(forced.Forced);
        Assert.Equal(310m, target.GetSnapshot().ToDictionary()["NW 01"].Prices["List"]);
    }

    [Fact]
    public void Rollback_refuses_unknown_and_already_reverted_entries_but_allows_redo()
    {
        var target = new InMemoryTarget(Old());
        var applied = Applier.Apply(target, CatalogDiffer.Compare(Old(), New()), null, "alice");
        var rollback = Applier.Rollback(target, applied.Id, "alice");

        Assert.Contains("not found", Assert.Throws<CatalogEngineException>(() => Applier.Rollback(target, "nope", "a")).Message, StringComparison.Ordinal);
        Assert.Contains(rollback.Id, Assert.Throws<CatalogEngineException>(() => Applier.Rollback(target, applied.Id, "a")).Message, StringComparison.Ordinal);

        // Rolling back the rollback re-applies the import.
        Applier.Rollback(target, rollback.Id, "alice");
        Assert.Equal(325m, target.GetSnapshot().ToDictionary()["NW 01"].Prices["List"]);
        Assert.True(target.GetSnapshot().ToDictionary().ContainsKey("NW 40"));
        Assert.False(target.GetSnapshot().ToDictionary().ContainsKey("NW 20"));
    }

    [Fact]
    public void Refuses_targets_that_hold_duplicate_keys()
    {
        // The in-memory and JSON file targets keep one item per key; holding two, they refuse to write at all.
        var target = new InMemoryTarget(Catalog.Snapshot(Catalog.Item("NW 01", 1m), Catalog.Item("NW-01", 2m)));
        var changeSet = CatalogDiffer.Compare(CatalogSnapshot.Empty, Catalog.Snapshot(Catalog.Item("NW 02", 1m)));
        var error = Assert.Throws<CatalogEngineException>(() => Applier.Apply(target, changeSet, null, "a"));
        Assert.Contains("duplicate keys", error.Message, StringComparison.Ordinal);
        Assert.Empty(target.GetJournal());
    }

    [Fact]
    public void A_duplicate_key_in_a_store_blocks_only_changes_to_that_key()
    {
        // A store reached over an API can hold two items that fold into one catalog key. The diff blocks that key
        // (KeyCollision); changes to every other key still apply, and a change to the duplicated key is refused.
        var store = new TolerantTarget(Catalog.Snapshot(Catalog.Item("NW 01", 1m), Catalog.Item("NW-01", 2m), Catalog.Item("NW 02", 5m)));
        var changeSet = CatalogDiffer.Compare(store.GetSnapshot(), Catalog.Snapshot(Catalog.Item("NW 01", 3m), Catalog.Item("NW 02", 6m)));
        Assert.All(changeSet.Changes.Where(c => c.Key == "NW 01"), c => Assert.True(c.IsBlocked));

        var entry = Applier.Apply(store, changeSet, null, "a");
        Assert.All(entry.Changes, c => Assert.Equal("NW 02", c.Key));

        var later = CatalogDiffer.Compare(CatalogSnapshot.Empty, Catalog.Snapshot(Catalog.Item("NW 01", 3m)));
        var error = Assert.Throws<CatalogEngineException>(() => Applier.Apply(store, later, null, "a"));
        Assert.Contains("NW 01 more than once", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Lost_updates_between_read_and_write_are_detected_by_the_target()
    {
        var inner = new InMemoryTarget(Old());
        var racing = new RacingTarget(inner);

        Assert.Throws<TargetConcurrencyException>(() => Applier.Apply(racing, CatalogDiffer.Compare(Old(), New()), null, "alice"));
        Assert.Empty(inner.GetJournal());
    }

    [Fact]
    public void FindConflicts_is_a_dry_run()
    {
        var changeSet = CatalogDiffer.Compare(Old(), New());
        Assert.Empty(ChangeApplier.FindConflicts(Old().ToDictionary(), changeSet.Changes.Where(c => !c.IsBlocked)));
        Assert.NotEmpty(ChangeApplier.FindConflicts(New().Items.Take(2).ToDictionary(i => i.Key), changeSet.Changes.Where(c => !c.IsBlocked)));
    }

    /// <summary>Simulates another writer committing between the engine's read and its write.</summary>
    /// <summary>A store that holds whatever it holds, duplicates included, and records what it is asked to write.</summary>
    private sealed class TolerantTarget(CatalogSnapshot snapshot) : ITarget
    {
        private readonly List<JournalEntry> _journal = [];

        public CatalogSnapshot GetSnapshot() => snapshot;

        public IReadOnlyList<JournalEntry> GetJournal() => _journal;

        public void Apply(IReadOnlyList<Change> changes, JournalEntry entry) => _journal.Add(entry);
    }

    private sealed class RacingTarget(InMemoryTarget inner) : ITarget
    {
        public CatalogSnapshot GetSnapshot() => inner.GetSnapshot();

        public IReadOnlyList<JournalEntry> GetJournal() => inner.GetJournal();

        public void Apply(IReadOnlyList<Change> changes, JournalEntry entry)
        {
            var current = inner.GetSnapshot();
            inner.Overwrite(current with
            {
                Items = current.Items.Select(i => i.Key == "NW 01" ? i with { Name = "Edited concurrently" } : i).ToList(),
            });
            inner.Apply(changes, entry);
        }
    }
}
