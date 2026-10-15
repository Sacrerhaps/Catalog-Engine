using CatalogEngine.Diff;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Diff;

public class ItemFieldTests
{
    private static readonly CatalogItem Sample = Catalog.Item(
        "NW-01",
        name: "Aria",
        series: "A",
        type: "Chair",
        prices: new Dictionary<string, decimal> { ["List"] = 310.50m },
        attributes: new Dictionary<string, string> { ["Color"] = "Black" });

    [Theory]
    [InlineData("code", "NW-01")]
    [InlineData("name", "Aria")]
    [InlineData("series", "A")]
    [InlineData("type", "Chair")]
    [InlineData("currency", "USD")]
    [InlineData("price:List", "310.5")]
    [InlineData("price:Dealer", null)]
    [InlineData("attr:Color", "Black")]
    [InlineData("attr:Width", null)]
    public void Read_returns_canonical_text(string field, string? expected) =>
        Assert.Equal(expected, ItemField.Read(Sample, field));

    [Fact]
    public void Write_round_trips_every_field_kind()
    {
        var item = Sample;
        item = ItemField.Write(item, "code", "NW 01");
        item = ItemField.Write(item, "name", null);
        item = ItemField.Write(item, "currency", "eur");
        item = ItemField.Write(item, "price:List", "99.9");
        item = ItemField.Write(item, "price:Dealer", "80");
        item = ItemField.Write(item, "attr:Color", null);
        item = ItemField.Write(item, "attr:Width", "82 cm");

        Assert.Equal("NW 01", item.Code);
        Assert.Null(item.Name);
        Assert.Equal("EUR", item.Currency);
        Assert.Equal(new Dictionary<string, decimal> { ["Dealer"] = 80m, ["List"] = 99.9m }, item.Prices);
        Assert.Equal(new Dictionary<string, string> { ["Width"] = "82 cm" }, item.Attributes);
        Assert.Equal(Sample.Key, item.Key);

        Assert.Null(ItemField.Read(ItemField.Write(item, "price:List", null), "price:List"));
        Assert.Equal("Bench", ItemField.Write(item, "type", "Bench").Type);
        Assert.Equal("B", ItemField.Write(item, "series", "B").Series);
    }

    [Theory]
    [InlineData("code")]
    [InlineData("currency")]
    public void Required_fields_cannot_be_removed(string field) =>
        Assert.Throws<ArgumentException>(() => ItemField.Write(Sample, field, null));

    [Theory]
    [InlineData("item", true, false)]
    [InlineData("code", true, false)]
    [InlineData("series", true, true)]
    [InlineData("attr:Material", true, true)]
    [InlineData("price:A", true, false)]
    [InlineData("price:", false, false)]
    [InlineData("attr:", false, false)]
    [InlineData("colour", false, false)]
    [InlineData(null, false, false)]
    public void Field_paths_are_validated(string? field, bool valid, bool text)
    {
        Assert.Equal(valid, ItemField.IsValid(field));
        Assert.Equal(text, ItemField.IsTextField(field));
    }

    [Fact]
    public void Unknown_fields_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => ItemField.Read(Sample, "colour"));
        Assert.Throws<ArgumentException>(() => ItemField.Write(Sample, "item", "x"));
        Assert.Equal("price:List", ItemField.Price(" List "));
        Assert.Equal("attr:Color", ItemField.Attribute("Color"));
    }
}
