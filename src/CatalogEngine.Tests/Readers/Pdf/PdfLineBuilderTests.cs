using CatalogEngine.Profiles;
using CatalogEngine.Readers.Pdf;

namespace CatalogEngine.Tests.Readers.Pdf;

/// <summary>Hand-made words, so the geometry is tested without PdfPig.</summary>
internal static class Words
{
    /// <summary>Lays <paramref name="text"/> out from <paramref name="x"/>: 5pt per character, 3pt between words.</summary>
    public static List<PdfWord> Layout(string text, double x = 40, double baseline = 700, double size = 10)
    {
        var words = new List<PdfWord>();
        foreach (var part in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            words.Add(new PdfWord(part, x, x + (5 * part.Length), baseline, size));
            x += (5 * part.Length) + 3;
        }

        return words;
    }

    public static PdfLine Line(string text, double size = 10, int page = 1, int number = 1) =>
        PdfLineBuilder.Build(page, Layout(text, size: size)).Single() with { Number = number };
}

public class PdfLineBuilderTests
{
    [Fact]
    public void Words_on_one_baseline_form_a_line_in_x_order_whatever_the_drawing_order()
    {
        // Producers often draw a table column by column: every code, then every description, then every price.
        var row1 = Words.Layout("NW 01", 40, 700).Concat(Words.Layout("Aria task chair", 100, 700)).Concat(Words.Layout("1,250.00", 300, 700));
        var row2 = Words.Layout("NW 02", 40, 685).Concat(Words.Layout("Aria high back", 100, 685)).Concat(Words.Layout("1,390.00", 300, 685));
        var columnMajor = row1.Concat(row2).OrderBy(w => w.Left).ThenBy(w => w.Baseline).ToList();

        var lines = PdfLineBuilder.Build(3, columnMajor);

        Assert.Equal(["NW 01 Aria task chair 1,250.00", "NW 02 Aria high back 1,390.00"], lines.Select(l => l.Text));
        Assert.Equal([1, 2], lines.Select(l => l.Number));
        Assert.All(lines, l => Assert.Equal(3, l.Page));
        Assert.Equal(lines[0].Words.OrderBy(w => w.Left), lines[0].Words);
    }

    [Fact]
    public void Baselines_within_the_tolerance_merge_and_farther_ones_split()
    {
        // The price is set 1.5pt lower than the code, as happens with mixed fonts or sloppy typesetting.
        var words = Words.Layout("NW 01 Aria", 40, 700).Concat(Words.Layout("1,250.00", 300, 698.5)).Concat(Words.Layout("NW 02", 40, 690)).ToList();

        Assert.Equal(["NW 01 Aria 1,250.00", "NW 02"], PdfLineBuilder.Build(1, words).Select(l => l.Text));
        Assert.Equal(
            ["NW 01 Aria", "1,250.00", "NW 02"],
            PdfLineBuilder.Build(1, words, new PdfLayoutOptions { LineMergeTolerance = 1 }).Select(l => l.Text));
    }

    [Fact]
    public void A_line_compares_words_with_its_mean_baseline_so_drift_does_not_chain_rows()
    {
        var words = new List<PdfWord>
        {
            new("a", 10, 15, 702, 10), new("b", 20, 25, 701, 10), new("c", 30, 35, 700, 10),
            new("d", 40, 45, 698.5, 10), new("e", 50, 55, 697, 10),
        };

        var lines = PdfLineBuilder.Build(1, words);

        // Every word is within 1.5pt of the previous one, so chaining neighbours would make this a single line.
        Assert.Equal(["a b c", "d e"], lines.Select(l => l.Text));
        Assert.Equal(701, lines[0].Baseline, 3);
    }

    [Fact]
    public void Lines_carry_their_largest_font_size()
    {
        var words = Words.Layout("ARIA", 40, 760, size: 18).Concat(Words.Layout("series", 80, 760, size: 9)).ToList();

        var line = Assert.Single(PdfLineBuilder.Build(1, words));

        Assert.Equal("ARIA series", line.Text);
        Assert.Equal(18, line.FontSize);
    }

    [Fact]
    public void Wide_gaps_become_tabs_when_a_column_gap_is_set()
    {
        var words = Words.Layout("NW 01 Aria task chair", 40).Concat(Words.Layout("1,250.00", 300)).ToList();

        Assert.Equal("NW 01 Aria task chair 1,250.00", PdfLineBuilder.Build(1, words).Single().Text);
        Assert.Equal("NW 01 Aria task chair\t1,250.00", PdfLineBuilder.Build(1, words, new PdfLayoutOptions { ColumnGap = 18 }).Single().Text);
    }

    [Fact]
    public void Regions_read_side_by_side_tables_one_after_another()
    {
        var words = Words.Layout("NW 01 Aria 310", 40, 700)
            .Concat(Words.Layout("NW 21 Cove 210", 320, 700))
            .Concat(Words.Layout("NW 02 Aria 355", 40, 685))
            .Concat(Words.Layout("NW 22 Cove 240", 320, 685))
            .ToList();
        var options = new PdfLayoutOptions
        {
            Regions = [new PdfRegion { MinX = 0, MaxX = 297 }, new PdfRegion { MinX = 297, MaxX = 595 }],
        };

        Assert.Equal(["NW 01 Aria 310 NW 21 Cove 210", "NW 02 Aria 355 NW 22 Cove 240"], PdfLineBuilder.Build(1, words).Select(l => l.Text));
        Assert.Equal(
            ["NW 01 Aria 310", "NW 02 Aria 355", "NW 21 Cove 210", "NW 22 Cove 240"],
            PdfLineBuilder.Build(1, words, options).Select(l => l.Text));
        Assert.Equal([1, 2, 3, 4], PdfLineBuilder.Build(1, words, options).Select(l => l.Number));

        var leftOnly = options with { Regions = [new PdfRegion { MinX = 0, MaxX = 297 }] };
        Assert.Equal(["NW 01 Aria 310", "NW 02 Aria 355"], PdfLineBuilder.Build(1, words, leftOnly).Select(l => l.Text));
    }

    [Fact]
    public void A_word_printed_twice_at_the_same_spot_is_kept_once()
    {
        // Fake bold: the heading is drawn twice, 0.3pt apart.
        var words = Words.Layout("ARIA SERIES", 40, 760).Concat(Words.Layout("ARIA SERIES", 40.3, 760)).Concat(Words.Layout("ARIA", 200, 760)).ToList();

        Assert.Equal("ARIA SERIES ARIA", PdfLineBuilder.Build(1, words).Single().Text);
    }

    [Fact]
    public void Turkish_text_is_kept_verbatim()
    {
        var words = Words.Layout("ŞEZLONG SERİSİ", 40, 760, 16)
            .Concat(Words.Layout("NW 01 Çalışma koltuğu, ığüşöç", 40, 700))
            .Concat(Words.Layout("₺22.001", 300, 700))
            .ToList();

        Assert.Equal(["ŞEZLONG SERİSİ", "NW 01 Çalışma koltuğu, ığüşöç ₺22.001"], PdfLineBuilder.Build(1, words).Select(l => l.Text));
    }

    [Fact]
    public void Blank_words_are_dropped_and_an_empty_page_has_no_lines()
    {
        Assert.Empty(PdfLineBuilder.Build(1, [new PdfWord(" ", 10, 12, 700, 10)]));
        Assert.Empty(PdfLineBuilder.Build(1, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfLineBuilder.Build(1, [], new PdfLayoutOptions { LineMergeTolerance = 0 }));
    }

    [Fact]
    public void Text_within_a_range_selects_words_by_their_centre()
    {
        var line = PdfLineBuilder.Build(1, Words.Layout("NW 05 Desk 160 80", 40).Concat(Words.Layout("1.390", 370)).ToList()).Single();

        Assert.Equal("Desk 160 80", line.TextWithin(70, 300));
        Assert.Null(line.TextWithin(300, 360));
        Assert.Equal("1.390", line.TextWithin(360, 420));
    }
}
