using System.Text;

namespace CatalogEngine.Readers.Pdf;

/// <summary>
/// Rebuilds visual lines from positioned words. Pure geometry, independent of PdfPig, so it can be tested with
/// hand-made words.
/// </summary>
/// <remarks>
/// A PDF's content stream order follows how the producer drew the page, which is often column by column (all codes,
/// then all prices) or block by block. Profiles are written against what a person sees, so lines are rebuilt from
/// positions: words are grouped by baseline and ordered by x.
/// </remarks>
public static class PdfLineBuilder
{
    /// <summary>
    /// Words with the same text this close (points) on the same line are one word printed twice, as producers do for
    /// fake bold or overprinting. Keeping both would turn "SERIES" into "SERIES SERIES".
    /// </summary>
    public const double DuplicateWordDistance = 1.0;

    /// <summary>Groups <paramref name="words"/> into lines in reading order and numbers them from 1.</summary>
    public static IReadOnlyList<PdfLine> Build(int page, IEnumerable<PdfWord> words, PdfLayoutOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(words);
        options ??= PdfLayoutOptions.Default;
        if (options.LineMergeTolerance <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "LineMergeTolerance must be greater than zero.");
        }

        var all = words.Where(w => !string.IsNullOrWhiteSpace(w.Text)).ToList();
        IEnumerable<List<PdfWord>> bands = options.Regions.Count == 0
            ? [all]
            : options.Regions.Select(r => all.Where(w => r.Contains(w.Center)).ToList());

        var lines = new List<PdfLine>();
        foreach (var band in bands)
        {
            foreach (var group in GroupByBaseline(band, options.LineMergeTolerance))
            {
                lines.Add(CreateLine(page, lines.Count + 1, group, options.ColumnGap));
            }
        }

        return lines;
    }

    private static IEnumerable<List<PdfWord>> GroupByBaseline(List<PdfWord> words, double tolerance)
    {
        // Top to bottom; ties by x and text keep the result independent of the input order.
        var ordered = words
            .OrderByDescending(w => w.Baseline)
            .ThenBy(w => w.Left)
            .ThenBy(w => w.Text, StringComparer.Ordinal);

        List<PdfWord>? current = null;
        var sum = 0.0;
        foreach (var word in ordered)
        {
            // Compare with the line's mean rather than its last word, so a slowly drifting run of baselines cannot
            // chain unrelated rows into one line.
            if (current is not null && Math.Abs(word.Baseline - (sum / current.Count)) <= tolerance)
            {
                current.Add(word);
                sum += word.Baseline;
                continue;
            }

            if (current is not null)
            {
                yield return current;
            }

            current = [word];
            sum = word.Baseline;
        }

        if (current is not null)
        {
            yield return current;
        }
    }

    private static PdfLine CreateLine(int page, int number, List<PdfWord> group, double? columnGap)
    {
        var words = new List<PdfWord>(group.Count);
        foreach (var word in group.OrderBy(w => w.Left).ThenBy(w => w.Text, StringComparer.Ordinal))
        {
            if (!words.Any(w => w.Text == word.Text && Math.Abs(w.Left - word.Left) <= DuplicateWordDistance))
            {
                words.Add(word);
            }
        }

        var text = new StringBuilder();
        for (var i = 0; i < words.Count; i++)
        {
            if (i > 0)
            {
                var gap = words[i].Left - words[i - 1].Right;
                text.Append(columnGap is { } wide && gap > wide ? '\t' : ' ');
            }

            text.Append(words[i].Text);
        }

        return new PdfLine(
            page,
            number,
            words.Average(w => w.Baseline),
            words.Max(w => w.FontSize),
            text.ToString(),
            words);
    }
}
