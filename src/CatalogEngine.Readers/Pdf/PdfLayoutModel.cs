using CatalogEngine.Profiles;

namespace CatalogEngine.Readers.Pdf;

/// <summary>
/// A word as printed on a PDF page. Coordinates are PDF points with the origin at the bottom-left corner of the
/// page, so a larger <see cref="Baseline"/> is higher up.
/// </summary>
/// <param name="Text">The word, without surrounding spaces.</param>
/// <param name="Left">Left edge.</param>
/// <param name="Right">Right edge.</param>
/// <param name="Baseline">Baseline height.</param>
/// <param name="FontSize">Largest effective font size of its letters, in points.</param>
public sealed record PdfWord(string Text, double Left, double Right, double Baseline, double FontSize)
{
    /// <summary>Horizontal centre; column anchors and regions assign words by it.</summary>
    public double Center => (Left + Right) / 2;
}

/// <summary>A visual line rebuilt from words that share a baseline, in left-to-right order.</summary>
/// <param name="Page">1-based page number.</param>
/// <param name="Number">1-based position of the line on its page in reading order; becomes <see cref="SourceRef.Row"/>.</param>
/// <param name="Baseline">Mean baseline of the words.</param>
/// <param name="FontSize">Largest font size on the line; header rules filter on it.</param>
/// <param name="Text">The words joined by a space, or by a tab across gaps wider than the column gap.</param>
/// <param name="Words">The words, ordered by x.</param>
public sealed record PdfLine(int Page, int Number, double Baseline, double FontSize, string Text, IReadOnlyList<PdfWord> Words)
{
    /// <summary>The words whose centre lies in <c>[minX, maxX)</c>, joined by single spaces; null when there are none.</summary>
    public string? TextWithin(double minX, double maxX)
    {
        var words = Words.Where(w => w.Center >= minX && w.Center < maxX).Select(w => w.Text).ToList();
        return words.Count == 0 ? null : string.Join(' ', words);
    }
}

/// <summary>The rebuilt lines of one page, in reading order.</summary>
/// <param name="Number">1-based page number.</param>
/// <param name="Width">Page width in points.</param>
/// <param name="Height">Page height in points.</param>
/// <param name="Lines">Lines in reading order (by region, then top to bottom).</param>
public sealed record PdfPageLayout(int Number, double Width, double Height, IReadOnlyList<PdfLine> Lines);

/// <summary>How words are grouped into lines; the layout part of a <see cref="PdfProfile"/>.</summary>
public sealed record PdfLayoutOptions
{
    public const double DefaultLineMergeTolerance = 2.0;

    /// <summary>Words whose baselines differ from a line's mean baseline by at most this many points join it.</summary>
    public double LineMergeTolerance { get; init; } = DefaultLineMergeTolerance;

    /// <summary>Gaps between words wider than this (points) become a tab in <see cref="PdfLine.Text"/>.</summary>
    public double? ColumnGap { get; init; }

    /// <summary>Vertical bands read one after another; the whole page as one band when empty.</summary>
    public IReadOnlyList<PdfRegion> Regions { get; init; } = [];

    public static PdfLayoutOptions Default { get; } = new();

    public static PdfLayoutOptions From(PdfProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return new PdfLayoutOptions
        {
            LineMergeTolerance = profile.LineMergeTolerance,
            ColumnGap = profile.ColumnGap,
            Regions = profile.Regions,
        };
    }
}
