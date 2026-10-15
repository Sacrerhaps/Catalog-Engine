using CatalogEngine.Diff;
using CatalogEngine.Targets;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Targets;

/// <summary>The applier trusts the content of a change file, never its review annotations.</summary>
public class ChangeSetIntegrityTests
{
    private static CatalogSnapshot Old() => Catalog.Snapshot(Catalog.Item("NW 01", 310m), Catalog.Item("NW 02", 100m));

    private static CatalogSnapshot New() => Catalog.Snapshot(Catalog.Item("NW 01", 9.30m), Catalog.Item("NW 02", 101m));

    [Fact]
    public void Flags_stripped_from_a_change_file_are_detected()
    {
        var target = new InMemoryTarget(Old());
        var changeSet = CatalogDiffer.Compare(Old(), New());
        var stripped = changeSet with { Changes = changeSet.Changes.Select(c => c with { Flags = ChangeFlags.None }).ToList() };

        var error = Assert.Throws<CatalogEngineException>(() => new ChangeApplier().Apply(target, stripped, null, "alice"));

        Assert.Contains("flag", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("NW 01", error.Message, StringComparison.Ordinal);
        Assert.Empty(target.GetJournal());
        Assert.Equal(310m, target.GetSnapshot().ToDictionary()["NW 01"].Prices["List"]);
    }

    [Fact]
    public void Flags_added_to_a_change_file_are_detected_too()
    {
        var changeSet = CatalogDiffer.Compare(Old(), New());
        var tampered = changeSet with
        {
            Changes = changeSet.Changes.Select(c => c.Key == "NW 02" ? c with { Flags = ChangeFlags.PriceJump } : c).ToList(),
        };

        Assert.Contains("NW 02", Assert.Throws<CatalogEngineException>(() => ChangeApplier.Verify(tampered)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_change_file_written_before_removals_were_flagged_must_be_diffed_again()
    {
        var changeSet = CatalogDiffer.Compare(Old(), Catalog.Snapshot(Catalog.Item("NW 01", 310m)));
        var legacy = changeSet with { Changes = changeSet.Changes.Select(c => c with { Flags = ChangeFlags.None }).ToList() };

        var error = Assert.Throws<CatalogEngineException>(() => new ChangeApplier().Apply(new InMemoryTarget(Old()), legacy, null, "alice"));

        Assert.Contains("Re-run the diff", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Likely_rename_flags_are_derived_from_the_change_set_and_cannot_be_stripped()
    {
        var changeSet = CatalogDiffer.Compare(
            Catalog.Snapshot(Catalog.Item("NW01", 310m), Catalog.Item("NW 03", 100m)),
            Catalog.Snapshot(Catalog.Item("NW-01", 310m), Catalog.Item("NW 04", 100m)));
        Assert.Equal(2, changeSet.Changes.Count(c => c.Flags.HasFlag(ChangeFlags.LikelyRename)));

        ChangeApplier.Verify(changeSet);

        var stripped = changeSet with
        {
            Changes = changeSet.Changes.Select(c => c with { Flags = c.Flags & ~ChangeFlags.LikelyRename }).ToList(),
        };
        Assert.Contains("NW 01", Assert.Throws<CatalogEngineException>(() => ChangeApplier.Verify(stripped)).Message, StringComparison.Ordinal);

        // An unrelated addition does not become a rename by being edited into one.
        var invented = changeSet with
        {
            Changes = changeSet.Changes.Select(c => c.Key == "NW 04" ? c with { Flags = c.Flags | ChangeFlags.LikelyRename } : c).ToList(),
        };
        Assert.Contains("NW 04", Assert.Throws<CatalogEngineException>(() => ChangeApplier.Verify(invented)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Flags_are_checked_against_the_change_sets_own_threshold()
    {
        var lenient = CatalogDiffer.Compare(Old(), New(), new DiffOptions { PriceJumpThresholdPercent = 99m });
        Assert.All(lenient.Changes, c => Assert.False(c.Flags.HasFlag(ChangeFlags.PriceJump)));
        ChangeApplier.Verify(lenient);

        // Lowering the threshold in the file without re-flagging is an edit like any other.
        Assert.Throws<CatalogEngineException>(() => ChangeApplier.Verify(lenient with { PriceJumpThresholdPercent = 15m }));
        Assert.Throws<CatalogEngineException>(() => ChangeApplier.Verify(lenient with { PriceJumpThresholdPercent = -1m }));
    }

    [Fact]
    public void A_price_that_is_not_an_amount_is_refused_as_malformed()
    {
        var malformed = Change.FieldChanged("NW 01", ItemField.Price("List"), "310", "abc", null);
        var changeSet = CatalogDiffer.Compare(Old(), Old()) with { Changes = [malformed] };

        var error = Assert.Throws<CatalogEngineException>(() => new ChangeApplier().Apply(new InMemoryTarget(Old()), changeSet, null, "alice"));

        Assert.Contains("malformed", error.Message, StringComparison.Ordinal);
    }
}
