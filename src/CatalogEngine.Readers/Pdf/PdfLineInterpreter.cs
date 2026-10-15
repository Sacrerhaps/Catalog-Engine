using System.Text.RegularExpressions;
using CatalogEngine.Diff;
using CatalogEngine.Profiles;

namespace CatalogEngine.Readers.Pdf;

/// <summary>What a profile made of one line.</summary>
internal enum PdfLineRole
{
    /// <summary>
    /// Matched no rule; ordinary text such as a table heading or a paragraph. Reported when it starts with a code.
    /// </summary>
    Text,

    /// <summary>Matched an ignore pattern.</summary>
    Ignored,

    /// <summary>A section header; its text is carried into the following rows.</summary>
    Section,

    /// <summary>A block header; its text is carried into the following rows until the next section or block.</summary>
    Block,

    /// <summary>An item row.</summary>
    Item,

    /// <summary>
    /// An item row without any price, e.g. "price on request". It is still an item, so the diff sees the product
    /// and flags its missing prices instead of reporting it as removed.
    /// </summary>
    NoPrice,

    /// <summary>An item row whose code matched a skip rule.</summary>
    Skipped,

    /// <summary>A line that looked like a row but could not be read (nothing on it is stored); see the problems.</summary>
    Rejected,
}

/// <param name="Role">How the line was classified.</param>
/// <param name="Fields">Header text or the row's field values (path → text), as they would be stored.</param>
/// <param name="Item">The item, for <see cref="PdfLineRole.Item"/> and <see cref="PdfLineRole.NoPrice"/>.</param>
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

    /// <summary>Alias of the <c>name</c> group.</summary>
    private const string DescGroup = "desc";

    private static readonly IReadOnlyDictionary<string, string> NoFields = new Dictionary<string, string>();

    private readonly PdfProfile _profile;
    private readonly string _fileName;
    private readonly Regex _row;
    private readonly Regex? _section;
    private readonly Regex? _block;
    private readonly IReadOnlyList<Regex> _ignore;
    private readonly IReadOnlyList<Regex> _skip;
    private readonly IReadOnlyList<string> _rowGroups;
    private readonly IReadOnlyList<string> _textGroups;
    private readonly IReadOnlySet<string> _anchorNames;
    private readonly IReadOnlyList<string> _regexTextGroups;
    private readonly IReadOnlyList<string> _regexPriceGroups;
    private readonly PdfCodeShape? _codeShape;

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
        _textGroups = [ItemField.Name, DescGroup, ItemField.Type, ItemField.Series, .. profile.Row.Attributes.Keys];
        _anchorNames = profile.Columns.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);

        // Groups whose regex capture is what the row stores (an anchor of the same name replaces the capture).
        _regexTextGroups = _textGroups.Where(g => _rowGroups.Contains(g) && !_anchorNames.Contains(g)).Distinct().ToList();
        _regexPriceGroups = profile.Row.Prices.Keys.Where(g => _rowGroups.Contains(g) && !_anchorNames.Contains(g)).ToList();
        _codeShape = PdfCodeShape.From(profile);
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
        return match.Success ? InterpretRow(line, match) : InterpretText(line);
    }

    /// <summary>
    /// A line that is not a row. Nothing on it is read, so whatever looks like a row is reported rather than left as
    /// silent text: amounts glued together are an error (a row the pattern could not split), a leading code a warning.
    /// </summary>
    private PdfLineOutcome InterpretText(PdfLine line)
    {
        var source = Source(line);
        var leading = _codeShape?.AtStart(line.Text);
        var key = KeyOf(leading);
        if (key is null)
        {
            leading = null;
        }

        if (PdfGluedPrices.Find(line.Text, _profile.DecimalStyle) is { } glued)
        {
            return new PdfLineOutcome(PdfLineRole.Rejected, NoFields, null, [GluedPrices(glued, key, source)]);
        }

        if (leading is not null)
        {
            return PdfLineOutcome.Of(
                PdfLineRole.Text,
                problems: Problem.Warning(
                    PdfProblemCodes.PossibleRow,
                    $"Line starts with code '{leading}' but does not match row.pattern, so nothing on it was read. If it is a caption or a note, add it to 'ignore'; if it is a row, adjust row.pattern.",
                    key,
                    source));
        }

        return PdfLineOutcome.Of(PdfLineRole.Text);
    }

    private PdfLineOutcome InterpretRow(PdfLine line, Match match)
    {
        var source = Source(line);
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

        var rawCode = values.GetValueOrDefault(PdfRowRule.CodeGroup);
        var key = KeyOf(rawCode);

        // Before anything else, including skip rules: a line holding two rows must not lose the second one because
        // the first is skipped, and must never become one item with the other row's name and prices.
        if (OtherRows(line, match, values) is { Count: > 0 } others)
        {
            return MultipleRows(values, (rawCode ?? "(no code)", key), others, source);
        }

        // Skip rules come next: subtotal and discontinued lines are not inspected any further, not even their prices.
        if (rawCode is not null && _skip.Any(r => IsMatch(r, line, "skip", rawCode)))
        {
            return PdfLineOutcome.Of(
                PdfLineRole.Skipped,
                Printable(values),
                Problem.Info(ProblemCodes.Skipped, $"Code '{rawCode}' matches a skip rule.", key, source));
        }

        if (PdfGluedPrices.Find(line.Text, _profile.DecimalStyle) is { } glued)
        {
            return new PdfLineOutcome(PdfLineRole.Rejected, Printable(values), null, [GluedPrices(glued, key, source)]);
        }

        if (key is null)
        {
            // A price without a code cannot be published; a row with neither usually means a misplaced anchor.
            var priced = _profile.Row.Prices.Keys.Any(g => HasPriceText(values.GetValueOrDefault(g)));
            var problem = priced
                ? Problem.Error(ProblemCodes.MissingCode, "A row with a price has no product code, so it was not read; check the 'code' group or anchor.", source: source)
                : Problem.Warning(ProblemCodes.MissingCode, "Matched row.pattern but has neither a product code nor a price, so it was not read; check the 'code' group or anchor.", source: source);
            return new PdfLineOutcome(PdfLineRole.Rejected, Printable(values), null, [problem]);
        }

        var problems = new List<Problem>();
        var prices = ParsePrices(values, key, source, problems);
        if (problems.Count > 0)
        {
            return new PdfLineOutcome(PdfLineRole.Rejected, Printable(values), null, problems);
        }

        var code = TextTransforms.Apply(_profile, ItemField.Code, rawCode);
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

        // Like the tabular readers: a row without prices is kept, so the diff flags its prices as missing instead of
        // reporting a "price on request" product as removed.
        if (prices.Count == 0)
        {
            return new PdfLineOutcome(
                PdfLineRole.NoPrice,
                shown,
                item,
                [Problem.Warning(ProblemCodes.NoPrices, $"'{item.Code}' has no price; it is read without prices, which the diff flags. If the row does show prices, check the price groups or anchors.", key, source)]);
        }

        return new PdfLineOutcome(PdfLineRole.Item, shown, item, []);
    }

    /// <summary>
    /// Other rows on the line of a matched row. Found when the row pattern matches again from a word after the match
    /// or beyond the anchored table; when a code-shaped word sits in text no field reads; when a code-shaped word sits
    /// in a captured text field such as the name (with <see cref="PdfRowRule.AllowCodesInText"/>, only when the text
    /// before it is a complete row); and when the text up to a word of a text field is a complete row with several
    /// prices, which catches a second row whatever its code looks like, or without any code.
    /// </summary>
    /// <remarks>
    /// Text no field reads is everything outside the match, and inside it everything outside the captures the row
    /// stores and outside every column anchor: a pattern ending in ".*" consumes text it never reads.
    /// </remarks>
    private List<(string Code, string? Key)> OtherRows(PdfLine line, Match match, Dictionary<string, string?> values)
    {
        var text = line.Text;
        var words = WordSpans(line);
        var read = ReadMask(text, words, match);
        var found = new List<(string Code, string? Key)>();
        var cells = Cells(match).Count;

        // The row pattern can match a second row after the first one, or, with anchors, in words beyond the table the
        // anchors describe. The pattern may only recognise the start of a row ("^NW \d{2}\b"), and the second row's
        // code group is then unknown: its text is reported without a key.
        var beyondTable = BeyondAnchoredTable(words);
        for (var start = match.Index + 1; start < text.Length; start++)
        {
            if (!char.IsWhiteSpace(text[start - 1]) || char.IsWhiteSpace(text[start])
                || (start < match.Index + match.Length && !beyondTable.Contains(start)))
            {
                continue;
            }

            var again = Match(_row, line, "row.pattern", start);
            if (again.Success && again.Index == start)
            {
                found.Add(again.Groups[PdfRowRule.CodeGroup] is { Success: true } code && KeyOf(code.Value) is { } key
                    ? (code.Value.Trim(), key)
                    : (again.Value.Trim() is { Length: > 0 } recognised ? recognised : text[start..].Split((char[]?)null, 2)[0], null));
                start += Math.Max(again.Length, 1) - 1;
            }
        }

        if (_codeShape is not null)
        {
            void AddCodes(string? part)
            {
                foreach (var (_, candidate) in _codeShape.Locate(part ?? string.Empty))
                {
                    if (KeyOf(candidate) is { } key)
                    {
                        found.Add((candidate.Trim(), key));
                    }
                }
            }

            foreach (var run in Runs(text, read))
            {
                AddCodes(run);
            }

            if (!_profile.Row.AllowCodesInText)
            {
                foreach (var field in _textGroups)
                {
                    AddCodes(values.GetValueOrDefault(field));
                }
            }
            else
            {
                // A code in a name is allowed ("sold with NW 02", or a dimension under numeric codes), except where the
                // text before it is already a complete row: then it starts the next row.
                foreach (var capture in TextSpans(match))
                {
                    foreach (var (index, candidate) in _codeShape.Locate(capture.Value))
                    {
                        var at = capture.Index + index;
                        if (KeyOf(candidate) is { } key && CompleteRowBefore(line, match, [EndOfPreviousWord(text, at)], Math.Max(1, cells)) is not null)
                        {
                            found.Add((candidate.Trim(), key));
                        }
                    }
                }
            }
        }

        if (found.Count == 0 && CompleteRowBefore(line, match, WordEnds(text, TextSpans(match)), Math.Max(2, cells)) is { } rest)
        {
            found.Add(_codeShape?.AtStart(rest) is { } code && KeyOf(code) is { } key ? (code.Trim(), key) : (rest, null));
        }

        return found.DistinctBy(f => f.Key ?? f.Code, StringComparer.Ordinal).ToList();
    }

    /// <summary>Where each word of the line starts in its text; words the text does not hold in order are left out.</summary>
    private static List<(int Index, PdfWord Word)> WordSpans(PdfLine line)
    {
        var spans = new List<(int Index, PdfWord Word)>();
        var offset = 0;
        foreach (var word in line.Words)
        {
            var at = line.Text.IndexOf(word.Text, offset, StringComparison.Ordinal);
            if (at < 0)
            {
                break;
            }

            spans.Add((at, word));
            offset = at + word.Text.Length;
        }

        return spans;
    }

    /// <summary>Which characters of the line a field of the row reads: the stored captures and the anchored words.</summary>
    private bool[] ReadMask(string text, List<(int Index, PdfWord Word)> words, Match match)
    {
        var read = new bool[text.Length];
        foreach (var name in _rowGroups.Where(g => !_anchorNames.Contains(g)))
        {
            foreach (Capture capture in match.Groups[name].Captures)
            {
                Array.Fill(read, true, capture.Index, capture.Length);
            }
        }

        foreach (var (index, word) in words.Where(w => _profile.Columns.Any(a => a.Contains(w.Word.Center))))
        {
            Array.Fill(read, true, index, word.Text.Length);
        }

        return read;
    }

    /// <summary>
    /// Start positions of the words left or right of every column anchor. Anchors describe one table, so a word beyond
    /// them belongs to something else, such as a second table printed beside the first. Empty without anchors.
    /// </summary>
    private HashSet<int> BeyondAnchoredTable(List<(int Index, PdfWord Word)> words)
    {
        if (_profile.Columns.Count == 0)
        {
            return [];
        }

        var left = _profile.Columns.Min(a => a.MinX);
        var right = _profile.Columns.Max(a => a.MaxX);
        return words.Where(w => w.Word.Center < left || w.Word.Center >= right).Select(w => w.Index).ToHashSet();
    }

    /// <summary>The runs of <paramref name="text"/> that are not read.</summary>
    private static List<string> Runs(string text, bool[] read)
    {
        var runs = new List<string>();
        for (var i = 0; i < text.Length; i++)
        {
            if (read[i])
            {
                continue;
            }

            var start = i;
            while (i < text.Length && !read[i])
            {
                i++;
            }

            runs.Add(text[start..i]);
        }

        return runs;
    }

    /// <summary>The non-empty captures of the regex text groups (name, desc, type, series, attributes) the row stores.</summary>
    private List<Group> TextSpans(Match match) =>
        _regexTextGroups.Select(g => match.Groups[g]).Where(g => g.Success && g.Length > 0).ToList();

    /// <summary>The non-empty captures of the regex price groups the row stores.</summary>
    private List<Group> Cells(Match match) =>
        _regexPriceGroups.Select(g => match.Groups[g]).Where(g => g.Success && !string.IsNullOrWhiteSpace(g.Value)).ToList();

    /// <summary>Every position inside <paramref name="spans"/> where a word ends.</summary>
    private static IEnumerable<int> WordEnds(string text, List<Group> spans)
    {
        foreach (var span in spans)
        {
            for (var cut = span.Index + 1; cut <= span.Index + span.Length; cut++)
            {
                if (!char.IsWhiteSpace(text[cut - 1]) && (cut == text.Length || char.IsWhiteSpace(text[cut])))
                {
                    yield return cut;
                }
            }
        }
    }

    private static int EndOfPreviousWord(string text, int index)
    {
        while (index > 0 && char.IsWhiteSpace(text[index - 1]))
        {
            index--;
        }

        return index;
    }

    /// <summary>
    /// The rest of the line when the text from the start of the match up to one of <paramref name="cuts"/> is a
    /// complete row by itself, with at least <paramref name="minCells"/> price cells, all of them inside the match's
    /// text fields: the name then holds a whole row's prices, and what follows them is another row. Null otherwise.
    /// </summary>
    /// <remarks>
    /// Called with at least two cells for every word end, because a single number in a name ("Desk 1600 mm") cannot
    /// be told from a one-price row; and with one cell right before a code-shaped word. Rows whose prices come from
    /// anchors are not checked this way: their price cells are chosen by position.
    /// </remarks>
    private string? CompleteRowBefore(PdfLine line, Match match, IEnumerable<int> cuts, int minCells)
    {
        if (_regexPriceGroups.Count == 0)
        {
            return null;
        }

        var text = line.Text;
        var spans = TextSpans(match);
        foreach (var cut in cuts.Where(c => c > match.Index))
        {
            var prefix = Match(_row, line, "row.pattern", match.Index, cut - match.Index);
            if (!prefix.Success || prefix.Index != match.Index)
            {
                continue;
            }

            var prefixCells = Cells(prefix);
            if (prefixCells.Count >= minCells
                && prefixCells.All(c => spans.Any(s => c.Index >= s.Index && c.Index + c.Length <= s.Index + s.Length))
                && text[cut..].Trim() is { Length: > 0 } rest)
            {
                return rest;
            }
        }

        return null;
    }

    /// <summary>One error per code on the line, each with its key, so every product involved can be traced.</summary>
    private static PdfLineOutcome MultipleRows(
        Dictionary<string, string?> values, (string Code, string? Key) first, List<(string Code, string? Key)> others, SourceRef source)
    {
        List<(string Code, string? Key)> rows = [first, .. others];
        var names = rows.Select(r => $"'{r.Code}'").ToList();
        var message = $"The line holds more than one row ({string.Join(", ", names[..^1])} and {names[^1]}), so none of it was read: "
            + "the rows' names and prices cannot be told apart. Price tables printed side by side need 'regions'. If a name "
            + "really contains a code, make the 'code' group in row.pattern more specific, or set row.allowCodesInText; if it "
            + "contains numbers shaped like a row's prices, make the price groups more specific or use price anchors.";
        var problems = rows
            .DistinctBy(r => r.Key ?? r.Code, StringComparer.Ordinal)
            .Select(r => Problem.Error(PdfProblemCodes.MultipleRowsInLine, message, r.Key, source))
            .ToList();
        return new PdfLineOutcome(PdfLineRole.Rejected, Printable(values), null, problems);
    }

    private static Problem GluedPrices(string word, string? key, SourceRef source) =>
        Problem.Error(
            PdfProblemCodes.GluedPrices,
            $"'{word}' is several prices printed without a gap, so the row's cells cannot be assigned to price points and the line was not read. Fix the source, or set price anchors ('columns') if the cells are apart on the page.",
            key,
            source);

    /// <summary>The key of a raw code after the profile's code transforms; null when there is no usable code.</summary>
    private string? KeyOf(string? rawCode) =>
        rawCode is not null && CatalogKey.TryNormalize(TextTransforms.Apply(_profile, ItemField.Code, rawCode), out var key) ? key : null;

    /// <summary>True when the text is something other than an explicit "no price" (empty, "-"), valid or not.</summary>
    private bool HasPriceText(string? text) =>
        text is not null && !(Money.TryParse(text, _profile.DecimalStyle, out var value) && value is null);

    private SourceRef Source(PdfLine line) => new(_fileName, line.Page, line.Number, line.Text);

    private Dictionary<string, decimal> ParsePrices(Dictionary<string, string?> values, string key, SourceRef source, List<Problem> problems)
    {
        var prices = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var currency = _profile.Currency.Trim();
        foreach (var (group, point) in _profile.Row.Prices)
        {
            var text = values.GetValueOrDefault(group);
            if (!Money.TryParse(text, _profile.DecimalStyle, _profile.SpaceThousands, out var money, out var error))
            {
                problems.Add(Problem.Error(ProblemCodes.InvalidPrice, $"'{text}' in group '{group}' is not a price: {error}.", key, source));
                continue;
            }

            if (money is not { } value)
            {
                continue;
            }

            if (value.Currency is { } marked && !string.Equals(marked, currency, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add(Problem.Error(ProblemCodes.CurrencyMismatch, $"'{text}' in group '{group}' is in {marked}, the profile reads {currency}.", key, source));
                continue;
            }

            // Two groups feeding one price point is fine for alternatives; two different amounts is a contradiction.
            if (prices.TryGetValue(point, out var existing) && existing != value.Amount)
            {
                problems.Add(Problem.Error(ProblemCodes.InvalidPrice, $"Price point '{point}' was read twice with different amounts ({Money.ToCanonicalString(existing)} and {Money.ToCanonicalString(value.Amount)}).", key, source));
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
        FromRow(ItemField.Name, values.GetValueOrDefault(ItemField.Name) ?? values.GetValueOrDefault(DescGroup));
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

    private Match Match(Regex regex, PdfLine line, string where, int start = 0, int? length = null)
    {
        try
        {
            // The (beginning, length) overload treats that part of the line as the whole input, so '^' and '$'
            // anchor at its ends.
            return regex.Match(line.Text, start, length ?? line.Text.Length - start);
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
