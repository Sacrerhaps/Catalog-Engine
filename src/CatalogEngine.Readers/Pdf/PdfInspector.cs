using System.Globalization;
using CatalogEngine.Profiles;
using CatalogEngine.Reading;

namespace CatalogEngine.Readers.Pdf;

/// <summary>Settings for <see cref="PdfInspector"/>.</summary>
public sealed record PdfInspectOptions
{
    /// <summary>
    /// Optional profile: its layout settings (tolerance, column gap, regions) are used, and every line is labelled
    /// with what the profile makes of it, including the fields of item rows.
    /// </summary>
    public PdfProfile? Profile { get; init; }

    /// <summary>Overrides the line merge tolerance of the profile (or the 2pt default).</summary>
    public double? LineMergeTolerance { get; init; }
}

/// <summary>One rebuilt line of a page and what a profile makes of it (see <see cref="PdfInspector.InspectPage"/>).</summary>
/// <param name="Line">The line with its words and positions.</param>
/// <param name="Label">
/// What the profile makes of the line (text, ignored, section, block, item, no-price, skipped or rejected), or null when
/// no profile was given.
/// </param>
/// <param name="Fields">Header text or the row's field values (path to text), as the reader would store them.</param>
/// <param name="Problems">Problems the profile reports for the line.</param>
public sealed record PdfInspectedLine(PdfLine Line, string? Label, IReadOnlyDictionary<string, string> Fields, IReadOnlyList<Problem> Problems)
{
    /// <summary>Share of the font size a glyph reaches above the baseline (capitals and ascenders).</summary>
    private const double Ascent = 0.8;

    /// <summary>Share of the font size a glyph reaches below the baseline (descenders).</summary>
    private const double Descent = 0.25;

    /// <summary>Left edge of the line's words, in PDF points from the left edge of the page.</summary>
    public double Left => Line.Words.Count == 0 ? 0 : Line.Words.Min(w => w.Left);

    /// <summary>Right edge of the line's words.</summary>
    public double Right => Line.Words.Count == 0 ? 0 : Line.Words.Max(w => w.Right);

    /// <summary>Approximate top of the line's glyphs, in PDF points from the bottom of the page.</summary>
    public double Top => Line.Words.Count == 0 ? Line.Baseline : Line.Words.Max(w => w.Baseline + (w.FontSize * Ascent));

    /// <summary>Approximate bottom of the line's glyphs (descenders included).</summary>
    public double Bottom => Line.Words.Count == 0 ? Line.Baseline : Line.Words.Min(w => w.Baseline - (w.FontSize * Descent));
}

/// <summary>The rebuilt lines of one page with their labels, for a visual profile inspection or a source preview.</summary>
/// <param name="Number">1-based page number.</param>
/// <param name="PageCount">Pages in the document.</param>
/// <param name="Width">Page width in points.</param>
/// <param name="Height">Page height in points.</param>
/// <param name="Lines">The lines in reading order; <see cref="PdfLine.Number"/> is the row a <see cref="SourceRef"/> names.</param>
public sealed record PdfInspectedPage(int Number, int PageCount, double Width, double Height, IReadOnlyList<PdfInspectedLine> Lines)
{
    /// <summary>The line a <see cref="SourceRef.Row"/> names, or null.</summary>
    public PdfInspectedLine? FindRow(int row) => Lines.FirstOrDefault(l => l.Line.Number == row);
}

/// <summary>
/// Prints the rebuilt lines of a PDF with their positions: the view a profile author needs to write row patterns,
/// header rules, column anchors and regions.
/// </summary>
public static class PdfInspector
{
    private const string Indent = "      ";

    private static readonly IReadOnlyDictionary<string, string> NoFields = new Dictionary<string, string>();

    /// <summary>
    /// The rebuilt lines of page <paramref name="pageNumber"/> with what the options' profile makes of each, as data.
    /// Line numbers are the rows a reader with the same profile records in <see cref="SourceRef.Row"/>, so a row of a
    /// snapshot can be found (and highlighted) on its page.
    /// </summary>
    /// <remarks>
    /// Section and block headers carry from page to page, so the profile's pages before <paramref name="pageNumber"/>
    /// are interpreted first: a row's labels and fields are the ones the reader gives it.
    /// </remarks>
    /// <exception cref="CatalogEngineException">The document is not a readable PDF or has no such page.</exception>
    public static PdfInspectedPage InspectPage(SourceDocument document, int pageNumber, PdfInspectOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        options ??= new PdfInspectOptions();
        var profile = options.Profile is { } p ? PdfReader.RequirePdfProfile(p) : null;
        var layoutOptions = LayoutOptions(profile, options);

        using var layout = PdfLayoutDocument.Open(document);
        if (pageNumber < 1 || pageNumber > layout.PageCount)
        {
            throw new CatalogEngineException(Invariant($"{document.FileName} has no page {pageNumber}; it has {layout.PageCount}."));
        }

        var interpreter = profile is null ? null : new PdfLineInterpreter(profile, document.FileName);
        if (interpreter is not null)
        {
            foreach (var earlier in profile!.GetPageRange().Enumerate(layout.PageCount).Where(n => n < pageNumber))
            {
                foreach (var line in layout.ReadPage(earlier, layoutOptions).Lines)
                {
                    interpreter.Interpret(line);
                }
            }
        }

        var page = layout.ReadPage(pageNumber, layoutOptions);
        var lines = page.Lines
            .Select(line => interpreter?.Interpret(line) is { } outcome
                ? new PdfInspectedLine(line, Label(outcome.Role), outcome.Fields, outcome.Problems)
                : new PdfInspectedLine(line, null, NoFields, []))
            .ToList();
        return new PdfInspectedPage(page.Number, layout.PageCount, page.Width, page.Height, lines);
    }

    /// <exception cref="CatalogEngineException">The document is not a readable PDF or no page is selected.</exception>
    public static void Write(SourceDocument document, PageRange pages, TextWriter output, PdfInspectOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(output);
        options ??= new PdfInspectOptions();

        var profile = options.Profile is { } p ? PdfReader.RequirePdfProfile(p) : null;
        var layoutOptions = LayoutOptions(profile, options);

        using var layout = PdfLayoutDocument.Open(document);
        var selected = pages.Enumerate(layout.PageCount).ToList();
        if (selected.Count == 0)
        {
            throw new CatalogEngineException($"Pages '{pages}' select no page of {document.FileName}, which has {layout.PageCount}.");
        }

        output.WriteLine(Invariant($"{document.FileName}: page {PdfReader.Describe(selected)} of {layout.PageCount}. Points from the bottom-left corner: y is the baseline, x the left-right extent of each word."));
        var settings = Invariant($"Words within {layoutOptions.LineMergeTolerance}pt of a line's baseline join it");
        if (layoutOptions.ColumnGap is { } gap)
        {
            settings += Invariant($"; gaps over {gap}pt are shown as \\t");
        }

        if (layoutOptions.Regions.Count > 0)
        {
            settings += Invariant($"; regions are read in this order: {string.Join(", ", layoutOptions.Regions.Select(r => Invariant($"x {r.MinX}-{r.MaxX}")))}");
        }

        output.WriteLine(settings + ".");
        if (profile is not null)
        {
            output.WriteLine($"Profile '{profile.Name}' labels each line: text, ignored, section, block, item, no-price, skipped or rejected.");
        }

        var interpreter = profile is null ? null : new PdfLineInterpreter(profile, document.FileName);
        var counts = new SortedDictionary<PdfLineRole, int>();
        foreach (var number in selected)
        {
            var page = layout.ReadPage(number, layoutOptions);
            output.WriteLine();
            output.WriteLine(Invariant($"page {page.Number} ({page.Width:0.##} x {page.Height:0.##} pt, {page.Lines.Count} lines)"));
            foreach (var line in page.Lines)
            {
                var outcome = interpreter?.Interpret(line);
                if (outcome is not null)
                {
                    counts[outcome.Role] = counts.GetValueOrDefault(outcome.Role) + 1;
                }

                WriteLine(output, line, outcome);
            }
        }

        if (interpreter is not null)
        {
            output.WriteLine();
            output.WriteLine("Lines by label: " + string.Join(", ", counts.Select(c => Invariant($"{Label(c.Key)} {c.Value}"))));
        }
    }

    private static void WriteLine(TextWriter output, PdfLine line, PdfLineOutcome? outcome)
    {
        var label = outcome is null ? string.Empty : $"{Label(outcome.Role),-9} ";
        output.WriteLine(Invariant($"{"r." + line.Number,-5} y={line.Baseline,7:0.00}  size={line.FontSize,4:0.0}  {label}{line.Text.Replace("\t", "\\t", StringComparison.Ordinal)}"));
        output.WriteLine(Indent + "x: " + string.Join(" | ", line.Words.Select(w => Invariant($"{w.Left:0.00}-{w.Right:0.00} {w.Text}"))));

        if (outcome is null)
        {
            return;
        }

        if (outcome.Fields.Count > 0)
        {
            output.WriteLine(Indent + "-> " + string.Join(" | ", outcome.Fields.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"{f.Key}: {f.Value}")));
        }

        // Info problems only repeat the label (no-price, skipped).
        foreach (var problem in outcome.Problems.Where(p => p.Severity != ProblemSeverity.Info))
        {
            output.WriteLine($"{Indent}!! {problem.Severity.ToString().ToUpperInvariant()} {problem.Code}: {problem.Message}");
        }
    }

    private static PdfLayoutOptions LayoutOptions(PdfProfile? profile, PdfInspectOptions options)
    {
        var layoutOptions = profile is null ? PdfLayoutOptions.Default : PdfLayoutOptions.From(profile);
        if (options.LineMergeTolerance is { } tolerance)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tolerance);
            layoutOptions = layoutOptions with { LineMergeTolerance = tolerance };
        }

        return layoutOptions;
    }

    private static string Label(PdfLineRole role) => role switch
    {
        PdfLineRole.NoPrice => "no-price",
        _ => role.ToString().ToLowerInvariant(),
    };

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
