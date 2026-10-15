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

/// <summary>
/// Prints the rebuilt lines of a PDF with their positions: the view a profile author needs to write row patterns,
/// header rules, column anchors and regions.
/// </summary>
public static class PdfInspector
{
    private const string Indent = "      ";

    /// <exception cref="CatalogEngineException">The document is not a readable PDF or no page is selected.</exception>
    public static void Write(SourceDocument document, PageRange pages, TextWriter output, PdfInspectOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(output);
        options ??= new PdfInspectOptions();

        var profile = options.Profile is { } p ? PdfReader.RequirePdfProfile(p) : null;
        var layoutOptions = profile is null ? PdfLayoutOptions.Default : PdfLayoutOptions.From(profile);
        if (options.LineMergeTolerance is { } tolerance)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tolerance);
            layoutOptions = layoutOptions with { LineMergeTolerance = tolerance };
        }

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

    private static string Label(PdfLineRole role) => role switch
    {
        PdfLineRole.NoPrice => "no-price",
        _ => role.ToString().ToLowerInvariant(),
    };

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
