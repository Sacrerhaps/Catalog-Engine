using CatalogEngine.Diff;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Diff;

public class CatalogDifferTests
{
    private static readonly Dictionary<string, decimal> FabricLeather = new() { ["Fabric"] = 820m, ["Leather"] = 1140m };

    [Fact]
    public void Detects_added_removed_changed_and_unchanged_items()
    {
        var old = Catalog.Snapshot(
            Catalog.Item("NW 01", 310m),
            Catalog.Item("NW 02", 355m),
            Catalog.Item("NW 20", 210m));
        var @new = Catalog.Snapshot(
            Catalog.Item("NW 01", 325m),
            Catalog.Item("NW 02", 355m),
            Catalog.Item("NW 40", 640m));

        var changes = CatalogDiffer.Compare(old, @new, time: new ManualTime());

        var added = Assert.Single(changes.Added);
        Assert.Equal("NW 40", added.Key);
        Assert.Equal(ItemField.Item, added.Field);
        Assert.Equal(640m, added.Item!.Prices["List"]);

        var removed = Assert.Single(changes.Removed);
        Assert.Equal("NW 20", removed.Key);
        Assert.Equal(210m, removed.Item!.Prices["List"]);
        Assert.Equal(ChangeFlags.Removed, removed.Flags);

        var changed = Assert.Single(changes.Changed);
        Assert.Equal(("NW 01", "price:List", "310", "325"), (changed.Key, changed.Field, changed.Old, changed.New));
        Assert.Equal(15m, changed.Delta);
        Assert.Equal(4.84m, changed.DeltaPercent);

        Assert.Equal(1, changes.UnchangedCount);
        Assert.Equal(new ChangeSummary(1, 1, 1, 1, 1, 1, 0), changes.Summary);
        Assert.Equal(Catalog.Epoch, changes.CreatedUtc);
        Assert.Equal(3, changes.Old.ItemCount);
        Assert.Equal("northwind-test", changes.New.ProfileName);
    }

    [Fact]
    public void Reports_field_level_changes_for_text_attributes_and_price_points()
    {
        var before = Catalog.Item(
            "NW-10",
            name: "Bora Lounge Chair",
            series: "Bora",
            type: "Lounge",
            prices: FabricLeather,
            attributes: new Dictionary<string, string> { ["Color"] = "Sand", ["Legs"] = "Oak" });
        var after = Catalog.Item(
            "NW 10",
            name: "Bora Lounge Chair II",
            series: "Bora+",
            type: "Lounge chair",
            currency: "USD",
            prices: new Dictionary<string, decimal> { ["Fabric"] = 820m, ["Velvet"] = 990m },
            attributes: new Dictionary<string, string> { ["Color"] = "Moss", ["Width"] = "82 cm" });

        var changes = CatalogDiffer.CompareItems(before, after);

        (string Field, string? Old, string? New)[] expected =
            [
                ("code", "NW-10", "NW 10"),
                ("series", "Bora", "Bora+"),
                ("name", "Bora Lounge Chair", "Bora Lounge Chair II"),
                ("type", "Lounge", "Lounge chair"),
                ("attr:Color", "Sand", "Moss"),
                ("attr:Legs", "Oak", null),
                ("attr:Width", null, "82 cm"),
                ("price:Leather", "1140", null),
                ("price:Velvet", null, "990"),
            ];
        Assert.Equal(expected, changes.Select(c => (c.Field, c.Old, c.New)));
        Assert.All(changes, c => Assert.Equal(ChangeKind.Changed, c.Kind));
        Assert.All(changes, c => Assert.Equal(after.Source, c.Source));
    }

    [Fact]
    public void Currency_changes_are_reported()
    {
        var change = Assert.Single(CatalogDiffer.CompareItems(Catalog.Item("NW 01", 310m), Catalog.Item("NW 01", 310m, currency: "EUR")));
        Assert.Equal(("currency", "USD", "EUR"), (change.Field, change.Old, change.New));
    }

    [Theory]
    [InlineData(100, 115, false)]
    [InlineData(100, 115.01, true)]
    [InlineData(100, 85, false)]
    [InlineData(100, 84.99, true)]
    [InlineData(820, 1000, true)]
    public void Price_jumps_are_flagged_strictly_above_the_threshold(double oldPrice, double newPrice, bool flagged)
    {
        var change = Assert.Single(CatalogDiffer.CompareItems(Catalog.Item("NW 01", (decimal)oldPrice), Catalog.Item("NW 01", (decimal)newPrice)));
        Assert.Equal(flagged, change.Flags.HasFlag(ChangeFlags.PriceJump));
    }

    [Fact]
    public void The_price_jump_threshold_is_configurable()
    {
        var options = new DiffOptions { PriceJumpThresholdPercent = 3m };
        var change = Assert.Single(CatalogDiffer.CompareItems(Catalog.Item("NW 01", 310m), Catalog.Item("NW 01", 325m), options));
        Assert.Equal(ChangeFlags.PriceJump, change.Flags);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CatalogDiffer.Compare(CatalogSnapshot.Empty, CatalogSnapshot.Empty, new DiffOptions { PriceJumpThresholdPercent = -1 }));
    }

    [Fact]
    public void Missing_and_zero_prices_are_flagged()
    {
        var before = Catalog.Item("NW 11", prices: new Dictionary<string, decimal> { ["Fabric"] = 1450m, ["Leather"] = 1990m, ["Wool"] = 0m });
        var after = Catalog.Item("NW 11", prices: new Dictionary<string, decimal> { ["Fabric"] = 0m, ["Wool"] = 300m });

        var changes = CatalogDiffer.CompareItems(before, after).ToDictionary(c => c.Field);

        Assert.Equal(ChangeFlags.SuspiciousZero | ChangeFlags.PriceJump, changes["price:Fabric"].Flags);
        Assert.Equal(ChangeFlags.PriceMissing, changes["price:Leather"].Flags);
        Assert.Equal(ChangeFlags.None, changes["price:Wool"].Flags);
        Assert.Null(changes["price:Wool"].DeltaPercent);
        Assert.Equal(300m, changes["price:Wool"].Delta);
        Assert.Null(changes["price:Leather"].Delta);
    }

    [Fact]
    public void Added_items_without_prices_or_with_zero_prices_are_flagged()
    {
        var @new = Catalog.Snapshot(
            Catalog.Item("NW 40"),
            Catalog.Item("NW 41", 0m),
            Catalog.Item("NW 42", 10m));

        var flags = CatalogDiffer.Compare(CatalogSnapshot.Empty, @new).Changes.ToDictionary(c => c.Key, c => c.Flags);

        Assert.Equal(ChangeFlags.PriceMissing, flags["NW 40"]);
        Assert.Equal(ChangeFlags.SuspiciousZero, flags["NW 41"]);
        Assert.Equal(ChangeFlags.None, flags["NW 42"]);
    }

    [Fact]
    public void Duplicate_keys_become_one_blocked_change_instead_of_a_removal()
    {
        var old = Catalog.Snapshot(Catalog.Item("NW 50", 180m), Catalog.Item("NW 60", 10m));
        var @new = Catalog.Snapshot(
            Catalog.Item("NW-50", 180m, source: Catalog.Source(row: 8)),
            Catalog.Item("NW 50", 230m, source: Catalog.Source(row: 9)),
            Catalog.Item("NW 60", 10m),
            Catalog.Item("NW 70", 1m, source: Catalog.Source(row: 11)),
            Catalog.Item("nw 70", 2m, source: Catalog.Source(row: 12)));

        var changes = CatalogDiffer.Compare(old, @new);

        Assert.Equal(2, changes.Changes.Count);
        var existing = changes.Changes[0];
        Assert.Equal(("NW 50", ChangeKind.Changed, ChangeFlags.KeyCollision), (existing.Key, existing.Kind, existing.Flags));
        Assert.True(existing.IsBlocked);
        Assert.Null(existing.Item);
        Assert.Contains("2 items in the new snapshot", existing.Note, StringComparison.Ordinal);
        Assert.Contains("r.8", existing.New, StringComparison.Ordinal);
        Assert.Contains("r.9", existing.New, StringComparison.Ordinal);

        var brandNew = changes.Changes[1];
        Assert.Equal(("NW 70", ChangeKind.Added, ChangeFlags.KeyCollision), (brandNew.Key, brandNew.Kind, brandNew.Flags));
        Assert.Empty(changes.Removed);
        Assert.Equal(1, changes.UnchangedCount);
        Assert.Equal(2, changes.Summary.Blocked);
    }

    [Fact]
    public void Duplicates_in_the_old_snapshot_are_blocked_too()
    {
        var old = Catalog.Snapshot(Catalog.Item("NW 50", 1m), Catalog.Item("NW-50", 2m));
        var change = Assert.Single(CatalogDiffer.Compare(old, CatalogSnapshot.Empty).Changes);
        Assert.Equal((ChangeKind.Removed, true), (change.Kind, change.IsBlocked));
        Assert.Contains("old snapshot", change.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void A_code_that_only_changed_its_separators_is_flagged_as_a_likely_rename()
    {
        var old = Catalog.Snapshot(Catalog.Item("NW01", 310m), Catalog.Item("NW 02", 355m), Catalog.Item("NW 03", 400m));
        var @new = Catalog.Snapshot(Catalog.Item("NW-01", 310m), Catalog.Item("NW 02", 355m), Catalog.Item("NW 04", 420m));

        var changes = CatalogDiffer.Compare(old, @new).Changes.ToDictionary(c => c.Key);

        var removed = changes["NW01"];
        var added = changes["NW 01"];
        Assert.Equal((ChangeKind.Removed, ChangeFlags.Removed | ChangeFlags.LikelyRename), (removed.Kind, removed.Flags));
        Assert.Equal((ChangeKind.Added, ChangeFlags.LikelyRename), (added.Kind, added.Flags));
        Assert.Contains("'NW-01'", removed.Note, StringComparison.Ordinal);
        Assert.Contains("'NW01'", added.Note, StringComparison.Ordinal);
        Assert.False(added.IsBlocked);

        // Unrelated additions and removals are not paired.
        Assert.Equal(ChangeFlags.Removed, changes["NW 03"].Flags);
        Assert.Equal(ChangeFlags.None, changes["NW 04"].Flags);
        Assert.Null(changes["NW 03"].Note);
    }

    [Fact]
    public void A_likely_rename_keeps_the_other_flags_of_the_added_item()
    {
        var changes = CatalogDiffer.Compare(
            Catalog.Snapshot(Catalog.Item("NW 01 A", 310m)),
            Catalog.Snapshot(Catalog.Item("NW-01A", 0m))).Changes.ToDictionary(c => c.Key);

        Assert.Equal(ChangeFlags.LikelyRename | ChangeFlags.SuspiciousZero, changes["NW 01A"].Flags);
        Assert.Equal(ChangeFlags.Removed | ChangeFlags.LikelyRename, changes["NW 01 A"].Flags);
    }

    [Fact]
    public void Codes_that_fold_to_the_same_key_stay_a_blocked_collision()
    {
        var old = Catalog.Snapshot(Catalog.Item("SK-10", 100m));
        var @new = Catalog.Snapshot(Catalog.Item("ŞK-10", 100m, source: Catalog.Source(row: 3)), Catalog.Item("SK-10", 120m, source: Catalog.Source(row: 4)));

        var change = Assert.Single(CatalogDiffer.Compare(old, @new).Changes);

        Assert.Equal(("SK 10", ChangeFlags.KeyCollision), (change.Key, change.Flags));
        Assert.True(change.IsBlocked);
    }

    [Fact]
    public void Ordering_and_ids_are_deterministic_regardless_of_input_order()
    {
        CatalogItem[] oldItems = [Catalog.Item("NW 03", 1m), Catalog.Item("NW 01", 1m, name: "A"), Catalog.Item("NW 02", 5m)];
        CatalogItem[] newItems = [Catalog.Item("NW 04", 9m), Catalog.Item("NW 01", 2m, name: "B"), Catalog.Item("NW 02", 6m)];

        var first = CatalogDiffer.Compare(Catalog.Snapshot(oldItems), Catalog.Snapshot(newItems));
        var second = CatalogDiffer.Compare(
            new CatalogSnapshot { Items = oldItems.Reverse().ToList() },
            new CatalogSnapshot { Items = newItems.Reverse().ToList() });

        Assert.Equal(first.Changes.Select(c => c.Id), second.Changes.Select(c => c.Id));
        Assert.Equal(
            ["NW 01 name", "NW 01 price:List", "NW 02 price:List", "NW 03 item", "NW 04 item"],
            first.Changes.Select(c => $"{c.Key} {c.Field}"));
        Assert.Equal(first.Changes.Count, first.Changes.Select(c => c.Id).Distinct().Count());
    }

    [Fact]
    public void Ids_do_not_depend_on_provenance_or_price_scale_but_do_depend_on_values()
    {
        Change Diff(CatalogItem before, CatalogItem after) => Assert.Single(CatalogDiffer.CompareItems(before, after));

        var baseline = Diff(Catalog.Item("NW 01", 310m), Catalog.Item("NW 01", 325m));
        var otherPage = Diff(Catalog.Item("NW 01", 310.00m), Catalog.Item("NW 01", 325.0m, source: Catalog.Source(page: 42)));
        var otherValue = Diff(Catalog.Item("NW 01", 310m), Catalog.Item("NW 01", 326m));

        Assert.Equal(baseline.Id, otherPage.Id);
        Assert.NotEqual(baseline.Id, otherValue.Id);
        Assert.Matches("^[0-9a-f]{16}$", baseline.Id);
    }

    [Fact]
    public void Identical_snapshots_produce_an_empty_change_set()
    {
        var snapshot = Catalog.Snapshot(Catalog.Item("NW 01", 1m), Catalog.Item("NW 02", 2m));
        var changes = CatalogDiffer.Compare(snapshot, snapshot);
        Assert.True(changes.IsEmpty);
        Assert.Equal(2, changes.UnchangedCount);
        Assert.Null(changes.Find("0000000000000000"));
    }
}
