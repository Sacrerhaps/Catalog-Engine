using System.Text.RegularExpressions;
using CatalogEngine.Diff;
using CatalogEngine.Profiles;
using CatalogEngine.Reading;

namespace CatalogEngine.Readers.Tabular;

/// <summary>
/// Turns a header row and data rows into catalog items according to a <see cref="TabularProfile"/>.
/// </summary>
/// <remarks>
/// The Excel and CSV readers only produce cells. Every rule about columns, codes, prices and problems lives here, so
/// a price list behaves the same whether the supplier sent it as a workbook or exported it as text.
/// </remarks>
internal sealed class TabularBinder
{
    private const int MaxHeadersInMessage = 40;

    private readonly TabularProfile _profile;
    private readonly string _fileName;
    private readonly int _headerRow;
    private readonly CatalogSnapshotBuilder _builder;
    private readonly BoundColumn _code;
    private readonly IReadOnlyList<BoundColumn> _columns;
    private readonly IReadOnlyList<BoundColumn> _prices;
    private readonly IReadOnlyList<BoundColumn> _texts;
    private readonly IReadOnlyList<(string Pattern, Regex Regex)> _skip;
    private readonly string _currency;
    private readonly IReadOnlyList<string> _headers;
    private readonly int _namedWidth;
    private readonly List<Rounding> _roundings = [];
    private readonly List<string> _uncheckedCurrencyCells = [];
    private int _itemCount;

    private TabularBinder(TabularProfile profile, string fileName, int headerRow, IReadOnlyList<string> headers, IReadOnlyList<BoundColumn> columns, CatalogSnapshotBuilder builder)
    {
        _profile = profile;
        _fileName = fileName;
        _headerRow = headerRow;
        _headers = headers;
        _namedWidth = headers.Select((text, index) => string.IsNullOrWhiteSpace(text) ? 0 : index + 1).DefaultIfEmpty(0).Max();
        _builder = builder;
        _columns = columns;
        _code = columns.Single(c => c.Field == ItemField.Code);
        _prices = columns.Where(c => c.Point is not null).ToList();
        _texts = columns.Where(c => c.Field != ItemField.Code && c.Point is null).ToList();
        _skip = profile.Skip.Select(p => (p, ProfileRegex.Create(p))).ToList();
        _currency = profile.Currency.Trim().ToUpperInvariant();
    }

    /// <summary>
    /// Matches every column the profile names against <paramref name="headers"/>. Reports each missing or ambiguous
    /// column as a <see cref="ProblemCodes.LayoutMismatch"/> error and returns null when there is any, because rows
    /// read with a partial column map would look complete while silently missing a field.
    /// </summary>
    public static TabularBinder? Create(
        TabularProfile profile,
        string fileName,
        int headerRow,
        IReadOnlyList<string> headers,
        CatalogSnapshotBuilder builder)
    {
        var byHeader = headers
            .Select((text, index) => (Key: HeaderText.Normalize(text), Index: index))
            .Where(h => h.Key.Length > 0)
            .ToLookup(h => h.Key, h => h.Index, StringComparer.Ordinal);
        var source = new SourceRef(fileName, Row: headerRow, RawText: JoinCells(headers));

        var columns = new List<BoundColumn>();
        var complete = true;
        foreach (var (field, header) in RequestedColumns(profile.Columns))
        {
            var matches = byHeader[HeaderText.Normalize(header)].ToList();
            if (matches.Count == 1)
            {
                columns.Add(new BoundColumn(field, header, matches[0]));
                continue;
            }

            complete = false;
            var message = matches.Count == 0
                ? $"Column '{header}' ({field}) was not found in header row {headerRow}. Headers found: {DescribeHeaders(headers)}."
                : $"Column '{header}' ({field}) is ambiguous: columns {string.Join(", ", matches.Select(HeaderText.ColumnName))} of header row {headerRow} all match it. Rename one of them or use another header row.";
            builder.AddProblem(Problem.Error(ProblemCodes.LayoutMismatch, message, source: source));
        }

        return complete ? new TabularBinder(profile, fileName, headerRow, headers, columns, builder) : null;
    }

    /// <summary>The profile as a validated tabular profile, or a <see cref="ProfileException"/> explaining why not.</summary>
    public static TabularProfile RequireProfile(CatalogProfile profile, string fileName)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile is not TabularProfile tabular)
        {
            throw new ProfileException(profile.Name, [$"'{fileName}' needs a tabular profile, not a {profile.Kind} profile."]);
        }

        // Profiles built in code skip the loader, so validate here too: a header row of 0 must not read garbage.
        var errors = tabular.Validate();
        return errors.Count == 0 ? tabular : throw new ProfileException(profile.Name, errors);
    }

    /// <summary>Every (field path, header) pair the profile asks for, code first, prices and attributes in profile order.</summary>
    public static IEnumerable<(string Field, string Header)> RequestedColumns(TabularColumns columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        yield return (ItemField.Code, columns.Code);
        if (columns.Series is not null)
        {
            yield return (ItemField.Series, columns.Series);
        }

        if (columns.Name is not null)
        {
            yield return (ItemField.Name, columns.Name);
        }

        if (columns.Type is not null)
        {
            yield return (ItemField.Type, columns.Type);
        }

        foreach (var (point, header) in columns.Prices)
        {
            yield return (ItemField.Price(point), header);
        }

        foreach (var (attribute, header) in columns.Attributes)
        {
            yield return (ItemField.Attribute(attribute), header);
        }
    }

    /// <summary>Row text for provenance: cell texts joined with " | ", trailing empty cells dropped.</summary>
    public static string JoinCells(IEnumerable<string> cells)
    {
        var list = cells.Select(c => c.ReplaceLineEndings(" ")).ToList();
        var count = list.FindLastIndex(c => !string.IsNullOrWhiteSpace(c)) + 1;
        return string.Join(" | ", list.Take(count));
    }

    public void Read(TabularRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        // Blank rows, notes in unmapped columns and decoration are layout, not data.
        if (_columns.All(c => row[c.Index].IsBlank))
        {
            return;
        }

        var source = new SourceRef(_fileName, Row: row.Number, RawText: row.RawText);
        var codeCell = row[_code.Index];
        if (codeCell.IsError)
        {
            _builder.AddProblem(Problem.Error(
                ProblemCodes.MissingCode,
                $"Row {row.Number}: the code in {_code.Describe()} shows {codeCell.Text}; the row was not read.",
                source: source));
            return;
        }

        var rawCode = codeCell.Text.Trim();
        if (rawCode.Length > 0 && FindSkipRule(rawCode) is { } rule)
        {
            _builder.AddProblem(Problem.Info(ProblemCodes.Skipped, $"Row {row.Number}: '{rawCode}' matches skip rule '{rule}'.", source: source));
            return;
        }

        if (FieldCountProblem(row, source) is { } misaligned)
        {
            _builder.AddProblem(misaligned);
            return;
        }

        var code = TextTransforms.Apply(_profile, ItemField.Code, rawCode);
        if (!CatalogKey.TryNormalize(code, out var key))
        {
            // Section titles and notes have no code and no price; a price without a code is worth a look.
            if (_prices.Any(p => !row[p.Index].IsBlank))
            {
                _builder.AddProblem(Problem.Warning(ProblemCodes.MissingCode, $"Row {row.Number} has a price but no product code; it was not read.", source: source));
            }

            return;
        }

        var prices = ReadPrices(row, key, source, out var priceProblems);
        if (prices.Count == 0 && priceProblems == 0)
        {
            _builder.AddProblem(Problem.Warning(
                ProblemCodes.NoPrices,
                $"Row {row.Number}: '{code}' has no price in any price column; it is read without prices, which the diff flags.",
                key,
                source));
        }

        var texts = ReadTexts(row, key, source);
        _builder.AddItem(new CatalogItem
        {
            Key = key,
            Code = code!,
            Series = texts.GetValueOrDefault(ItemField.Series),
            Name = texts.GetValueOrDefault(ItemField.Name),
            Type = texts.GetValueOrDefault(ItemField.Type),
            Attributes = texts
                .Where(t => ItemField.IsAttribute(t.Key, out _))
                .ToDictionary(t => t.Key[ItemField.AttributePrefix.Length..], t => t.Value, StringComparer.Ordinal),
            Prices = prices,
            Currency = _currency,
            Source = source,
        });
        _itemCount++;
    }

    /// <summary>
    /// Call after the last row. An empty result is an error: diffed, it would remove every product. Rounded prices and
    /// unchecked currencies are reported once for the whole read, with examples.
    /// </summary>
    public void Complete()
    {
        const int MaxExamples = 5;
        if (_roundings.Count > 0)
        {
            // Roundings that changed the price on screen first: they are the examples worth a look.
            var visible = _roundings.Any(r => r.ChangedShownPrice);
            var examples = string.Join(", ", _roundings.OrderByDescending(r => r.ChangedShownPrice).Take(MaxExamples).Select(r => r.ToString()));
            var message = $"{_roundings.Count} price cell(s) stored more decimals than their number format shows (in General format: than {_currency} has) and were read as rounded (e.g. {examples}).";
            _builder.AddProblem(visible
                ? Problem.Warning(TabularProblemCodes.PriceRounded, message + $" For some of them the sheet shows a different price: a format that hides cents, or General format showing more decimals than {_currency} has. Check that the price read is the real one.", source: new SourceRef(_fileName))
                : Problem.Info(TabularProblemCodes.PriceRounded, message, source: new SourceRef(_fileName)));
        }

        if (_uncheckedCurrencyCells.Count > 0)
        {
            var cells = string.Join(", ", _uncheckedCurrencyCells.Take(MaxExamples)) + (_uncheckedCurrencyCells.Count > MaxExamples ? ", ..." : string.Empty);
            _builder.AddProblem(Problem.Warning(
                TabularProblemCodes.CurrencyUnchecked,
                $"{_uncheckedCurrencyCells.Count} price cell(s) use a built-in currency format, whose symbol depends on the computer that opens the file, so their currency could not be checked against the profile's {_currency} ({cells}). Give them a format with an explicit currency to have it checked.",
                source: new SourceRef(_fileName)));
        }

        if (_itemCount == 0)
        {
            _builder.AddProblem(Problem.Error(
                ProblemCodes.LayoutMismatch,
                $"No items were read below header row {_headerRow}. An empty price list would remove every product from the target; check sheet, headerRow and skip rules.",
                source: new SourceRef(_fileName, Row: _headerRow)));
        }
    }

    /// <summary>
    /// A row must have as many fields as the header. Only delimited text can differ (a workbook row always spans the
    /// header): one field too many is usually a delimiter inside an unquoted value ("1,250.00"), one too few a
    /// missing field, and both shift every column after the fault, so the row's values cannot be trusted. Empty
    /// trailing fields and header columns without a title are allowed, since they hold no data.
    /// </summary>
    private Problem? FieldCountProblem(TabularRow row, SourceRef source)
    {
        var count = row.Cells.Count;
        var extra = count > _headers.Count && row.Cells.Skip(_headers.Count).Any(c => !c.IsBlank);
        var missing = count < _namedWidth;
        if (!extra && !missing)
        {
            return null;
        }

        var lastFilled = row.Cells.Select((cell, index) => cell.IsBlank ? 0 : index + 1).Max();
        var shown = extra ? lastFilled : count;
        var detail = extra
            ? $"values past the last column ('{_headers[_namedWidth - 1]}'), as when a delimiter inside an unquoted value such as \"1,250.00\" splits it"
            : $"the row ends before column {HeaderText.ColumnName(count)} '{_headers[count]}', as when a field is missing";
        var key = CatalogKey.TryNormalize(TextTransforms.Apply(_profile, ItemField.Code, row[_code.Index].Text.Trim()), out var k) ? k : null;
        return Problem.Error(
            TabularProblemCodes.FieldCount,
            $"Row {row.Number} has {shown} fields but header row {_headerRow} has {(extra ? _headers.Count : _namedWidth)}: {detail}. Every column after the fault would be shifted, so the row was not read; quote the value or fix the row.",
            key,
            source);
    }

    private Dictionary<string, decimal> ReadPrices(TabularRow row, string key, SourceRef source, out int problems)
    {
        var prices = new Dictionary<string, decimal>(StringComparer.Ordinal);
        problems = 0;
        foreach (var column in _prices)
        {
            var cell = row[column.Index];
            if (cell.IsBlank)
            {
                continue;
            }

            var amount = ParsePrice(cell, $"{HeaderText.ColumnName(column.Index)}{row.Number}", out var error);
            if (error is not null)
            {
                problems++;
                _builder.AddProblem(Problem.Error(
                    error.Value.Code,
                    $"Row {row.Number}, {column.Describe()}: '{cell.Text.Trim()}' {error.Value.Reason}.",
                    key,
                    source with { RawText = cell.Text }));
            }
            else if (amount is { } value)
            {
                prices[column.Point!] = value;
            }
        }

        return prices;
    }

    private decimal? ParsePrice(TabularCell cell, string address, out (string Code, string Reason)? error)
    {
        error = null;
        if (cell.IsError)
        {
            error = (ProblemCodes.InvalidPrice, "is a spreadsheet error, not a price");
            return null;
        }

        if (cell.Format is { } format && FormatError(format) is { } formatError)
        {
            error = formatError;
            return null;
        }

        if (cell.Number is { } number)
        {
            if (number < 0)
            {
                error = (ProblemCodes.InvalidPrice, "is negative");
                return null;
            }

            if (cell.Format is { LocalCurrency: true })
            {
                _uncheckedCurrencyCells.Add(address);
            }

            return RoundAsDisplayed(number, cell.Format, address);
        }

        if (!Money.TryParse(cell.Text, _profile.DecimalStyle, _profile.SpaceThousands, out var money, out var reason))
        {
            error = (ProblemCodes.InvalidPrice, $"is not a price ({reason})");
            return null;
        }

        if (money is { Currency: { } currency } && currency != _currency)
        {
            error = (ProblemCodes.CurrencyMismatch, $"is in {currency}, but the profile reads {_currency}");
            return null;
        }

        // Null means an explicit "no price" such as "-", which is not the same as zero.
        return money?.Amount;
    }

    /// <summary>
    /// What a spreadsheet number format rules out: percentages and dates are not prices, and a currency other than
    /// the profile's (or one that cannot be identified) must not be published as the profile's currency.
    /// </summary>
    private (string Code, string Reason)? FormatError(CellNumberFormat format) => format switch
    {
        { Kind: NumberFormatKind.Percent } => (ProblemCodes.InvalidPrice, $"is formatted as a percentage ('{format.Code}'), not a price"),
        { Kind: NumberFormatKind.DateTime } => (ProblemCodes.InvalidPrice, $"is formatted as a date or time ('{format.Code}'), not a price"),
        { CurrencyProblem: { } problem } => (ProblemCodes.CurrencyMismatch, $"has a number format that {problem} ('{format.Code}'), so its currency cannot be checked against the profile's {_currency}"),
        { CurrencyCodes.Count: > 0 } when !format.CurrencyCodes.Contains(_currency) => (ProblemCodes.CurrencyMismatch, $"is formatted in {format.DescribeCurrency()} ('{format.Code}'), but the profile reads {_currency}"),
        _ => null,
    };

    /// <summary>
    /// A stored number can carry more precision than anyone saw: a formula result shown as 792.03 is stored as
    /// 792.033644859813. The price is what the cell displays, so it is rounded to the format's decimals, or to the
    /// currency's minor unit when the format does not fix them (General), since no price list charges fractions of a
    /// cent. Every rounding is reported in <see cref="Complete"/>.
    /// </summary>
    private decimal RoundAsDisplayed(decimal number, CellNumberFormat? format, string address)
    {
        var minorUnits = Money.MinorUnits(_currency);
        var shown = format?.Decimals;
        var rounded = Math.Round(number, Math.Min(shown ?? minorUnits, 28), MidpointRounding.AwayFromZero);
        if (rounded != number)
        {
            // Rounding to the shown decimals only drops what nobody saw, unless the format hides cents. General
            // shows the extra decimals, so rounding there always changes the price on screen.
            var changedShownPrice = shown is null || Math.Round(number, minorUnits, MidpointRounding.AwayFromZero) != rounded;
            _roundings.Add(new Rounding(address, number, rounded, changedShownPrice));
        }

        return rounded;
    }

    /// <summary>
    /// Text fields by path. A non-blank cell wins over the profile default for the same field (as in the PDF reader);
    /// transforms run on whichever value is used.
    /// </summary>
    private Dictionary<string, string> ReadTexts(TabularRow row, string key, SourceRef source)
    {
        var raw = new Dictionary<string, string>(_profile.Defaults.ToDictionary(), StringComparer.Ordinal);
        foreach (var column in _texts)
        {
            var cell = row[column.Index];
            if (cell.IsError)
            {
                _builder.AddProblem(Problem.Warning(
                    TabularProblemCodes.CellError,
                    $"Row {row.Number}, {column.Describe()}: the cell shows {cell.Text}; {column.Field} was left empty.",
                    key,
                    source with { RawText = cell.Text }));
                raw.Remove(column.Field);
            }
            else if (!cell.IsBlank)
            {
                raw[column.Field] = cell.Text;
            }
        }

        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (field, text) in raw)
        {
            if (TextTransforms.Apply(_profile, field, text) is { } value && !string.IsNullOrWhiteSpace(value))
            {
                texts[field] = value;
            }
        }

        return texts;
    }

    private string? FindSkipRule(string rawCode)
    {
        foreach (var (pattern, regex) in _skip)
        {
            try
            {
                if (regex.IsMatch(rawCode))
                {
                    return pattern;
                }
            }
            catch (RegexMatchTimeoutException ex)
            {
                throw new ProfileException(_profile.Name, [$"skip rule '{pattern}' timed out on '{rawCode}'; simplify the pattern."], ex);
            }
        }

        return null;
    }

    private static string DescribeHeaders(IReadOnlyList<string> headers)
    {
        var found = headers
            .Select((text, index) => (Text: text.ReplaceLineEndings(" ").Trim(), Index: index))
            .Where(h => h.Text.Length > 0)
            .Select(h => $"{HeaderText.ColumnName(h.Index)} '{h.Text}'")
            .ToList();
        if (found.Count == 0)
        {
            return "none (the row is empty)";
        }

        var shown = string.Join(", ", found.Take(MaxHeadersInMessage));
        return found.Count > MaxHeadersInMessage ? $"{shown} and {found.Count - MaxHeadersInMessage} more" : shown;
    }

    /// <summary>A rounded price; <c>ChangedShownPrice</c> when the sheet displayed something else than what was read.</summary>
    private sealed record Rounding(string Address, decimal Stored, decimal Read, bool ChangedShownPrice)
    {
        public override string ToString() => $"{Address} {Money.ToCanonicalString(Stored)} → {Money.ToCanonicalString(Read)}";
    }

    private sealed record BoundColumn(string Field, string Header, int Index)
    {
        /// <summary>The price point for price columns, otherwise null.</summary>
        public string? Point => ItemField.IsPrice(Field, out var point) ? point : null;

        public string Describe() => $"column {HeaderText.ColumnName(Index)} '{Header}'";
    }
}
