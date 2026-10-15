using CatalogEngine.Profiles;
using CatalogEngine.Readers.Pdf;

namespace CatalogEngine.Tests.Readers.Pdf;

/// <summary>
/// The line and regex layer, on hand-made lines. Turkish text is covered here independently of any font, in addition
/// to the end-to-end test with an embedded font.
/// </summary>
public class PdfLineInterpreterTests
{
    internal const string TurkishProfile = """
        {
          "kind": "pdf", "name": "northwind-tr", "currency": "TRY", "culture": "tr-TR",
          "section": { "pattern": "^(?<value>[A-ZÇĞİÖŞÜ ]+) SERİSİ$", "minFontSize": 14 },
          "block": { "pattern": "^(?i:kumaş|deri)\\b.*$", "field": "attr:Material" },
          "row": {
            "pattern": "^(?<code>NW[- ]?\\d{2})\\s+(?<desc>.+?)\\s+(?<a>₺[\\d.,]+)\\s+(?<b>₺[\\d.,]+|-)$",
            "prices": { "a": "A", "b": "B" }
          },
          "ignore": [ "^Fiyatlarımıza KDV dahil değildir" ],
          "transforms": { "series": [ "uppercase" ] },
          "defaults": { "attr:Brand": "Northwind Seating" }
        }
        """;

    private static PdfLineInterpreter Interpreter(string json) =>
        new((PdfProfile)ProfileLoader.Parse(json), "northwind-2026.pdf");

    private static PdfLineOutcome[] Run(PdfLineInterpreter interpreter, params PdfLine[] lines) =>
        lines.Select(interpreter.Interpret).ToArray();

    [Fact]
    public void Turkish_headers_and_rows_are_matched_and_carried()
    {
        var outcomes = Run(
            Interpreter(TurkishProfile),
            Words.Line("ŞEZLONG SERİSİ", size: 16),
            Words.Line("Kumaş döşeme"),
            Words.Line("NW 01 Çalışma koltuğu ₺22.001 ₺23.500,50", number: 3),
            Words.Line("NW-02 Yönetici koltuğu, ığüşöç ₺1.250 -", number: 4),
            Words.Line("Fiyatlarımıza KDV dahil değildir."));

        Assert.Equal(
            [PdfLineRole.Section, PdfLineRole.Block, PdfLineRole.Item, PdfLineRole.Item, PdfLineRole.Ignored],
            outcomes.Select(o => o.Role));
        Assert.Equal("ŞEZLONG", outcomes[0].Fields["series"]);
        Assert.Equal("Kumaş döşeme", outcomes[1].Fields["attr:Material"]);

        var first = outcomes[2].Item!;
        Assert.Equal("NW 01", first.Key);
        Assert.Equal("Çalışma koltuğu", first.Name);
        Assert.Equal("ŞEZLONG", first.Series);
        Assert.Equal(22001m, first.Prices["A"]);
        Assert.Equal(23500.50m, first.Prices["B"]);
        Assert.Equal("TRY", first.Currency);
        Assert.Equal("Kumaş döşeme", first.Attributes["Material"]);
        Assert.Equal("Northwind Seating", first.Attributes["Brand"]);
        Assert.Equal(new SourceRef("northwind-2026.pdf", 1, 3, "NW 01 Çalışma koltuğu ₺22.001 ₺23.500,50"), first.Source);

        var second = outcomes[3].Item!;
        Assert.Equal(("NW-02", "NW 02"), (second.Code, second.Key));
        Assert.Equal("Yönetici koltuğu, ığüşöç", second.Name);
        Assert.Equal(1250m, Assert.Single(second.Prices).Value);
    }

    [Fact]
    public void Turkish_culture_transforms_upper_case_dotted_i_and_keys_fold_it()
    {
        var interpreter = Interpreter("""
            { "kind": "pdf", "name": "p", "currency": "TRY", "culture": "tr-TR",
              "row": { "pattern": "^(?<code>\\S+ \\d{2}) (?<desc>.+?) (?<a>[\\d.]+)$", "prices": { "a": "List" } },
              "transforms": { "name": [ "uppercase" ], "code": [ "uppercase" ] } }
            """);

        var item = interpreter.Interpret(Words.Line("iş 01 iskemle ılık 1.250")).Item!;

        Assert.Equal("İSKEMLE ILIK", item.Name);
        Assert.Equal("İŞ 01", item.Code);
        Assert.Equal("IS 01", item.Key);
        Assert.Equal(1250m, item.Prices["List"]);
    }

    [Fact]
    public void Header_rules_respect_font_size_and_sections_reset_blocks()
    {
        var interpreter = Interpreter(TurkishProfile);

        var outcomes = Run(
            interpreter,
            Words.Line("ŞEZLONG SERİSİ", size: 16),
            Words.Line("Deri kaplama"),
            Words.Line("NW 01 Koltuk ₺22.001 ₺23.500"),
            Words.Line("TABURE SERİSİ", size: 9),   // body text that only looks like a heading
            Words.Line("NW 02 Koltuk ₺22.001 ₺23.500"),
            Words.Line("TABURE SERİSİ", size: 13.97),  // 14pt after matrix arithmetic
            Words.Line("NW 03 Tabure ₺9.800 ₺10.400"));

        Assert.Equal(PdfLineRole.Text, outcomes[3].Role);
        Assert.Equal(PdfLineRole.Section, outcomes[5].Role);
        Assert.Equal(("ŞEZLONG", "Deri kaplama"), (outcomes[2].Item!.Series, outcomes[2].Item!.Attributes["Material"]));
        Assert.Equal(("ŞEZLONG", "Deri kaplama"), (outcomes[4].Item!.Series, outcomes[4].Item!.Attributes["Material"]));
        Assert.Equal("TABURE", outcomes[6].Item!.Series);
        Assert.False(outcomes[6].Item!.Attributes.ContainsKey("Material"));
    }

    [Fact]
    public void Row_groups_win_over_carried_headers_which_win_over_defaults()
    {
        var interpreter = Interpreter("""
            { "kind": "pdf", "name": "p", "currency": "USD",
              "section": { "pattern": "^Series (?<value>\\w+)$" },
              "block": { "pattern": "^Finish: (?<value>.+)$", "field": "attr:Finish" },
              "row": { "pattern": "^(?<code>NW \\d+) (?<name>\\w+)(?: \\[(?<series>\\w+)\\])?(?: (?<finish>oak|ash))? (?<p>\\$[\\d,.]+)$",
                       "prices": { "p": "List" }, "attributes": { "finish": "Finish" } },
              "defaults": { "series": "Unsorted", "attr:Finish": "Raw", "attr:Brand": "Northwind" } }
            """);

        var outcomes = Run(
            interpreter,
            Words.Line("NW 01 Stool $90"),
            Words.Line("Series Aria"),
            Words.Line("NW 02 Chair $310"),
            Words.Line("Finish: Black ash"),
            Words.Line("NW 03 Chair $320"),
            Words.Line("NW 04 Chair [Cove] oak $1,250.00"));

        Assert.Equal(("Unsorted", "Raw"), (outcomes[0].Item!.Series, outcomes[0].Item!.Attributes["Finish"]));
        Assert.Equal(("Aria", "Raw"), (outcomes[2].Item!.Series, outcomes[2].Item!.Attributes["Finish"]));
        Assert.Equal(("Aria", "Black ash"), (outcomes[4].Item!.Series, outcomes[4].Item!.Attributes["Finish"]));
        Assert.Equal(("Cove", "oak"), (outcomes[5].Item!.Series, outcomes[5].Item!.Attributes["Finish"]));
        Assert.Equal(1250m, outcomes[5].Item!.Prices["List"]);
        Assert.All(outcomes.Where(o => o.Item is not null), o => Assert.Equal("Northwind", o.Item!.Attributes["Brand"]));
    }

    private const string LooseRows = """
        { "kind": "pdf", "name": "p", "currency": "TRY",
          "row": { "pattern": "^(?<code>NW \\d{2})(?: (?<desc>.+?))?(?: (?<a>[\\d.,]+))?$", "prices": { "a": "List" } },
          "skip": [ "^NW 99$" ] }
        """;

    [Fact]
    public void Captions_that_repeat_a_code_without_a_price_are_not_items()
    {
        var outcomes = Run(Interpreter(LooseRows), Words.Line("NW 01"), Words.Line("NW 01 Aria task chair"), Words.Line("NW 01 Aria task chair 22.001"));

        Assert.Equal([PdfLineRole.NoPrice, PdfLineRole.NoPrice, PdfLineRole.Item], outcomes.Select(o => o.Role));
        Assert.All(outcomes.Take(2), o => Assert.Equal(ProblemCodes.NoPrices, Assert.Single(o.Problems).Code));
        Assert.All(outcomes.Take(2), o => Assert.Equal(ProblemSeverity.Info, o.Problems[0].Severity));
        Assert.Equal(22001m, outcomes[2].Item!.Prices["List"]);
    }

    [Theory]
    [InlineData("NW 99 Discontinued 1.000")]
    [InlineData("NW 99 Subtotal 1.2.3,4,5")]  // skipped before its price is looked at
    [InlineData("NW 99")]
    public void Skip_rules_apply_to_the_raw_code(string text)
    {
        var outcome = Interpreter(LooseRows).Interpret(Words.Line(text));

        Assert.Equal(PdfLineRole.Skipped, outcome.Role);
        var info = Assert.Single(outcome.Problems);
        Assert.Equal((ProblemCodes.Skipped, ProblemSeverity.Info), (info.Code, info.Severity));
        Assert.Null(outcome.Item);
    }

    [Theory]
    [InlineData("NW 01 Aria 22.0011,00", ProblemCodes.InvalidPrice)]
    [InlineData("NW 01 Aria 1.2.3,4,5", ProblemCodes.InvalidPrice)]
    public void Unparsable_prices_reject_the_row(string text, string code)
    {
        var outcome = Interpreter(LooseRows).Interpret(Words.Line(text));

        Assert.Equal(PdfLineRole.Rejected, outcome.Role);
        Assert.Null(outcome.Item);
        var problem = Assert.Single(outcome.Problems);
        Assert.Equal((code, ProblemSeverity.Error), (problem.Code, problem.Severity));
        Assert.Equal(text, problem.Source!.RawText);
    }

    [Fact]
    public void Prices_in_another_currency_reject_the_row()
    {
        var interpreter = Interpreter("""
            { "kind": "pdf", "name": "p", "currency": "TRY",
              "row": { "pattern": "^(?<code>NW \\d{2}) (?<a>\\S+)$", "prices": { "a": "List" } } }
            """);

        var outcome = interpreter.Interpret(Words.Line("NW 01 $310"));

        Assert.Equal(PdfLineRole.Rejected, outcome.Role);
        Assert.Equal(ProblemCodes.CurrencyMismatch, Assert.Single(outcome.Problems).Code);
        Assert.Equal(PdfLineRole.Item, interpreter.Interpret(Words.Line("NW 01 ₺310")).Role);
        Assert.Equal(PdfLineRole.Item, interpreter.Interpret(Words.Line("NW 01 310TL")).Role);
    }

    [Fact]
    public void Two_groups_feeding_one_price_point_must_agree()
    {
        var interpreter = Interpreter("""
            { "kind": "pdf", "name": "p", "currency": "USD",
              "row": { "pattern": "^(?<code>NW \\d{2}) (?<x>\\d+)(?: (?<y>\\d+))?$", "prices": { "x": "List", "y": "List" } } }
            """);

        Assert.Equal(310m, interpreter.Interpret(Words.Line("NW 01 310")).Item!.Prices["List"]);
        Assert.Equal(310m, interpreter.Interpret(Words.Line("NW 01 310 310")).Item!.Prices["List"]);
        Assert.Equal(ProblemCodes.InvalidPrice, Assert.Single(interpreter.Interpret(Words.Line("NW 01 310 320")).Problems).Code);
    }

    [Fact]
    public void Column_anchors_replace_groups_with_the_words_in_their_x_range()
    {
        // The A price cell is empty. Alone, the pattern shifts the last number of the description into column A.
        const string profile = """
            { "kind": "pdf", "name": "p", "currency": "TRY",
              "row": { "pattern": "^(?<code>NW \\d{2}) (?<desc>.+?) (?<a>[\\d.]+) (?<b>[\\d.]+)$", "prices": { "a": "A", "b": "B" } }
              ANCHORS }
            """;
        var words = Words.Layout("NW 05 Desk 160 80", 40).Concat(Words.Layout("1.390", 370)).ToList();
        var line = PdfLineBuilder.Build(1, words).Single();

        var regexOnly = Interpreter(profile.Replace("ANCHORS", string.Empty, StringComparison.Ordinal)).Interpret(line).Item!;
        Assert.Equal((80m, 1390m), (regexOnly.Prices["A"], regexOnly.Prices["B"]));

        var anchored = Interpreter(profile.Replace(
            "ANCHORS",
            """, "columns": [ { "name": "desc", "minX": 70, "maxX": 300 }, { "name": "a", "minX": 300, "maxX": 360 }, { "name": "b", "minX": 360, "maxX": 420 } ]""",
            StringComparison.Ordinal)).Interpret(line).Item!;
        Assert.Equal("Desk 160 80", anchored.Name);
        Assert.Equal(1390m, Assert.Single(anchored.Prices).Value);
        Assert.Equal("B", anchored.Prices.Keys.Single());
    }

    [Fact]
    public void A_priced_row_without_a_code_is_an_error()
    {
        var interpreter = Interpreter("""
            { "kind": "pdf", "name": "p", "currency": "TRY",
              "row": { "pattern": "^.*\\d$", "prices": { "p": "List" } },
              "columns": [ { "name": "code", "minX": 0, "maxX": 60 }, { "name": "p", "minX": 300, "maxX": 400 } ] }
            """);
        var words = Words.Layout("Chair", 100).Concat(Words.Layout("310", 320)).ToList();

        var outcome = interpreter.Interpret(PdfLineBuilder.Build(1, words).Single());

        Assert.Equal(PdfLineRole.Rejected, outcome.Role);
        Assert.Equal(ProblemCodes.MissingCode, Assert.Single(outcome.Problems).Code);
    }

    [Fact]
    public void Lines_matching_no_rule_are_text()
    {
        var outcome = Interpreter(LooseRows).Interpret(Words.Line("Code Description Price"));

        Assert.Equal(PdfLineRole.Text, outcome.Role);
        Assert.Empty(outcome.Problems);
        Assert.Empty(outcome.Fields);
    }

    [Fact]
    public void A_pattern_that_backtracks_too_long_is_a_profile_error()
    {
        var interpreter = Interpreter("""
            { "kind": "pdf", "name": "slow", "currency": "TRY",
              "row": { "pattern": "^(?<code>(x+x+)+)y$", "prices": { "code": "List" } } }
            """);
        var line = Words.Line(new string('x', 40));

        var error = Assert.Throws<ProfileException>(() => interpreter.Interpret(line));

        Assert.Contains("row.pattern took longer", error.Message, StringComparison.Ordinal);
    }
}
