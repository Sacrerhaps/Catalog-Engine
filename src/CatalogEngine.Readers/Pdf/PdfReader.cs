using System.Globalization;
using System.Text.RegularExpressions;
using CatalogEngine.Profiles;
using CatalogEngine.Reading;

namespace CatalogEngine.Readers.Pdf;

/// <summary>
/// Reads typeset PDF price lists with a <see cref="PdfProfile"/>: lines are rebuilt from word positions page by
/// page, then classified as ignored, section header, block header or item row.
/// </summary>
public sealed partial class PdfReader : ICatalogReader
{
    private readonly TimeProvider _time;

    public PdfReader(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
    }

    /// <exception cref="ProfileException">The profile is not a valid pdf profile.</exception>
    /// <exception cref="CatalogEngineException">The document is not a readable PDF.</exception>
    public ReadResult Read(SourceDocument document, CatalogProfile profile)
    {
        ArgumentNullException.ThrowIfNull(document);
        var pdf = RequirePdfProfile(profile);
        var builder = new CatalogSnapshotBuilder(pdf.Name, _time).AddSourceFile(document.Describe());

        using var layout = PdfLayoutDocument.Open(document);
        var pages = SelectPages(pdf, layout.PageCount, document.FileName, builder);
        var interpreter = new PdfLineInterpreter(pdf, document.FileName);
        var options = PdfLayoutOptions.From(pdf);
        var priced = 0;

        foreach (var number in pages)
        {
            foreach (var line in layout.ReadPage(number, options).Lines)
            {
                var outcome = interpreter.Interpret(line);
                foreach (var problem in outcome.Problems)
                {
                    builder.AddProblem(problem);
                }

                if (outcome.Item is { } item)
                {
                    builder.AddItem(item);
                    priced += item.Prices.Count > 0 ? 1 : 0;
                }
            }
        }

        // An empty snapshot would diff as "every product removed".
        if (builder.ItemCount == 0 && pages.Count > 0)
        {
            builder.AddProblem(Problem.Error(
                ProblemCodes.LayoutMismatch,
                $"No item rows on page(s) {Describe(pages)}. Check row.pattern against the lines printed by 'inspect-pdf'.",
                source: new SourceRef(document.FileName)));
        }
        else if (builder.ItemCount > 0 && priced == 0)
        {
            // Rows without prices are items (price on request), but a list in which no row has a price is a layout
            // problem, such as price anchors that no longer line up: diffed, every price would be removed.
            builder.AddProblem(Problem.Error(
                ProblemCodes.LayoutMismatch,
                $"No prices on page(s) {Describe(pages)}: none of the {builder.ItemCount} item rows has a price. Check row.prices and the price anchors against the lines printed by 'inspect-pdf'.",
                source: new SourceRef(document.FileName)));
        }

        return builder.Build();
    }

    internal static PdfProfile RequirePdfProfile(CatalogProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile is not PdfProfile pdf)
        {
            throw new ProfileException(profile.Name, [$"the PDF reader needs a \"pdf\" profile, not \"{profile.Kind}\"."]);
        }

        // Profiles built in code skip the loader, so validate here as well.
        var errors = pdf.Validate();
        return errors.Count > 0 ? throw new ProfileException(pdf.Name, errors) : pdf;
    }

    private static List<int> SelectPages(PdfProfile profile, int pageCount, string fileName, CatalogSnapshotBuilder builder)
    {
        var pages = profile.GetPageRange().Enumerate(pageCount).ToList();
        if (pages.Count == 0)
        {
            builder.AddProblem(Problem.Error(
                ProblemCodes.LayoutMismatch,
                $"pages '{profile.GetPageRange()}' selects no page of this {pageCount}-page document.",
                source: new SourceRef(fileName)));
        }
        else if (profile.Pages is { } text && PageNumbers().Matches(text).Max(m => int.Parse(m.Value, CultureInfo.InvariantCulture)) > pageCount)
        {
            // A shorter edition than the profile was written for usually means the layout moved.
            builder.AddProblem(Problem.Warning(
                ProblemCodes.LayoutMismatch,
                $"pages '{text}' goes beyond the last page ({pageCount}); read {Describe(pages)}.",
                source: new SourceRef(fileName)));
        }

        return pages;
    }

    /// <summary>"3" or "3-9" for a sorted list of pages.</summary>
    internal static string Describe(IReadOnlyList<int> pages) =>
        pages.Count switch
        {
            0 => "none",
            1 => pages[0].ToString(CultureInfo.InvariantCulture),
            _ when pages[^1] - pages[0] == pages.Count - 1 => $"{pages[0].ToString(CultureInfo.InvariantCulture)}-{pages[^1].ToString(CultureInfo.InvariantCulture)}",
            _ => string.Join(",", pages.Select(p => p.ToString(CultureInfo.InvariantCulture))),
        };

    [GeneratedRegex("[0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex PageNumbers();
}
