using CatalogEngine.Diff;
using CatalogEngine.Targets;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Diff;

/// <summary>A currency change and the price changes of the same item are one unit of review and of apply.</summary>
public class CurrencyChangeTests
{
    private static CatalogSnapshot InLira() => Catalog.Snapshot(
        Catalog.Item("A-1", 22001m, currency: "TRY"),
        Catalog.Item("A-2", 100m, currency: "TRY"),
        Catalog.Item("A-3", 500m, currency: "TRY"));

    private static CatalogSnapshot Mixed() => Catalog.Snapshot(
        Catalog.Item("A-1", 650m, currency: "USD"),
        Catalog.Item("A-2", 100m, currency: "USD"),
        Catalog.Item("A-3", 1000m, currency: "TRY"));

    [Fact]
    public void Price_changes_across_a_currency_change_carry_no_jump_or_percentage()
    {
        var changes = CatalogDiffer.Compare(InLira(), Mixed()).Changes;
        var price = changes.Single(c => c.Key == "A 1" && c.Field == ItemField.Price("List"));

        Assert.Null(price.Delta);
        Assert.Null(price.DeltaPercent);
        Assert.False(price.Flags.HasFlag(ChangeFlags.PriceJump));

        // Same currency on both sides: the usual arithmetic and threshold apply.
        var sameCurrency = changes.Single(c => c.Key == "A 3" && c.Field == ItemField.Price("List"));
        Assert.Equal(100m, sameCurrency.DeltaPercent);
        Assert.True(sameCurrency.Flags.HasFlag(ChangeFlags.PriceJump));
    }

    [Fact]
    public void The_currency_change_and_its_price_changes_are_flagged_as_one_unit()
    {
        var changes = CatalogDiffer.Compare(InLira(), Mixed()).Changes.Where(c => c.Key == "A 1").ToList();

        Assert.Equal([ItemField.Currency, ItemField.Price("List")], changes.Select(c => c.Field));
        Assert.All(changes, c => Assert.Equal(ChangeFlags.CurrencyChanged, c.Flags));
        Assert.Contains("1 price change(s) are applied together", changes[0].Note, StringComparison.Ordinal);

        // Same amount, new currency: still a flagged change, and the note says what it means.
        var relabelled = Assert.Single(CatalogDiffer.Compare(InLira(), Mixed()).Changes, c => c.Key == "A 2");
        Assert.Equal((ItemField.Currency, ChangeFlags.CurrencyChanged), (relabelled.Field, relabelled.Flags));
        Assert.Contains("same amounts would be read as USD", relabelled.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_and_zero_prices_are_still_flagged_across_a_currency_change()
    {
        var before = Catalog.Item("A-1", prices: new Dictionary<string, decimal> { ["List"] = 22001m, ["Fabric"] = 23500m }, currency: "TRY");
        var after = Catalog.Item("A-1", prices: new Dictionary<string, decimal> { ["List"] = 0m }, currency: "USD");

        var flags = CatalogDiffer.CompareItems(before, after).ToDictionary(c => c.Field, c => c.Flags);

        Assert.Equal(ChangeFlags.CurrencyChanged | ChangeFlags.PriceMissing, flags[ItemField.Price("Fabric")]);
        Assert.Equal(ChangeFlags.CurrencyChanged | ChangeFlags.SuspiciousZero, flags[ItemField.Price("List")]);
    }

    [Fact]
    public void Applying_part_of_a_currency_change_is_refused()
    {
        var target = new InMemoryTarget(InLira());
        var changeSet = CatalogDiffer.Compare(InLira(), Mixed());
        var currency = changeSet.Changes.Single(c => c.Key == "A 1" && c.Field == ItemField.Currency);
        var price = changeSet.Changes.Single(c => c.Key == "A 1" && c.Field == ItemField.Price("List"));
        var applier = new ChangeApplier(new ManualTime());

        var alone = Assert.Throws<CatalogEngineException>(() => applier.Apply(target, changeSet, [currency.Id], "alice"));
        Assert.Contains(price.Id, alone.Message, StringComparison.Ordinal);
        var withoutCurrency = Assert.Throws<CatalogEngineException>(() => applier.Apply(target, changeSet, [price.Id], "alice"));
        Assert.Contains(currency.Id, withoutCurrency.Message, StringComparison.Ordinal);
        Assert.Empty(target.GetJournal());

        applier.Apply(target, changeSet, [currency.Id, price.Id], "alice");
        var item = target.GetSnapshot().ToDictionary()["A 1"];
        Assert.Equal(("USD", 650m), (item.Currency, item.Prices["List"]));
    }

    [Fact]
    public void Rollback_reverts_the_whole_currency_unit()
    {
        var target = new InMemoryTarget(InLira());
        var applier = new ChangeApplier(new ManualTime());
        var entry = applier.Apply(target, CatalogDiffer.Compare(InLira(), Mixed()), null, "alice");

        applier.Rollback(target, entry.Id, "bob");

        Assert.Equal(InLira().Items, target.GetSnapshot().Items);
    }
}
