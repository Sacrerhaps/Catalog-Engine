using System.Text.RegularExpressions;
using CatalogEngine.Diff;
using CatalogEngine.Profiles;

namespace CatalogEngine.Readers.Pdf;

/// <summary>What a profile made of one line.</summary>
internal enum PdfLineRole
{
    /// <summary>Matched no rule; ordinary text such as a table heading or a paragraph.</summary>
    Text,

    /// <summary>Matched an ignore pattern.</summary>
    Ignored,

    /// <summary>A section header; its text is carried into the following rows.</summary>
    Section,

    /// <summary>A block header; its text is carried into the following rows until the next section or block.</summary>
    Block,

    /// <summary>An item row.</summary>
    Item,

    /// <summary>Matched the row pattern but carried no price, e.g. a caption repeating a code under a photo.</summary>
    NoPrice,

    /// <summary>An item row whose code matched a skip rule.</summary>
    Skipped,

    /// <summary>An item row that could not be turned into an item; see the problems.</summary>
    Rejected,
}

/// <param name="Role">How the line was classified.</param>
/// <param name="Fields">Header text or the row's field values (path → text), as they would be stored.</param>
/// <param name="Item">The item, for <see cref="PdfLineRole.Item"/>.</param>
/// <param name="Problems">Problems found on the line.</param>
internal sealed record PdfLineOutcome(
    PdfLineRole Role,
    IReadOnlyDictionary<string, string> Fields,
    CatalogItem? Item,
    IReadOnlyList<Problem> Problems)
{
    private static readonly IReadOnlyDictionary<string, string> NoFields = new Dictionary<string, string>();

    public static PdfLineOutcome Of(PdfLineRole role, IReadOnlyDictionary<string, string>? fields = null, params Problem[] problems) =>
        new(role, fields ?? NoFields, null, problems);
}

/// <summary>
/// Applies a <see cref="PdfProfile"/> to rebuilt lines, one at a time and in reading order. Stateful: section and
/// block header text is carried from line to line, across pages, until the next header replaces it.
/// </summary>
/// <remarks>
/// The reader and inspect-pdf share this class, so what a profile author sees in the inspection is exactly what
/// the reader produces.
/// </remarks>
internal sealed class PdfLineInterpreter
{
    /// <summary>Font sizes come out of matrix arithmetic; 13.9999 must still count as 14.</summary>
    private const double FontSizeSlack = 0.05;

    private readonly PdfProfile _profile;
    private readonly string _fileName;
    private readonly Regex _row;
    private readonly Regex? _section;
    private readonly Regex? _block;
    private readonly IReadOnlyList<Regex> _ignore;
    private readonly IReadOnlyList<Regex> _skip;
    private readonly IReadOnlyList<string> _rowGroups;

    private string? _sectionText;
    private string? _blockText;

    public PdfLineInterpreter(PdfProfile profile, string fileName)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        _profile = profile;
        _fileName = fileName;
        _row = ProfileRegex.Create(profile.Row.Pattern);
        _section = profile.Section is { } section ? ProfileRegex.Create(section.Pattern) : null;
        _block = profile.Block is { } block ? ProfileRegex.Create(block.Pattern) : null;
        _ignore = profile.Ignore.Select(ProfileRegex.Create).ToList();
        _skip = profile.Skip.Select(ProfileRegex.Create).ToList();
        _rowGroups = _row.GetGroupNames().Where(g => !int.TryParse(g, out _)).ToList();
    }

    public PdfLineOutcome Interpret(PdfLine line)
    {
        ArgumentNullException.ThrowIfNull(line);

        if (_ignore.Any(r => IsMatch(r, line, "ignore")))
        {
            return PdfLineOutcome.Of(PdfLineRole.Ignored);
        }

        if (MatchHeader(_profile.Section, _section, line, "section.pattern") is { } sectionText)
        {
            _sectionText = sectionText;
            _blockText = null;
            return PdfLineOutcome.Of(PdfLineRole.Section, Fields(_profile.SectionField, sectionText));
        }

        if (MatchHeader(_profile.Block, _block, line, "block.pattern") is { } blockText)
        {
            _blockText = blockText;
            return PdfLineOutcome.Of(PdfLineRole.Block, Fields(_profile.Block!.Field!, blockText));
        }

        var match = Match(_row, line, "row.pattern");
        return match.Success ? InterpretRow(line, match) : PdfLineOutcome.Of(PdfLineRole.Text);
    }

    private PdfLineOutcome InterpretRow(PdfLine line, Match match)
    {
        var source = new SourceRef(_fileName, line.Page, line.Number, line.Text);
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var name in _rowGroups)
        {
            var group = match.Groups[name];
            values[name] = group.Success ? Clean(group.Value) : null;
        }

        // Anchors win over the regex: they exist for rows the pattern alone would split wrongly, such as a row
        // with an empty price cell, where the regex would shift the next number into the empty column.
        foreach (var anchor in _profile.Columns)
        {
            values[anchor.Name] = Clean(line.TextWithin(anchor.MinX, anchor.MaxX));
        }

        // Skip rules come first: subtotal and discontinued lines are not inspected any further, not even their prices.
        var rawCode = values.GetValueOrDefault(PdfRowRule.CodeGroup);
        if (rawCode is not null && _skip.Any(r => IsMatch(r, line, "skip", rawCode)))
        {
            return PdfLineOutcome.Of(
                PdfLineRole.Skipped,
                Printable(values),
                Problem.Info(ProblemCodes.Skipped, $"Code '{rawCode}' matches a skip rule.", source: source));
        }

        var problems = new List<Problem>();
        var prices = ParsePrices(values, source, problems);
        if (problems.Count > 0)
        {
            return new PdfLineOutcome(PdfLineRole.Rejected, Printable(values), null, problems);
        }

        if (prices.Count == 0)
        {
            return PdfLineOutcome.Of(
                PdfLineRole.NoPrice,
                Printable(values),
                Problem.Info(ProblemCodes.NoPrices, "Matched row.pattern but has no price, so it is not an item (photo captions and price-on-request rows look like this).", source: source));
        }

        var code = TextTransforms.Apply(_profile, ItemField.Code, rawCode);
        if (!CatalogKey.TryNormalize(code, out _))
        {
            return new PdfLineOutcome(
                PdfLineRole.Rejected,
                Printable(values),
                null,
                [Problem.Error(ProblemCodes.MissingCode, "A priced row has no product code; check the 'code' group or anchor.", source: source)]);
        }

        var fields = TextFields(values);
        var item = CatalogItem.Create(
            code!,
            _profile.Currency,
            source,
            prices,
            fields.GetValueOrDefault(ItemField.Name),
            fields.GetValueOrDefault(ItemField.Series),
            fields.GetValueOrDefault(ItemField.Type),
            fields.Where(f => ItemField.IsAttribute(f.Key, out _))
                .ToDictionary(f => f.Key[ItemField.AttributePrefix.Length..], f => f.Value, StringComparer.Ordinal));

        var shown = new Dictionary<string, string>(fields, StringComparer.Ordinal) { [ItemField.Code] = item.Code };
        foreach (var (point, amount) in item.Prices)
        {
            shown[ItemField.Price(point)] = Money.ToCanonicalString(amount);
        }

        return new PdfLineOutcome(PdfLineRole.Item, shown, item, []);
    }

    private Dictionary<string, decimal> ParsePrices(Dictionary<string, string?> values, SourceRef source, List<Problem> problems)
    {
        var prices = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var currency = _profile.Currency.Trim();
        foreach (var (group, point) in _profile.Row.Prices)
        {
            var text = values.GetValueOrDefault(group);
            if (!Money.TryParse(text, _profile.DecimalStyle, _profile.SpaceThousands, out var money, out var error))
            {
                problems.Add(Problem.Error(ProblemCodes.InvalidPrice, $"'{text}' in group '{group}' is not a price: {error}.", source: source));
                continue;
            }

            if (money is not { } value)
            {
                continue;
            }

            if (value.Currency is { } marked && !string.Equals(marked, currency, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add(Problem.Error(ProblemCodes.CurrencyMismatch, $"'{text}' in group '{group}' is in {marked}, the profile reads {currency}.", source: source));
                continue;
            }

            // Two groups feeding one price point is fine for alternatives; two different amounts is a contradiction.
            if (prices.TryGetValue(point, out var existing) && existing != value.Amount)
            {
                problems.Add(Problem.Error(ProblemCodes.InvalidPrice, $"Price point '{point}' was read twice with different amounts ({Money.ToCanonicalString(existing)} and {Money.ToCanonicalString(value.Amount)}).", source: source));
                continue;
            }

            prices[point] = value.Amount;
        }

        return prices;
    }

    /// <summary>
    /// Text fields in increasing precedence: profile defaults, carried section, carried block, the row's own groups.
    /// A more specific source replaces a more general one; transforms run on the final value.
    /// </summary>
    private Dictionary<string, string> TextFields(Dictionary<string, string?> values)
    {
        var raw = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (field, value) in _profile.Defaults)
        {
            raw[field] = value;
        }

        if (_sectionText is not null)
        {
            raw[_profile.SectionField] = _sectionText;
        }

        if (_blockText is not null && _profile.Block?.Field is { } blockField)
        {
            raw[blockField] = _blockText;
        }

        void FromRow(string field, string? value)
        {
            if (value is not null)
            {
                raw[field] = value;
            }
        }

        FromRow(ItemField.Series, values.GetValueOrDefault(ItemField.Series));
        FromRow(ItemField.Name, values.GetValueOrDefault(ItemField.Name) ?? values.GetValueOrDefault("desc"));
        FromRow(ItemField.Type, values.GetValueOrDefault(ItemField.Type));
        foreach (var (group, attribute) in _profile.Row.Attributes)
        {
            FromRow(ItemField.Attribute(attribute), values.GetValueOrDefault(group));
        }

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (field, value) in raw)
        {
            if (Clean(TextTransforms.Apply(_profile, field, value)) is { } final)
            {
                fields[field] = final;
            }
        }

        return fields;
    }

    private string? MatchHeader(PdfHeaderRule? rule, Regex? regex, PdfLine line, string where)
    {
        if (rule is null || regex is null)
        {
            return null;
        }

        if ((rule.MinFontSize is { } min && line.FontSize + FontSizeSlack < min)
            || (rule.MaxFontSize is { } max && line.FontSize - FontSizeSlack > max))
        {
            return null;
        }

        var match = Match(regex, line, where);
        if (!match.Success)
        {
            return null;
        }

        var value = match.Groups["value"] is { Success: true } group ? group.Value : match.Value;
        return Clean(value) ?? string.Empty;
    }

    private Match Match(Regex regex, PdfLine line, string where)
    {
        try
        {
            return regex.Match(line.Text);
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw TimedOut(where, line, ex);
        }
    }

    private bool IsMatch(Regex regex, PdfLine line, string where, string? input = null)
    {
        try
        {
            return regex.IsMatch(input ?? line.Text);
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw TimedOut(where, line, ex);
        }
    }

    // A pattern that backtracks for a second on one line is unusable for a whole price list; this is a profile
    // problem, not a document problem.
    private ProfileException TimedOut(string where, PdfLine line, Exception inner) =>
        new(_profile.Name, [$"{where} took longer than {ProfileRegex.MatchTimeout.TotalSeconds:0}s on page {line.Page} line {line.Number}; simplify the pattern."], inner);

    private static Dictionary<string, string> Fields(string field, string value) =>
        new(StringComparer.Ordinal) { [field] = value };

    private static Dictionary<string, string> Printable(Dictionary<string, string?> values) =>
        values.Where(v => v.Value is not null).ToDictionary(v => v.Key, v => v.Value!, StringComparer.Ordinal);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
