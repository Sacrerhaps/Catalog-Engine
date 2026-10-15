using CatalogEngine.Profiles;

namespace CatalogEngine.Tests.Profiles;

/// <summary>Row mappings that the reader would silently ignore are rejected when the profile is loaded.</summary>
public class PdfProfileValidationTests
{
    private static string Profile(string row, string columns = "[]") => $$"""
        { "kind": "pdf", "name": "p", "currency": "TRY", "row": {{row}}, "columns": {{columns}} }
        """;

    private static IReadOnlyList<string> Errors(string json) =>
        Assert.Throws<ProfileException>(() => ProfileLoader.Parse(json)).Errors;

    [Theory]
    [InlineData("""{ "pattern": "^(?<code>NW \\d{2}) (\\S+)$", "prices": { "1": "A" } }""", "row.prices: '1' is a numbered group")]
    [InlineData("""{ "pattern": "^(?<code>NW \\d{2}) (?<1>\\S+)$", "prices": { "1": "A" } }""", "row.prices: '1' is a numbered group")]
    [InlineData("""{ "pattern": "^(?<code>NW \\d{2}) (?<a>\\S+) (\\w+)$", "prices": { "a": "A" }, "attributes": { "2": "Color" } }""", "row.attributes: '2' is a numbered group")]
    public void Numbered_groups_cannot_be_mapped(string row, string message)
    {
        var error = Assert.Single(Errors(Profile(row)));

        Assert.StartsWith(message, error, StringComparison.Ordinal);
        Assert.Contains("(?<name>...)", error, StringComparison.Ordinal);
    }

    [Fact]
    public void An_anchor_may_have_a_name_made_of_digits()
    {
        // Anchors are not regex groups: a price column anchored as "1" is read like any other anchor.
        var profile = (PdfProfile)ProfileLoader.Parse(Profile(
            """{ "pattern": "^(?<code>NW \\d{2})\\b", "prices": { "1": "A" } }""",
            """[ { "name": "1", "minX": 300, "maxX": 400 } ]"""));

        Assert.Equal("A", profile.Row.Prices["1"]);
    }

    [Fact]
    public void Column_anchors_must_feed_a_field_or_a_mapped_group()
    {
        var errors = Errors(Profile(
            """{ "pattern": "^(?<code>NW \\d{2}) (?<desc>.+?) (?<a>\\S+)$", "prices": { "a": "A" } }""",
            """[ { "name": "dsc", "minX": 90, "maxX": 330 }, { "name": "a", "minX": 330, "maxX": 400 } ]"""));

        Assert.Equal(
            "columns: anchor 'dsc' is not used. Name an anchor after a field (code, name, desc, type, series) or a group mapped in row.prices or row.attributes.",
            Assert.Single(errors));
    }

    [Fact]
    public void Named_groups_in_the_row_pattern_must_be_used()
    {
        var errors = Errors(Profile("""{ "pattern": "^(?<code>NW \\d{2}) (?<dsc>.+?) (?<a>\\S+)$", "prices": { "a": "A" } }"""));

        Assert.Equal(
            "row.pattern: group 'dsc' is not used. Name it after a field (code, name, desc, type, series), map it in row.prices or row.attributes, or make it unnamed with (?:...).",
            Assert.Single(errors));
    }

    [Fact]
    public void Groups_used_by_back_references_and_every_field_group_are_accepted()
    {
        var profile = (PdfProfile)ProfileLoader.Parse(Profile(
            """
            { "pattern": "^(?<q>['\"])(?<code>NW \\d{2})\\k<q> (?<name>\\w+) (?<type>\\w+) (?<series>\\w+) (?<desc>\\w+) (?<fin>\\w+) (?<a>\\S+)$",
              "prices": { "a": "A" }, "attributes": { "fin": "Finish" } }
            """,
            """[ { "name": "code", "minX": 0, "maxX": 60 }, { "name": "fin", "minX": 300, "maxX": 330 } ]"""));

        Assert.Equal("Finish", profile.Row.Attributes["fin"]);
    }
}
