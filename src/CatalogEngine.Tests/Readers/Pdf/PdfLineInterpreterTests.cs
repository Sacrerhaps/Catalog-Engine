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

    /// <summary>Three grade columns, an empty grade printed as "-"; prices are required, so captions do not match.</summary>
    private const string GradeRows = """
        { "kind": "pdf", "name": "p", "currency": "TRY", "decimalStyle": "decimalComma",
          "row": { "pattern": "^(?<code>NW \\d{2}) (?<desc>.+?) (?<a>[\\d.]+,\\d{2}|-) (?<b>[\\d.]+,\\d{2}|-) (?<c>[\\d.]+,\\d{2}|-)$",
                   "prices": { "a": "A", "b": "B", "c": "C" } } }
        """;

    [Fact]
    public void A_row_with_a_code_but_no_price_is_an_item_without_prices_and_a_warning()
    {
        // Dropping a price-on-request row would make the diff report the product as removed, and apply delete it.
        var outcomes = Run(Interpreter(GradeRows), Words.Line("NW 05 Lumen - - -", number: 4), Words.Line("NW 06 Lumen 1.250,00 - -"));

        Assert.Equal([PdfLineRole.NoPrice, PdfLineRole.Item], outcomes.Select(o => o.Role));
        var lumen = outcomes[0].Item!;
        Assert.Equal(("NW 05", "Lumen", "TRY"), (lumen.Key, lumen.Name, lumen.Currency));
        Assert.Empty(lumen.Prices);
        Assert.Equal(new SourceRef("northwind-2026.pdf", 1, 4, "NW 05 Lumen - - -"), lumen.Source);

        var warning = Assert.Single(outcomes[0].Problems);
        Assert.Equal((ProblemSeverity.Warning, ProblemCodes.NoPrices, "NW 05"), (warning.Severity, warning.Code, warning.Key));
        Assert.Equal(lumen.Source, warning.Source);
        Assert.Equal("NW 05", outcomes[0].Fields["code"]);
        Assert.Equal(1250m, Assert.Single(outcomes[1].Item!.Prices).Value);
    }

    [Fact]
    public void A_loose_pattern_turns_a_caption_into_a_price_less_item_rather_than_hiding_it()
    {
        var outcomes = Run(Interpreter(LooseRows), Words.Line("NW 01"), Words.Line("NW 01 Aria task chair"), Words.Line("NW 01 Aria task chair 22.001"));

        Assert.Equal([PdfLineRole.NoPrice, PdfLineRole.NoPrice, PdfLineRole.Item], outcomes.Select(o => o.Role));
        Assert.All(outcomes.Take(2), o => Assert.Empty(o.Item!.Prices));
        Assert.All(outcomes.Take(2), o => Assert.Equal((ProblemCodes.NoPrices, ProblemSeverity.Warning), (Assert.Single(o.Problems).Code, o.Problems[0].Severity)));
        Assert.Equal(22001m, outcomes[2].Item!.Prices["List"]);
    }

    [Fact]
    public void Errors_on_a_rejected_row_carry_its_key()
    {
        var interpreter = Interpreter("""
            { "kind": "pdf", "name": "p", "currency": "TRY",
              "row": { "pattern": "^(?<code>NW \\d{2}) (?<desc>\\w+) (?<a>\\S+) (?<b>\\S+)$", "prices": { "a": "A", "b": "B" } } }
            """);

        var badAmount = interpreter.Interpret(Words.Line("NW 07 Lumen 1.25.00,00 -"));
        var otherCurrency = interpreter.Interpret(Words.Line("NW 08 Lumen 1.250,00 €1.300,00"));

        Assert.Equal(PdfLineRole.Rejected, badAmount.Role);
        Assert.Equal((ProblemCodes.InvalidPrice, "NW 07"), (Assert.Single(badAmount.Problems).Code, badAmount.Problems[0].Key));
        Assert.Equal(PdfLineRole.Rejected, otherCurrency.Role);
        Assert.Equal((ProblemCodes.CurrencyMismatch, "NW 08"), (Assert.Single(otherCurrency.Problems).Code, otherCurrency.Problems[0].Key));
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
        PdfLineOutcome Interpret(string price) =>
            interpreter.Interpret(PdfLineBuilder.Build(1, Words.Layout("Chair 9", 100).Concat(Words.Layout(price, 320))).Single());

        // A price without a code is an error whether or not the price itself is readable.
        foreach (var priced in new[] { Interpret("310"), Interpret("3,1,0") })
        {
            Assert.Equal(PdfLineRole.Rejected, priced.Role);
            var error = Assert.Single(priced.Problems);
            Assert.Equal((ProblemCodes.MissingCode, ProblemSeverity.Error), (error.Code, error.Severity));
            Assert.Null(priced.Item);
        }

        // Matching row.pattern with neither a code nor a price is still worth a look: usually a misplaced anchor.
        var empty = interpreter.Interpret(PdfLineBuilder.Build(1, Words.Layout("Chair 9", 100)).Single());
        Assert.Equal(PdfLineRole.Rejected, empty.Role);
        Assert.Equal((ProblemCodes.MissingCode, ProblemSeverity.Warning), (Assert.Single(empty.Problems).Code, empty.Problems[0].Severity));
        Assert.Null(empty.Item);
    }

    /// <summary>Two price tables side by side whose baselines differ by 0.8pt, so they rebuild as one line.</summary>
    private static PdfLine SideBySide(string left, string right) =>
        PdfLineBuilder.Build(1, Words.Layout(left, 40, 700).Concat(Words.Layout(right, 320, 700.8))).Single() with { Number = 7 };

    [Fact]
    public void A_line_holding_two_rows_is_an_error_for_both_codes_and_no_item()
    {
        var line = SideBySide("NW 01 Aria 1.250,00 1.300,00 -", "NW 51 Fjord 2.100,00 2.200,00 2.300,00");
        Assert.Equal("NW 01 Aria 1.250,00 1.300,00 - NW 51 Fjord 2.100,00 2.200,00 2.300,00", line.Text);

        // Alone, the lazy description swallows the left row's prices and the right row's code and name.
        var outcome = Interpreter(GradeRows).Interpret(line);

        Assert.Equal(PdfLineRole.Rejected, outcome.Role);
        Assert.Null(outcome.Item);
        Assert.Equal(["NW 01", "NW 51"], outcome.Problems.Select(p => p.Key));
        Assert.All(outcome.Problems, p => Assert.Equal((PdfProblemCodes.MultipleRowsInLine, ProblemSeverity.Error), (p.Code, p.Severity)));
        Assert.All(outcome.Problems, p => Assert.Equal(new SourceRef("northwind-2026.pdf", 1, 7, line.Text), p.Source));
        Assert.Contains("'NW 01' and 'NW 51'", outcome.Problems[0].Message, StringComparison.Ordinal);
        Assert.Contains("regions", outcome.Problems[0].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("^(?<code>NW \\\\d{2}) (?<a>[\\\\d.]+,\\\\d{2})", "NW 01 1.250,00 NW 02 1.300,00")]  // the pattern matches again after the first match
    [InlineData("^(?<code>NW \\\\d{2}) (?<a>[\\\\d.]+,\\\\d{2})", "NW 01 1.250,00 see NW 02")]      // a code-shaped word in the rest of the line
    [InlineData("(?<code>NW \\\\d{2}) (?<a>[\\\\d.]+,\\\\d{2})$", "NW 02 Fjord NW 01 1.250,00")]      // ... or before an unanchored match
    [InlineData("^(?<code>NW \\\\d{2}) (?<name>.+) (?<a>[\\\\d.]+,\\\\d{2})$", "NW 01 Aria, sold with NW 02. 1.250,00")]
    [InlineData("^(?<code>NW \\\\d{2}) (?<a>[\\\\d.]+,\\\\d{2}) (?<type>.+)$", "NW 01 1.250,00 stool (NW 02)")]
    [InlineData("(?i)^(?<code>nw \\\\d{2}) (?<desc>.+?) (?<a>[\\\\d.]+,\\\\d{2})$", "NW 01 Aria NW 02 1.250,00")]  // leading options apply to the code shape
    public void A_second_code_anywhere_outside_the_code_group_rejects_the_row(string pattern, string text)
    {
        var interpreter = Interpreter($$"""
            { "kind": "pdf", "name": "p", "currency": "TRY", "decimalStyle": "decimalComma",
              "row": { "pattern": "{{pattern}}", "prices": { "a": "List" } } }
            """);

        var outcome = interpreter.Interpret(Words.Line(text));

        Assert.Equal(PdfLineRole.Rejected, outcome.Role);
        Assert.Null(outcome.Item);
        Assert.Equal(["NW 01", "NW 02"], outcome.Problems.Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.All(outcome.Problems, p => Assert.Equal(PdfProblemCodes.MultipleRowsInLine, p.Code));
    }

    [Fact]
    public void A_row_taken_from_anchors_rejects_a_line_where_the_row_pattern_matches_again()
    {
        // Anchors cover only the left table; without the check the right-hand row would vanish without a trace.
        var interpreter = Interpreter("""
            { "kind": "pdf", "name": "p", "currency": "TRY", "decimalStyle": "decimalComma",
              "row": { "pattern": "^NW \\d{2}\\b", "prices": { "a": "A" } },
              "columns": [ { "name": "code", "minX": 0, "maxX": 80 }, { "name": "desc", "minX": 80, "maxX": 200 }, { "name": "a", "minX": 200, "maxX": 300 } ] }
            """);
        var single = PdfLineBuilder.Build(1, Words.Layout("NW 01", 40).Concat(Words.Layout("Aria", 100)).Concat(Words.Layout("1.250,00", 220))).Single();
        var twoRows = PdfLineBuilder.Build(1, single.Words.Concat(Words.Layout("NW 51 Fjord 2.100,00", 320))).Single();

        Assert.Equal(PdfLineRole.Item, interpreter.Interpret(single).Role);
        var outcome = interpreter.Interpret(twoRows);
        Assert.Equal(PdfLineRole.Rejected, outcome.Role);
        Assert.Equal(PdfProblemCodes.MultipleRowsInLine, Assert.Single(outcome.Problems, p => p.Key == "NW 01").Code);
        Assert.Contains("NW 51", outcome.Problems[0].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("NW 01 Aria 1.250,00 1.300,00 -", "Armrest kit 120,00 130,00 140,00", null)]        // the second row has no code
    [InlineData("NW 01 Aria 1.250,00 1.300,00 -", "NW-51 Fjord 2.100,00 2.200,00 2.300,00", null)]  // its code does not fit the code group
    [InlineData("NW 01 Aria 1.250,00 1.300,00 -", "120,00 130,00 140,00", null)]                     // prices only
    [InlineData("NW 05 Lumen - - -", "Armrest kit 120,00 130,00 140,00", null)]                       // the first row is price on request
    [InlineData("NW 01 Aria 1.250,00 1.300,00 -", "NW 51 Fjord 2.100,00 2.200,00 2.300,00", "NW 51")]
    public void A_complete_row_inside_a_text_field_rejects_the_line_whatever_follows_it(string left, string right, string? secondKey)
    {
        // Without the check, the description swallows the left row's prices and the left code gets the right prices.
        var line = SideBySide(left, right);

        var outcome = Interpreter(GradeRows).Interpret(line);

        Assert.Equal(PdfLineRole.Rejected, outcome.Role);
        Assert.Null(outcome.Item);
        Assert.All(outcome.Problems, p => Assert.Equal((PdfProblemCodes.MultipleRowsInLine, ProblemSeverity.Error), (p.Code, p.Severity)));
        Assert.Equal([left[..5], secondKey], outcome.Problems.Select(p => p.Key));
        Assert.Contains(secondKey ?? right, outcome.Problems[0].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(GradeRows, "NW 01 Desk 1600 mm 1.250,00 1.300,00 1.400,00", "Desk 1600 mm")]
    [InlineData(GradeRows, "NW 01 Desk 160 80 1.250,00 1.300,00 1.400,00", "Desk 160 80")]
    [InlineData(LooseRows, "NW 01 Desk 1600 mm 1.250", "Desk 1600 mm")]
    [InlineData(TrailingType, "NW 01 1.250,00 stool, oak 45 cm", null)]
    public void Numbers_in_a_name_that_do_not_complete_a_row_are_part_of_the_name(string profile, string text, string? name)
    {
        var outcome = Interpreter(profile).Interpret(Words.Line(text));

        Assert.Equal(PdfLineRole.Item, outcome.Role);
        Assert.Empty(outcome.Problems);
        Assert.Equal(name, outcome.Item!.Name);
    }

    private const string TrailingType = """
        { "kind": "pdf", "name": "p", "currency": "TRY", "decimalStyle": "decimalComma",
          "row": { "pattern": "^(?<code>NW \\d{2}) (?<a>[\\d.]+,\\d{2}) (?<type>.+)$", "prices": { "a": "List" } } }
        """;

    [Theory]
    [InlineData("^(?<code>NW \\\\d{2}) .*$", """{ "name": "desc", "minX": 90, "maxX": 140 }""", "NW 51")]
    [InlineData("^NW \\\\d{2}\\\\b.*$", """{ "name": "code", "minX": 0, "maxX": 90 }, { "name": "desc", "minX": 90, "maxX": 140 }""", null)]
    public void A_row_in_text_that_no_field_reads_rejects_the_line(string pattern, string textAnchors, string? secondKey)
    {
        // The anchors cover the left table only; the pattern's ".*" consumes the right-hand row without reading it.
        var interpreter = Interpreter($$"""
            { "kind": "pdf", "name": "p", "currency": "TRY", "decimalStyle": "decimalComma",
              "row": { "pattern": "{{pattern}}", "prices": { "a": "A", "b": "B", "c": "C" } },
              "columns": [ {{textAnchors}}, { "name": "a", "minX": 140, "maxX": 190 }, { "name": "b", "minX": 190, "maxX": 240 }, { "name": "c", "minX": 240, "maxX": 300 } ] }
            """);
        var left = Words.Layout("NW 01", 40).Concat(Words.Layout("Aria", 100)).Concat(Words.Layout("1.250,00", 145))
            .Concat(Words.Layout("1.300,00", 195)).Concat(Words.Layout("-", 260)).ToList();
        var right = Words.Layout("NW 51", 320, 700.8).Concat(Words.Layout("Fjord", 360, 700.8)).Concat(Words.Layout("2.100,00 2.200,00 2.300,00", 400, 700.8));

        var single = interpreter.Interpret(PdfLineBuilder.Build(1, left).Single());
        var twoRows = interpreter.Interpret(PdfLineBuilder.Build(1, left.Concat(right)).Single());

        Assert.Equal(PdfLineRole.Item, single.Role);
        Assert.Equal((1250m, 1300m), (single.Item!.Prices["A"], single.Item.Prices["B"]));
        Assert.Equal(PdfLineRole.Rejected, twoRows.Role);
        Assert.Null(twoRows.Item);
        Assert.Equal(["NW 01", secondKey], twoRows.Problems.Select(p => p.Key));
        Assert.All(twoRows.Problems, p => Assert.Equal(PdfProblemCodes.MultipleRowsInLine, p.Code));
        Assert.Contains("'NW 51", twoRows.Problems[0].Message, StringComparison.Ordinal);
    }

    private const string NumericCodes = """
        { "kind": "pdf", "name": "p", "currency": "TRY", "decimalStyle": "decimalComma",
          "row": { "pattern": "^(?<code>\\d{4}) (?<desc>.+?) (?<price>[\\d.]+,\\d{2})$", "prices": { "price": "List" } ALLOW } }
        """;

    [Fact]
    public void A_profile_can_allow_codes_in_names_without_letting_two_rows_through()
    {
        var strict = Interpreter(NumericCodes.Replace("ALLOW", string.Empty, StringComparison.Ordinal));
        var allowing = Interpreter(NumericCodes.Replace("ALLOW", """, "allowCodesInText": true""", StringComparison.Ordinal));
        var desk = Words.Line("1001 Desk 1600 mm 1.250,00");

        // A dimension shaped like a code rejects the row until the profile says names may contain codes...
        var refused = strict.Interpret(desk);
        Assert.Equal(PdfLineRole.Rejected, refused.Role);
        Assert.Contains("allowCodesInText", refused.Problems[0].Message, StringComparison.Ordinal);

        var read = allowing.Interpret(desk);
        Assert.Equal(PdfLineRole.Item, read.Role);
        Assert.Equal(("Desk 1600 mm", 1250m), (read.Item!.Name, read.Item.Prices["List"]));

        // ... which still refuses a line holding two rows: a complete row before the second code gives it away.
        var twoRows = allowing.Interpret(SideBySide("1001 Desk 1.250,00", "1002 Chair 900,00"));
        Assert.Equal(PdfLineRole.Rejected, twoRows.Role);
        Assert.Equal(["1001", "1002"], twoRows.Problems.Select(p => p.Key));
    }

    [Fact]
    public void Text_lines_that_start_with_a_code_are_reported()
    {
        var outcomes = Run(
            Interpreter(GradeRows),
            Words.Line("NW 01 Aria NW 02 Aria"),      // captions under photos, side by side
            Words.Line("NW 23 Cove, price on request"),
            Words.Line("Notes: NW 20 to NW 22 are sold in packs of four."),
            Words.Line("Code Description Grade A Grade B Grade C"));

        Assert.All(outcomes, o => Assert.Equal(PdfLineRole.Text, o.Role));
        Assert.All(outcomes, o => Assert.Null(o.Item));
        Assert.Equal(["NW 01", "NW 23"], outcomes.SelectMany(o => o.Problems).Select(p => p.Key));
        Assert.All(outcomes.Take(2), o => Assert.Equal((PdfProblemCodes.PossibleRow, ProblemSeverity.Warning), (Assert.Single(o.Problems).Code, o.Problems[0].Severity)));
        Assert.Contains("ignore", outcomes[0].Problems[0].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("NW 01 Aria 1.250,001.300,00 1.400,00", "1.250,001.300,00")]  // fails the pattern: would be silent text
    [InlineData("NW 01 Aria 1.250,00 1.300,001.400,00", "1.300,001.400,00")]
    [InlineData("NW 01 Aria ₺250,00₺300,00 - -", "₺250,00₺300,00")]
    [InlineData("NW 01 Aria 12,5012,50 - -", "12,5012,50")]
    [InlineData("Aria 1.250,001.300,00 - -", "1.250,001.300,00")]           // no code either
    [InlineData("NW 01 Aria 1.250,00₺1.300,00₺ - -", "1.250,00₺1.300,00₺")]  // currency signs after the amounts
    [InlineData("NW 01 Aria 1.250,00TL1.300,00TL - -", "1.250,00TL1.300,00TL")]
    [InlineData("NW 01 Aria 1.2501.300 - -", "1.2501.300")]                  // whole amounts with thousands groups
    [InlineData("NW 01 Aria ₺12.500₺1.250 - -", "₺12.500₺1.250")]
    public void Prices_glued_together_are_an_error(string text, string token)
    {
        var outcome = Interpreter(GradeRows).Interpret(Words.Line(text));

        Assert.Equal(PdfLineRole.Rejected, outcome.Role);
        Assert.Null(outcome.Item);
        var error = Assert.Single(outcome.Problems);
        Assert.Equal((PdfProblemCodes.GluedPrices, ProblemSeverity.Error), (error.Code, error.Severity));
        Assert.Contains($"'{token}'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Prices_glued_inside_a_matched_row_are_an_error_too()
    {
        // A loose description group swallows the glued cell; the row would otherwise take the wrong column's price.
        var outcome = Interpreter(LooseRows).Interpret(Words.Line("NW 01 Aria 1.250,001.300,00 1.400,00"));

        Assert.Equal(PdfLineRole.Rejected, outcome.Role);
        Assert.Equal((PdfProblemCodes.GluedPrices, "NW 01"), (Assert.Single(outcome.Problems).Code, outcome.Problems[0].Key));
    }

    [Theory]
    [InlineData("NW 01 Aria 22.001 1.250,50 -")]
    [InlineData("NW 01 Aria 1,250.00 - -")]       // a valid amount in another style is not two amounts
    [InlineData("NW 01 Aria 22.0011,00 - -")]     // malformed, but not two amounts: separators disagree
    [InlineData("NW 01 Aria 1,3900.00 - -")]
    [InlineData("Valid from 01.03.2026, version 2.10")]
    [InlineData("NW 01 Aria 1.250.000 - -")]       // one amount
    [InlineData("Call 212.555.1234 or 0212.555.12.34")]
    public void Ordinary_amounts_and_dates_are_not_glued_prices(string text)
    {
        var outcome = Interpreter(LooseRows).Interpret(Words.Line(text));

        Assert.DoesNotContain(outcome.Problems, p => p.Code == PdfProblemCodes.GluedPrices);
    }

    [Theory]
    [InlineData(@"^(?<code>NW[- ]\d{2}) (?<a>\S+)$", @"NW[- ]\d{2}")]
    [InlineData(@"^(?<code>[)(]?NW\)? (\d{2}))\s", @"[)(]?NW\)? (\d{2})")]          // parentheses in classes and escapes
    [InlineData(@"^(?<code>[]A-Z-[Q]]{2} \d+) (?<a>\S+)$", @"[]A-Z-[Q]]{2} \d+")]      // literal ']' and class subtraction
    [InlineData(@"^(?'code'NW \d{2}) (?<a>\S+)$", @"NW \d{2}")]
    [InlineData(@"^(?:(?<code>NW \d{2})|(?<code>X-\d))\s", @"NW \d{2}|X-\d")]           // a name on two alternatives
    [InlineData(@"^(?<codes>NW \d{2}) (?<a>\S+)$", "")]
    public void The_code_shape_is_the_body_of_the_code_group(string pattern, string bodies)
    {
        Assert.Equal(bodies, string.Join('|', PdfCodeShape.FindGroupBodies(pattern, "code")));
    }

    [Fact]
    public void A_code_group_that_also_matches_ordinary_words_rejects_rows_until_it_is_made_specific()
    {
        const string profile = """
            { "kind": "pdf", "name": "p", "currency": "TRY", "decimalStyle": "decimalComma",
              "row": { "pattern": "^(?<code>CODE) (?<desc>.+?) (?<a>[\\d.]+,\\d{2})$", "prices": { "a": "List" } } }
            """;
        var line = Words.Line("NW01 Aria chair 1.250,00");

        var loose = Interpreter(profile.Replace("CODE", "\\\\S+", StringComparison.Ordinal)).Interpret(line);
        var specific = Interpreter(profile.Replace("CODE", "NW\\\\d{2}", StringComparison.Ordinal)).Interpret(line);

        Assert.Equal(PdfLineRole.Rejected, loose.Role);
        Assert.Contains("make the 'code' group in row.pattern more specific", loose.Problems[0].Message, StringComparison.Ordinal);
        Assert.Equal(PdfLineRole.Item, specific.Role);
    }

    [Fact]
    public void A_second_row_is_reported_even_when_the_first_matches_a_skip_rule()
    {
        // Skipping the line would lose NW 02 without a trace.
        var outcome = Interpreter(LooseRows).Interpret(Words.Line("NW 99 Discontinued NW 02 Fjord 1.250"));

        Assert.Equal(PdfLineRole.Rejected, outcome.Role);
        Assert.Equal(["NW 99", "NW 02"], outcome.Problems.Select(p => p.Key));
    }

    [Fact]
    public void A_code_group_that_cannot_stand_alone_is_a_profile_error()
    {
        var error = Assert.Throws<ProfileException>(() => Interpreter("""
            { "kind": "pdf", "name": "p", "currency": "TRY",
              "row": { "pattern": "^(?<q>[A-Z])(?<code>NW\\k<q> \\d{2}) (?<a>\\S+)$", "prices": { "a": "List" } } }
            """));

        Assert.Contains("'code' group", error.Message, StringComparison.Ordinal);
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
