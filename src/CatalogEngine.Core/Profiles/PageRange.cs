using System.Globalization;

namespace CatalogEngine.Profiles;

/// <summary>A set of 1-based page numbers written as "5-7,9" (open-ended "12-" runs to the last page).</summary>
public sealed class PageRange
{
    private readonly IReadOnlyList<(int From, int? To)> _spans;

    private PageRange(IReadOnlyList<(int From, int? To)> spans, string text)
    {
        _spans = spans;
        Text = text;
    }

    public static PageRange All { get; } = new([(1, null)], "1-");

    public string Text { get; }

    public static PageRange Parse(string text)
    {
        if (!TryParse(text, out var range))
        {
            throw new FormatException($"'{text}' is not a page list such as \"5-7,9\".");
        }

        return range;
    }

    public static bool TryParse(string? text, out PageRange range)
    {
        range = All;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var spans = new List<(int From, int? To)>();
        foreach (var part in text.Split(',', StringSplitOptions.TrimEntries))
        {
            var bounds = part.Split('-', StringSplitOptions.TrimEntries);
            if (bounds.Length == 1 && TryPage(bounds[0], out var single))
            {
                spans.Add((single, single));
            }
            else if (bounds.Length == 2 && TryPage(bounds[0], out var from) && bounds[1].Length == 0)
            {
                spans.Add((from, null));
            }
            else if (bounds.Length == 2 && TryPage(bounds[0], out from) && TryPage(bounds[1], out var to) && from <= to)
            {
                spans.Add((from, to));
            }
            else
            {
                return false;
            }
        }

        range = new PageRange(spans, text.Trim());
        return true;
    }

    public bool Contains(int page) => _spans.Any(s => page >= s.From && (s.To is null || page <= s.To));

    /// <summary>Pages of a document with <paramref name="pageCount"/> pages that fall in the range, ascending.</summary>
    public IEnumerable<int> Enumerate(int pageCount) => Enumerable.Range(1, Math.Max(0, pageCount)).Where(Contains);

    public override string ToString() => Text;

    private static bool TryPage(string text, out int page) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out page) && page >= 1;
}
