using System.Text.Json.Serialization;
using CatalogEngine.Diff;

namespace CatalogEngine.Profiles;

/// <summary>
/// Profile for PDF price lists. The reader rebuilds visual lines from positioned words (grouping by baseline,
/// ordering by x), then classifies each line as ignored, section header, block header or item row.
/// </summary>
public sealed record PdfProfile : CatalogProfile
{
    public const string KindName = "pdf";

    [JsonIgnore]
    public override string Kind => KindName;

    /// <summary>Pages to read, e.g. "5-7,9" or "12-"; all pages when omitted.</summary>
    public string? Pages { get; init; }

    /// <summary>Words whose baselines differ by at most this many points belong to the same line.</summary>
    public double LineMergeTolerance { get; init; } = 2.0;

    /// <summary>
    /// Horizontal gap (points) above which two words on a line are joined with a tab instead of a space, so row
    /// patterns can use <c>\t</c> as a column boundary. Single spaces everywhere when omitted.
    /// </summary>
    public double? ColumnGap { get; init; }

    /// <summary>
    /// Optional vertical bands of the page, read one after another (the whole left band top to bottom, then the
    /// next). For pages that print two or more independent price tables side by side, where one visual line would
    /// otherwise mix rows of different tables. Each word goes to the band containing its horizontal centre; words
    /// outside every band are not read.
    /// </summary>
    public IReadOnlyList<PdfRegion> Regions { get; init; } = [];

    public required PdfRowRule Row { get; init; }

    /// <summary>
    /// Optional x-ranges. Each word of a matched row is assigned to the anchor containing its horizontal centre, and
    /// the text of that column replaces the regex group of the same name. Useful when descriptions wrap or columns
    /// touch.
    /// </summary>
    public IReadOnlyList<ColumnAnchor> Columns { get; init; } = [];

    /// <summary>Series-level header (e.g. a model family name); its text is carried into following rows.</summary>
    public PdfHeaderRule? Section { get; init; }

    /// <summary>Lower-level header (e.g. a material or configuration line); reset by every section header.</summary>
    public PdfHeaderRule? Block { get; init; }

    /// <summary>Lines matching any of these patterns are dropped before classification (footers, URLs...).</summary>
    public IReadOnlyList<string> Ignore { get; init; } = [];

    /// <summary>Parsed <see cref="Pages"/>.</summary>
    public PageRange GetPageRange() => Pages is null ? PageRange.All : PageRange.Parse(Pages);

    /// <summary>Where section header text goes; <c>series</c> unless configured.</summary>
    public string SectionField => Section?.Field ?? ItemField.Series;

    protected override void ValidateKind(List<string> errors)
    {
        if (Pages is not null && !PageRange.TryParse(Pages, out _))
        {
            errors.Add($"pages '{Pages}' is not a page list such as \"5-7,9\".");
        }

        if (LineMergeTolerance <= 0)
        {
            errors.Add("lineMergeTolerance must be greater than zero.");
        }

        if (ColumnGap is <= 0)
        {
            errors.Add("columnGap must be greater than zero.");
        }

        ValidateRegions(errors);

        var anchorNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var anchor in Columns)
        {
            if (string.IsNullOrWhiteSpace(anchor.Name) || !anchorNames.Add(anchor.Name))
            {
                errors.Add($"columns: anchor names must be unique and non-empty ('{anchor.Name}').");
            }

            if (anchor.MinX >= anchor.MaxX)
            {
                errors.Add($"columns: anchor '{anchor.Name}' needs minX < maxX.");
            }
        }

        if (Row is null)
        {
            errors.Add("row is required.");
        }
        else
        {
            ValidateRow(errors, anchorNames);
        }

        ValidateHeader(Section, "section", requireField: false, errors);
        ValidateHeader(Block, "block", requireField: true, errors);
        ProfileRegex.Validate(Ignore, "ignore", errors);
    }

    private void ValidateRegions(List<string> errors)
    {
        foreach (var region in Regions.Where(r => r.MinX >= r.MaxX))
        {
            errors.Add(FormattableString.Invariant($"regions: each region needs minX < maxX ({region.MinX}..{region.MaxX})."));
        }

        // Overlapping bands would make a word's band depend on list order, which nobody reading the profile expects.
        var ordered = Regions.Where(r => r.MinX < r.MaxX).OrderBy(r => r.MinX).ToList();
        for (var i = 1; i < ordered.Count; i++)
        {
            if (ordered[i].MinX < ordered[i - 1].MaxX)
            {
                errors.Add(FormattableString.Invariant($"regions: {ordered[i - 1].MinX}..{ordered[i - 1].MaxX} and {ordered[i].MinX}..{ordered[i].MaxX} overlap."));
            }
        }
    }

    private void ValidateRow(List<string> errors, HashSet<string> anchorNames)
    {
        var regex = ProfileRegex.TryCreate(Row.Pattern, "row.pattern", errors);
        if (regex is null)
        {
            return;
        }

        // Numbered groups ("1", or an explicit (?<1>...)) are never read into a row, so a mapping to one would be
        // accepted and silently produce nothing.
        var named = regex.GetGroupNames().Where(g => !IsNumbered(g)).ToList();
        var groups = named.Concat(anchorNames).ToHashSet(StringComparer.Ordinal);
        if (!groups.Contains(PdfRowRule.CodeGroup))
        {
            errors.Add("row.pattern must define a named group 'code' (or a column anchor named 'code').");
        }

        if (Row.Prices.Count == 0)
        {
            errors.Add("row.prices must map at least one group to a price point.");
        }

        foreach (var (mapping, keys) in new[] { ("row.prices", Row.Prices.Keys), ("row.attributes", Row.Attributes.Keys) })
        {
            foreach (var group in keys)
            {
                // An anchor is not a regex group, so an anchor named "1" is read like any other.
                if (IsNumbered(group) && !anchorNames.Contains(group))
                {
                    errors.Add($"{mapping}: '{group}' is a numbered group, and numbered groups are not read. Give the group a name in row.pattern, (?<name>...), and map that name.");
                }
                else if (!groups.Contains(group))
                {
                    errors.Add($"{mapping}: group '{group}' is neither a named group in row.pattern nor a column anchor.");
                }
            }
        }

        // A name nothing reads is almost always a typo ('dsc' for 'desc'); without this check the field would just
        // stay empty, or the regex group of the intended name would quietly win over the misnamed anchor.
        var used = PdfRowRule.FieldGroups.Concat(Row.Prices.Keys).Concat(Row.Attributes.Keys).ToHashSet(StringComparer.Ordinal);
        foreach (var anchor in Columns.Where(a => !string.IsNullOrWhiteSpace(a.Name) && !used.Contains(a.Name)))
        {
            errors.Add($"columns: anchor '{anchor.Name}' is not used. Name an anchor after a field (code, name, desc, type, series) or a group mapped in row.prices or row.attributes.");
        }

        foreach (var group in named.Where(g => !used.Contains(g) && !IsBackReferenced(Row.Pattern, g)))
        {
            errors.Add($"row.pattern: group '{group}' is not used. Name it after a field (code, name, desc, type, series), map it in row.prices or row.attributes, or make it unnamed with (?:...).");
        }
    }

    private static bool IsNumbered(string group) => group.Length > 0 && group.All(char.IsAsciiDigit);

    /// <summary>Groups that only serve a back-reference or a conditional, e.g. a matching quote, are used.</summary>
    private static bool IsBackReferenced(string pattern, string group) =>
        pattern.Contains($"\\k<{group}>", StringComparison.Ordinal)
        || pattern.Contains($"\\k'{group}'", StringComparison.Ordinal)
        || pattern.Contains($"(?({group})", StringComparison.Ordinal);

    private static void ValidateHeader(PdfHeaderRule? rule, string name, bool requireField, List<string> errors)
    {
        if (rule is null)
        {
            return;
        }

        ProfileRegex.TryCreate(rule.Pattern, $"{name}.pattern", errors);
        if (rule.Field is null && requireField)
        {
            errors.Add($"{name}.field is required (e.g. \"attr:Material\").");
        }
        else if (rule.Field is not null && !ItemField.IsTextField(rule.Field))
        {
            errors.Add($"{name}.field '{rule.Field}' is not a text field (series, name, type or attr:<name>).");
        }

        if (rule.MinFontSize is { } min && rule.MaxFontSize is { } max && min > max)
        {
            errors.Add($"{name}: minFontSize must not exceed maxFontSize.");
        }
    }
}

/// <summary>How an item row looks on a reconstructed line.</summary>
public sealed record PdfRowRule
{
    public const string CodeGroup = "code";

    /// <summary>Group (and anchor) names that fill a field directly: code, name, desc (alias of name), type, series.</summary>
    internal static IReadOnlyList<string> FieldGroups { get; } = [CodeGroup, ItemField.Name, "desc", ItemField.Type, ItemField.Series];

    /// <summary>
    /// Regular expression over the whole reconstructed line. Named groups <c>code</c> (required), <c>name</c>
    /// (alias <c>desc</c>), <c>type</c> and <c>series</c> fill the matching fields; other named groups are mapped
    /// through <see cref="Prices"/> and <see cref="Attributes"/>, and every named group must be used. The body of the
    /// <c>code</c> group also defines what a code looks like: a second code on the same line rejects the row.
    /// </summary>
    public required string Pattern { get; init; }

    /// <summary>
    /// Accept code-shaped words inside the row's text fields (name, type, series, attributes), such as "sold with
    /// NW 02" or a dimension like "1600" under a four-digit code. Off by default, because a second row swallowed by a
    /// lazy name group looks exactly like that. A line is still refused when the pattern matches again after the row,
    /// when the text up to a word of a text field is itself a complete row, or when a code-shaped word sits in text
    /// that no field reads.
    /// </summary>
    public bool AllowCodesInText { get; init; }

    /// <summary>
    /// Group (or column anchor) name → price point. A row whose price cells are all empty is still an item, read
    /// without prices and reported, so a "price on request" product is not mistaken for a removed one.
    /// </summary>
    public required IReadOnlyDictionary<string, string> Prices { get; init; }

    /// <summary>Group (or column anchor) name → attribute name.</summary>
    public IReadOnlyDictionary<string, string> Attributes { get; init; } = new Dictionary<string, string>();
}

/// <summary>A header line whose text is carried into the following rows until the next header of the same rule.</summary>
public sealed record PdfHeaderRule
{
    /// <summary>Regular expression over the line; group <c>value</c> is the carried text, else the whole match.</summary>
    public required string Pattern { get; init; }

    /// <summary>Only lines whose largest font size is at least this (points) qualify.</summary>
    public double? MinFontSize { get; init; }

    /// <summary>Only lines whose largest font size is at most this (points) qualify.</summary>
    public double? MaxFontSize { get; init; }

    /// <summary>Text field path that receives the text: "series", "type", "name" or "attr:&lt;name&gt;".</summary>
    public string? Field { get; init; }
}

/// <summary>A named horizontal band of the page, in PDF points from the left edge.</summary>
public sealed record ColumnAnchor
{
    public required string Name { get; init; }

    public required double MinX { get; init; }

    public required double MaxX { get; init; }

    public bool Contains(double x) => x >= MinX && x < MaxX;
}

/// <summary>A vertical band of the page read as a unit, in PDF points from the left edge.</summary>
public sealed record PdfRegion
{
    public required double MinX { get; init; }

    public required double MaxX { get; init; }

    public bool Contains(double x) => x >= MinX && x < MaxX;
}
