using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Model;

public class CatalogItemTests
{
    [Fact]
    public void Create_derives_the_key_from_the_code()
    {
        var item = Catalog.Item("nw-01", 310m);
        Assert.Equal("NW 01", item.Key);
        Assert.Equal("nw-01", item.Code);
    }

    [Fact]
    public void Keys_must_be_normalized()
    {
        var error = Assert.Throws<ArgumentException>(() => new CatalogItem
        {
            Key = "nw-01",
            Code = "nw-01",
            Currency = "USD",
            Source = Catalog.Source(),
        });
        Assert.Contains("not normalized", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_fields_are_trimmed_and_blank_values_dropped()
    {
        var item = CatalogItem.Create(
            "  NW 01 ",
            " usd ",
            Catalog.Source(),
            name: "  Aria  ",
            series: "   ",
            attributes: new Dictionary<string, string> { [" Color "] = " Black ", ["Finish"] = "  " });

        Assert.Equal("NW 01", item.Code);
        Assert.Equal("USD", item.Currency);
        Assert.Equal("Aria", item.Name);
        Assert.Null(item.Series);
        Assert.Equal(new Dictionary<string, string> { ["Color"] = "Black" }, item.Attributes);
    }

    [Fact]
    public void Negative_prices_and_empty_codes_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => Catalog.Item("NW 01", -1m));
        Assert.Throws<ArgumentException>(() => Catalog.Item("NW 01") with { Code = " " });
        Assert.Throws<ArgumentException>(() => Catalog.Item("NW 01") with { Currency = "" });
    }

    [Fact]
    public void Equality_compares_dictionary_contents_and_ignores_price_scale()
    {
        var a = Catalog.Item("NW 01", prices: new Dictionary<string, decimal> { ["A"] = 10.50m, ["B"] = 12m });
        var b = Catalog.Item("NW 01", prices: new Dictionary<string, decimal> { ["B"] = 12.000m, ["A"] = 10.5m });

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, b with { Prices = new Dictionary<string, decimal> { ["A"] = 10.51m, ["B"] = 12m } });
        Assert.NotEqual(a, b with { Attributes = new Dictionary<string, string> { ["Color"] = "Red" } });
    }

    [Fact]
    public void Content_equality_and_fingerprint_ignore_provenance()
    {
        var a = Catalog.Item("NW 01", 310m, source: Catalog.Source(page: 3));
        var b = a with { Source = Catalog.Source(page: 9, file: "renamed.pdf") };

        Assert.NotEqual(a, b);
        Assert.True(a.ContentEquals(b));
        Assert.Equal(a.ContentFingerprint(), b.ContentFingerprint());
        Assert.NotEqual(a.ContentFingerprint(), (a with { Name = "Other" }).ContentFingerprint());
    }

    [Fact]
    public void Dictionaries_are_ordinally_sorted_and_immutable()
    {
        var prices = new Dictionary<string, decimal> { ["b"] = 2m, ["B"] = 1m, ["A"] = 3m };
        var item = Catalog.Item("NW 01", prices: prices);
        prices["Z"] = 9m;

        Assert.Equal(["A", "B", "b"], item.Prices.Keys);
        Assert.False(item.Prices.ContainsKey("Z"));
    }

    [Fact]
    public void ToString_is_compact_and_culture_independent()
    {
        var text = Catalog.Item("NW 01", 1250.5m).ToString();
        Assert.Contains("List: 1250.5", text, StringComparison.Ordinal);
        Assert.Contains("Key = NW 01", text, StringComparison.Ordinal);
    }

    [Fact]
    public void SourceRef_describes_its_location()
    {
        Assert.Equal("list.pdf p.3 r.12", new SourceRef("list.pdf", 3, 12).ToString());
        Assert.Equal("list.csv r.4", new SourceRef("list.csv", Row: 4).ToString());
    }
}
