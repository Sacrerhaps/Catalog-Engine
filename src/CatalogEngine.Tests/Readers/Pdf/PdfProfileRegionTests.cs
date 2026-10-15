using CatalogEngine.Profiles;
using CatalogEngine.Readers.Pdf;

namespace CatalogEngine.Tests.Readers.Pdf;

public class PdfProfileRegionTests
{
    private const string Profile = """
        { "kind": "pdf", "name": "p", "currency": "USD", "columnGap": 12.5, "lineMergeTolerance": 1.5,
          "row": { "pattern": "^(?<code>NW \\d{2}) (?<p>\\S+)$", "prices": { "p": "List" } },
          "regions": REGIONS }
        """;

    private static PdfProfile Parse(string regions) =>
        (PdfProfile)ProfileLoader.Parse(Profile.Replace("REGIONS", regions, StringComparison.Ordinal));

    [Fact]
    public void Regions_load_in_reading_order_and_feed_the_layout_options()
    {
        var profile = Parse("""[ { "minX": 300, "maxX": 595 }, { "minX": 0, "maxX": 300 } ]""");

        var options = PdfLayoutOptions.From(profile);

        Assert.Equal([300.0, 0.0], options.Regions.Select(r => r.MinX));
        Assert.Equal((1.5, 12.5), (options.LineMergeTolerance, options.ColumnGap));
        Assert.True(profile.Regions[1].Contains(0));
        Assert.False(profile.Regions[1].Contains(300));
    }

    [Theory]
    [InlineData("""[ { "minX": 300, "maxX": 100 } ]""", "regions: each region needs minX < maxX (300..100).")]
    [InlineData("""[ { "minX": 0, "maxX": 310 }, { "minX": 300, "maxX": 595 } ]""", "regions: 0..310 and 300..595 overlap.")]
    [InlineData("""[ { "minX": 0.5, "maxX": 310.5 }, { "minX": 300.25, "maxX": 595 } ]""", "regions: 0.5..310.5 and 300.25..595 overlap.")]
    public void Inverted_or_overlapping_regions_are_rejected(string regions, string message)
    {
        var error = Assert.Throws<ProfileException>(() => Parse(regions));

        Assert.Equal(message, Assert.Single(error.Errors));
    }
}
