using CatalogEngine.Diff;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Diff;

public class ChangeTests
{
    [Fact]
    public void ComputeId_matches_the_factory_id_for_every_kind()
    {
        var item = Catalog.Item("NW 01", 310m);
        Change[] changes =
        [
            Change.Added(item),
            Change.Removed(item),
            Change.FieldChanged("NW 01", ItemField.Price("List"), "310", "325", item.Source),
        ];

        Assert.All(changes, c => Assert.Equal(c.Id, c.ComputeId()));
        Assert.NotEqual(changes[0].Id, changes[1].Id);
    }

    [Fact]
    public void Editing_a_change_breaks_its_id()
    {
        var change = Change.FieldChanged("NW 01", ItemField.Price("List"), "310", "325", null);
        Assert.NotEqual(change.Id, (change with { New = "3250" }).ComputeId());

        var added = Change.Added(Catalog.Item("NW 01", 310m));
        Assert.NotEqual(added.Id, (added with { Item = Catalog.Item("NW 01", 1m) }).ComputeId());
    }

    [Fact]
    public void Null_and_empty_values_hash_differently()
    {
        Assert.NotEqual(
            Change.ComputeId("NW 01", "name", null, "x"),
            Change.ComputeId("NW 01", "name", string.Empty, "x"));
    }

    [Fact]
    public void Deltas_exist_only_for_price_changes_with_both_values()
    {
        Assert.Null(Change.FieldChanged("NW 01", ItemField.Name, "1", "2", null).Delta);
        Assert.Null(Change.FieldChanged("NW 01", ItemField.Price("A"), null, "2", null).DeltaPercent);

        var drop = Change.FieldChanged("NW 01", ItemField.Price("A"), "300", "200", null);
        Assert.Equal(-100m, drop.Delta);
        Assert.Equal(-33.33m, drop.DeltaPercent);
    }

    [Fact]
    public void Field_changes_must_target_a_field()
    {
        Assert.Throws<ArgumentException>(() => Change.FieldChanged("NW 01", ItemField.Item, null, null, null));
        Assert.Throws<ArgumentException>(() => Change.FieldChanged("NW 01", "colour", null, "x", null));
    }

    [Fact]
    public void ToString_is_compact()
    {
        var text = Change.FieldChanged("NW 01", ItemField.Price("A"), "1", "2", null, ChangeFlags.PriceJump).ToString();
        Assert.Contains("Field = price:A, Old = 1, New = 2, Flags = PriceJump", text, StringComparison.Ordinal);
    }
}
