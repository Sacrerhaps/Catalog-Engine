using CatalogEngine.Profiles;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Profiles;

public class ProfileLoaderTests
{
    private const string MinimalTabular = """
        { "kind": "tabular", "name": "northwind", "currency": "usd",
          "columns": { "code": "PRODUCT CODE", "prices": { "List": "PRICE" } } }
        """;

    private const string MinimalPdf = """
        { "kind": "pdf", "name": "northwind-pdf", "currency": "TRY",
          "row": { "pattern": "^(?<code>NW \\d+)\\s+(?<a>[\\d.,]+)$", "prices": { "a": "A" } } }
        """;

    [Fact]
    public void Loads_a_tabular_profile_with_defaults()
    {
        var profile = Assert.IsType<TabularProfile>(ProfileLoader.Parse(MinimalTabular));
        Assert.Equal("tabular", profile.Kind);
        Assert.Equal(1, profile.Version);
        Assert.Equal(1, profile.HeaderRow);
        Assert.Null(profile.Sheet);
        Assert.Equal(DecimalStyle.Auto, profile.DecimalStyle);
        Assert.Equal("PRODUCT CODE", profile.Columns.Code);
        Assert.Equal("PRICE", profile.Columns.Prices["List"]);
        Assert.Empty(profile.Skip);
    }

    [Theory]
    [InlineData("\"Price List\"", "Price List", null)]
    [InlineData("2", null, 2)]
    public void Sheets_are_selected_by_name_or_index(string json, string? name, int? index)
    {
        var profile = (TabularProfile)ProfileLoader.Parse(MinimalTabular.Replace("\"columns\"", $"\"sheet\": {json}, \"columns\"", StringComparison.Ordinal));
        Assert.Equal(name, profile.Sheet!.Value.Name);
        Assert.Equal(index, profile.Sheet!.Value.Index);
        Assert.Contains($"\"sheet\": {json}", ProfileLoader.Serialize(profile), StringComparison.Ordinal);
    }

    [Fact]
    public void Loads_a_pdf_profile_and_its_page_range()
    {
        var profile = Assert.IsType<PdfProfile>(ProfileLoader.Parse(MinimalPdf));
        Assert.Equal(2.0, profile.LineMergeTolerance);
        Assert.Same(PageRange.All, profile.GetPageRange());
        Assert.Equal("series", profile.SectionField);
        Assert.Empty(profile.Columns);
    }

    [Fact]
    public void Syntax_is_lenient_comments_trailing_commas_property_case_and_kind_position()
    {
        var json = """
            {
              // the discriminator does not have to come first
              "Name": "northwind",
              "CURRENCY": "USD",
              "decimalStyle": "DecimalComma",
              "columns": { "code": "CODE", "prices": { "List": "PRICE", }, },
              "kind": "tabular",
            }
            """;
        var profile = ProfileLoader.Parse(json);
        Assert.Equal(DecimalStyle.DecimalComma, profile.DecimalStyle);
    }

    [Fact]
    public void Unknown_properties_are_errors()
    {
        var error = Assert.Throws<ProfileException>(() => ProfileLoader.Parse(MinimalTabular.Replace("\"columns\"", "\"headerRows\": 3, \"columns\"", StringComparison.Ordinal), "typo.json"));
        Assert.Equal("typo.json", error.Origin);
        Assert.Contains("headerRows", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "name": "x", "currency": "USD" }""", "kind")]
    [InlineData("""{ "kind": "word", "name": "x", "currency": "USD" }""", "kind")]
    [InlineData("""{ "kind": "tabular", "name": "x", "currency": "USD" }""", "columns")]
    [InlineData("null", "empty")]
    [InlineData("{ not json", "")]
    public void Structural_errors_are_explained(string json, string expected)
    {
        var error = Assert.Throws<ProfileException>(() => ProfileLoader.Parse(json));
        Assert.NotEmpty(error.Errors);
        Assert.Contains(expected, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Every_semantic_error_is_reported_at_once()
    {
        var json = """
            { "kind": "tabular", "version": 7, "name": " ", "currency": "dollars", "culture": "xx-NOPE-zz",
              "headerRow": 0, "sheet": 0, "delimiter": ";;", "encoding": "no-such-encoding",
              "skip": ["("], "defaults": { "price:List": "1" },
              "transforms": { "colour": ["shout"] },
              "columns": { "code": " ", "prices": {}, "attributes": { "Color": " " } } }
            """;
        var error = Assert.Throws<ProfileException>(() => ProfileLoader.Parse(json));

        string[] expected =
        [
            "version 7", "name is required", "three-letter", "culture", "headerRow", "sheet index", "delimiter",
            "encoding", "skip: invalid regular expression", "defaults: 'price:List'", "transforms: 'colour'",
            "transforms: 'shout'", "columns.code", "columns.prices", "columns: 'Color'",
        ];
        Assert.All(expected, e => Assert.Contains(error.Errors, actual => actual.Contains(e, StringComparison.Ordinal)));
    }

    [Fact]
    public void Pdf_rules_are_validated()
    {
        var json = """
            { "kind": "pdf", "name": "p", "currency": "TRY", "pages": "7-5", "lineMergeTolerance": 0, "columnGap": -1,
              "row": { "pattern": "^(?<sku>\\S+) (?<a>\\S+)$", "prices": { "missing": "A" }, "attributes": { "nope": "X" } },
              "columns": [ { "name": "desc", "minX": 50, "maxX": 10 }, { "name": "desc", "minX": 1, "maxX": 2 } ],
              "section": { "pattern": "[", "field": "price:A", "minFontSize": 12, "maxFontSize": 10 },
              "block": { "pattern": "^Fabric$" },
              "ignore": [ "(" ] }
            """;
        var error = Assert.Throws<ProfileException>(() => ProfileLoader.Parse(json));

        string[] expected =
        [
            "pages '7-5'", "lineMergeTolerance", "columnGap", "minX < maxX", "unique", "named group 'code'",
            "group 'missing'", "group 'nope'", "section.pattern", "section.field", "minFontSize", "block.field is required",
            "ignore: invalid",
        ];
        Assert.All(expected, e => Assert.Contains(error.Errors, actual => actual.Contains(e, StringComparison.Ordinal)));
    }

    [Fact]
    public void Pdf_rows_need_prices_and_may_take_groups_from_column_anchors()
    {
        var noPrices = MinimalPdf.Replace("\"prices\": { \"a\": \"A\" }", "\"prices\": {}", StringComparison.Ordinal);
        Assert.Contains("at least one group", Assert.Throws<ProfileException>(() => ProfileLoader.Parse(noPrices)).Message, StringComparison.Ordinal);

        var anchored = """
            { "kind": "pdf", "name": "p", "currency": "TRY",
              "row": { "pattern": "^NW \\d+ .*$", "prices": { "price": "List" } },
              "columns": [ { "name": "code", "minX": 0, "maxX": 80 }, { "name": "price", "minX": 400, "maxX": 480 } ] }
            """;
        var profile = (PdfProfile)ProfileLoader.Parse(anchored);
        Assert.True(profile.Columns[0].Contains(0));
        Assert.False(profile.Columns[0].Contains(80));
    }

    [Fact]
    public void Load_reads_files_and_reports_missing_ones()
    {
        using var temp = new TempDirectory();
        var path = temp.File("p.json");
        File.WriteAllText(path, MinimalPdf);
        Assert.Equal("northwind-pdf", ProfileLoader.Load(path).Name);
        Assert.Throws<CatalogEngineException>(() => ProfileLoader.Load(temp.File("missing.json")));
    }

    [Theory]
    [InlineData("tabular.example.json", typeof(TabularProfile))]
    [InlineData("pdf.example.json", typeof(PdfProfile))]
    public void Documented_examples_are_valid(string file, Type type) =>
        Assert.IsType(type, ProfileLoader.Load(RepoPaths.Combine("docs", "profiles", file)));

    [Fact]
    public void The_sample_profile_is_valid()
    {
        var profile = (TabularProfile)ProfileLoader.Load(RepoPaths.Combine("samples", "profiles", "northwind-csv.json"));
        Assert.Equal(";", profile.Delimiter);
        Assert.Equal("Northwind Seating", profile.Defaults["attr:Brand"]);
    }

    [Fact]
    public void Legacy_code_page_encodings_are_available()
    {
        var profile = (TabularProfile)ProfileLoader.Parse(MinimalTabular.Replace("\"columns\"", "\"encoding\": \"windows-1254\", \"columns\"", StringComparison.Ordinal));
        Assert.Equal(1254, profile.GetEncoding().CodePage);
        Assert.Equal(65001, ((TabularProfile)ProfileLoader.Parse(MinimalTabular)).GetEncoding().CodePage);
    }
}
