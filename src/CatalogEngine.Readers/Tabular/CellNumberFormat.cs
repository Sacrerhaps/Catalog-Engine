using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace CatalogEngine.Readers.Tabular;

/// <summary>What a number format says about the value it displays, as far as prices are concerned.</summary>
internal enum NumberFormatKind
{
    /// <summary>"General", text, scientific or fraction formats: the displayed decimals are not fixed.</summary>
    General,

    /// <summary>A number with a fixed count of decimals.</summary>
    Fixed,

    /// <summary>The value is shown multiplied by 100 with a '%' sign.</summary>
    Percent,

    /// <summary>The value is shown as a date or a time.</summary>
    DateTime,
}

/// <summary>
/// The parts of an Excel number format that decide whether a numeric cell can be read as a price: its kind, how
/// many decimals it shows and which currency it names.
/// </summary>
/// <remarks>
/// A spreadsheet stores 1250 and shows "1.250,00 €": the stored number is exact, but the currency and the rounding
/// the supplier saw only exist in the format. Without reading the format, a euro price would be published as
/// lira, a percentage as a price of 0.5, and a formula result with 15 significant digits would differ from the
/// two decimals on screen.
/// </remarks>
/// <param name="Code">The format code, for messages.</param>
/// <param name="Kind">How the value is displayed.</param>
/// <param name="Decimals">Decimals shown by a <see cref="NumberFormatKind.Fixed"/> or percent format, else null.</param>
/// <param name="CurrencyProblem">Why the format's currency cannot be identified, if it cannot.</param>
/// <param name="LocalCurrency">A built-in currency format whose symbol depends on the computer opening the file.</param>
internal sealed record CellNumberFormat(
    string Code,
    NumberFormatKind Kind,
    int? Decimals,
    string? CurrencyProblem = null,
    bool LocalCurrency = false)
{
    public static CellNumberFormat General { get; } = new("General", NumberFormatKind.General, null);

    /// <summary>
    /// The ISO 4217 currencies the format can mean: one for a symbol, a code or an unambiguous word ("€", "USD",
    /// "Euro"), several for a word that several currencies share ("Dollar"), none when the format names no currency.
    /// </summary>
    public IReadOnlySet<string> CurrencyCodes { get; init; } = FrozenSet<string>.Empty;

    /// <summary>How the format names its currency ("€", "EURO", "Dolar"), for messages.</summary>
    public string? CurrencyLabel { get; init; }

    /// <summary>The one currency the format names, if it names exactly one.</summary>
    public string? Currency => CurrencyCodes.Count == 1 ? CurrencyCodes.First() : null;

    /// <summary>The currency for messages: "EUR", or the word with its codes ("EURO (EUR)", "Dolar (USD, CAD, ...)").</summary>
    public string DescribeCurrency() =>
        CurrencyLabel is { } label && IsWord(label)
            ? $"{label} ({string.Join(", ", CurrencyCodes.Order(StringComparer.Ordinal))})"
            : string.Join(", ", CurrencyCodes.Order(StringComparer.Ordinal));

    private static bool IsWord(string label) => label.Length > 3 && label.All(char.IsLetter);

    // Built-in formats that are not locale-dependent, from ECMA-376 Part 1, 18.8.30.
    private static readonly FrozenDictionary<int, string> BuiltInCodes = new Dictionary<int, string>
    {
        [0] = "General",
        [1] = "0",
        [2] = "0.00",
        [3] = "#,##0",
        [4] = "#,##0.00",
        [9] = "0%",
        [10] = "0.00%",
        [11] = "0.00E+00",
        [12] = "# ?/?",
        [13] = "# ??/??",
        [14] = "mm-dd-yy",
        [15] = "d-mmm-yy",
        [16] = "d-mmm",
        [17] = "mmm-yy",
        [18] = "h:mm AM/PM",
        [19] = "h:mm:ss AM/PM",
        [20] = "h:mm",
        [21] = "h:mm:ss",
        [22] = "m/d/yy h:mm",
        [37] = "#,##0 ;(#,##0)",
        [38] = "#,##0 ;[Red](#,##0)",
        [39] = "#,##0.00;(#,##0.00)",
        [40] = "#,##0.00;[Red](#,##0.00)",
        [41] = "_(* #,##0_);_(* \\(#,##0\\);_(* \"-\"_);_(@_)",
        [43] = "_(* #,##0.00_);_(* \\(#,##0.00\\);_(* \"-\"??_);_(@_)",
        [45] = "mm:ss",
        [46] = "[h]:mm:ss",
        [47] = "mmss.0",
        [48] = "##0.0E+0",
        [49] = "@",
    }.ToFrozenDictionary();

    // Common codes, in case the runtime has no culture data (invariant globalization mode).
    private static readonly string[] CommonCurrencies =
        ["TRY", "USD", "EUR", "GBP", "RUB", "CHF", "JPY", "CNY", "SEK", "NOK", "DKK", "PLN", "CZK", "HUF", "AED", "SAR", "CAD", "AUD"];

    private static readonly Lazy<FrozenSet<string>> IsoCurrencies = new(LoadIsoCurrencies);

    private static readonly string[] Dollars = ["USD", "CAD", "AUD", "NZD", "HKD", "SGD", "TWD"];
    private static readonly string[] Francs = ["CHF", "XOF", "XAF", "XPF"];
    private static readonly string[] Pounds = ["GBP", "EGP", "LBP"];
    private static readonly string[] Krone = ["SEK", "NOK", "DKK", "ISK"];
    private static readonly string[] Dirhams = ["AED", "MAD"];
    private static readonly string[] Riyals = ["SAR", "QAR", "OMR", "YER", "IRR"];
    private static readonly string[] Rupees = ["INR", "PKR", "LKR", "NPR"];

    /// <summary>
    /// Currencies written out as words in a format's literal text (<c>#,##0.00 "EURO"</c>), keyed by the word folded like
    /// a catalog key (upper case, no diacritics, Turkish ı as I). A word that several currencies share names all of them.
    /// </summary>
    private static readonly FrozenDictionary<string, FrozenSet<string>> CurrencyWords = new (string[] Words, string[] Codes)[]
    {
        (["LIRA", "LIRASI"], ["TRY"]),
        (["EURO", "EUROS", "AVRO", "ЕВРО"], ["EUR"]),
        (["DOLLAR", "DOLLARS", "DOLAR", "DOLARI", "ДОЛЛАР", "ДОЛЛАРА", "ДОЛЛАРОВ"], Dollars),
        (["STERLING", "STERLIN", "STERLINI"], ["GBP"]),
        (["POUND", "POUNDS"], Pounds),
        (["RUBLE", "RUBLES", "ROUBLE", "ROUBLES", "RUBEL", "RUBL", "РУБ", "РУБЛЬ", "РУБЛЯ", "РУБЛЕИ"], ["RUB"]),
        (["FRANC", "FRANCS", "FRANK", "FRANKEN"], Francs),
        (["YEN"], ["JPY"]),
        (["YUAN", "RENMINBI", "RMB"], ["CNY"]),
        (["KRONA", "KRONOR", "KRONE", "KRONER", "KRON"], Krone),
        (["KORUNA"], ["CZK"]),
        (["ZLOTY", "ZŁOTY", "ZLOTE", "ZŁOTE", "ZLOTYCH", "ZŁOTYCH"], ["PLN"]),
        (["FORINT"], ["HUF"]),
        (["DIRHAM", "DIRHAMS"], Dirhams),
        (["RIYAL", "RIYALS", "RIAL", "RIALS"], Riyals),
        (["RUPEE", "RUPEES"], Rupees),
    }.SelectMany(e => e.Words.Select(w => (Word: w, Codes: e.Codes.ToFrozenSet(StringComparer.Ordinal))))
        .ToFrozenDictionary(e => e.Word, e => e.Codes, StringComparer.Ordinal);

    /// <summary>Minor units: a format that shows them counts prices in cents, not in the currency itself.</summary>
    private static readonly FrozenSet<string> MinorUnitWords = new[]
    {
        "KURUS", "CENT", "CENTS", "CENTIME", "CENTIMES", "PENCE", "PENNY", "KOPEK", "KOPEKS", "KOPECK", "KOPECKS", "КОП", "КОПЕЕК", "КОПЕИКА",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>A built-in format by id. Ids missing from the standard list are locale-dependent.</summary>
    public static CellNumberFormat FromBuiltIn(int id)
    {
        if (BuiltInCodes.TryGetValue(id, out var code))
        {
            return Parse(code);
        }

        var name = $"built-in format {id}";
        return id switch
        {
            // Currency formats shown with the symbol of whatever computer opens the file.
            5 or 6 or 42 => new CellNumberFormat(name, NumberFormatKind.Fixed, 0, LocalCurrency: true),
            7 or 8 or 44 => new CellNumberFormat(name, NumberFormatKind.Fixed, 2, LocalCurrency: true),

            // East Asian and Thai date formats.
            (>= 27 and <= 36) or (>= 50 and <= 58) or (>= 71 and <= 81) => new CellNumberFormat(name, NumberFormatKind.DateTime, null),
            _ => General with { Code = name },
        };
    }

    /// <summary>Reads a custom format code such as <c>#,##0.00 [$€-407]</c>.</summary>
    public static CellNumberFormat Parse(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (string.IsNullOrWhiteSpace(code))
        {
            return General;
        }

        // Kind and decimals come from the first (positive) section; a currency named in any section counts.
        var scans = SplitSections(code).Select(Scan).ToList();
        var first = scans[0];
        var mentions = scans.SelectMany(s => s.Mentions).ToList();
        var unknown = new SortedSet<string>(scans.SelectMany(s => s.UnknownMarkers), StringComparer.Ordinal);
        var minorUnits = new SortedSet<string>(scans.SelectMany(s => s.MinorUnits), StringComparer.Ordinal);

        // Every mention must fit one currency: "$" and "Dollar" agree on USD, "€" and "Dolar" do not.
        var codes = mentions.Count == 0
            ? []
            : mentions.Skip(1).Aggregate(new HashSet<string>(mentions[0].Codes, StringComparer.Ordinal), (common, m) =>
            {
                common.IntersectWith(m.Codes);
                return common;
            });
        var names = new SortedSet<string>(mentions.Select(m => m.Codes.Count == 1 ? m.Codes.First() : m.Label), StringComparer.Ordinal);

        var kind = first switch
        {
            { IsDate: true } => NumberFormatKind.DateTime,
            { IsPercent: true } => NumberFormatKind.Percent,
            { IsGeneral: true } or { IsScientific: true } or { IsFraction: true } or { Placeholders: 0 } => NumberFormatKind.General,
            _ => NumberFormatKind.Fixed,
        };

        string? problem = null;
        if (unknown.Count > 0)
        {
            problem = $"shows {string.Join(", ", unknown.Select(m => $"'{m}'"))}, which is not a known currency marker";
        }
        else if (minorUnits.Count > 0)
        {
            problem = $"shows {string.Join(", ", minorUnits.Select(m => $"'{m}'"))}, a currency's minor unit, so the amounts are not in the currency itself";
        }
        else if (mentions.Count > 0 && codes.Count == 0)
        {
            problem = names.Count == 2 ? $"shows both {names.Min} and {names.Max}" : $"shows {names.Count} currencies ({string.Join(", ", names)})";
        }

        return new CellNumberFormat(code, kind, kind is NumberFormatKind.Fixed or NumberFormatKind.Percent ? first.Decimals : null, problem)
        {
            CurrencyCodes = problem is null ? codes.ToFrozenSet(StringComparer.Ordinal) : FrozenSet<string>.Empty,
            CurrencyLabel = problem is null && mentions.Count > 0
                ? (mentions.FirstOrDefault(m => m.Codes.SetEquals(codes)) ?? mentions[0]).Label
                : null,
        };
    }

    /// <summary>Splits a code into its sections (positive;negative;zero;text), ignoring ';' inside literals.</summary>
    private static List<string> SplitSections(string code)
    {
        var sections = new List<string>();
        var start = 0;
        for (var i = 0; i < code.Length; i++)
        {
            switch (code[i])
            {
                case '"':
                    i = ClosingIndex(code, i, '"');
                    break;
                case '[':
                    i = ClosingIndex(code, i, ']');
                    break;
                case '\\' or '_' or '*':
                    i++;
                    break;
                case ';':
                    sections.Add(code[start..i]);
                    start = i + 1;
                    break;
            }
        }

        sections.Add(code[start..]);
        return sections;
    }

    private static int ClosingIndex(string code, int open, char close)
    {
        var at = code.IndexOf(close, open + 1);
        return at < 0 ? code.Length - 1 : at;
    }

    private static SectionScan Scan(string section)
    {
        var scan = new SectionScan();
        var literal = new StringBuilder();
        var afterPoint = false;

        void FlushLiteral()
        {
            if (literal.Length > 0)
            {
                scan.AddLiteral(literal.ToString());
                literal.Clear();
            }
        }

        for (var i = 0; i < section.Length; i++)
        {
            var ch = section[i];
            switch (ch)
            {
                case '"':
                    var end = ClosingIndex(section, i, '"');
                    FlushLiteral();
                    scan.AddLiteral(section[(i + 1)..Math.Max(i + 1, end)]);
                    i = end;
                    continue;
                case '\\':
                    if (i + 1 < section.Length)
                    {
                        literal.Append(section[++i]);
                    }

                    continue;
                case '_' or '*':
                    // Padding as wide as the next character, or the next character repeated to fill the cell.
                    FlushLiteral();
                    i++;
                    continue;
                case '[':
                    var close = ClosingIndex(section, i, ']');
                    FlushLiteral();
                    scan.AddBracket(section[(i + 1)..Math.Max(i + 1, close)]);
                    i = close;
                    continue;
            }

            if (char.IsAsciiLetter(ch) || CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.CurrencySymbol)
            {
                if (section.AsSpan(i).StartsWith("General", StringComparison.OrdinalIgnoreCase))
                {
                    scan.IsGeneral = true;
                    i += "General".Length - 1;
                    continue;
                }

                if (ch is 'E' or 'e' && i + 1 < section.Length && section[i + 1] is '+' or '-')
                {
                    scan.IsScientific = true;
                    i++;
                    continue;
                }

                if (section.AsSpan(i).StartsWith("AM/PM", StringComparison.OrdinalIgnoreCase) || section.AsSpan(i).StartsWith("A/P", StringComparison.OrdinalIgnoreCase))
                {
                    scan.IsDate = true;
                    i += section.AsSpan(i).StartsWith("A/P", StringComparison.OrdinalIgnoreCase) ? 2 : 4;
                    continue;
                }

                if (char.ToLowerInvariant(ch) is 'y' or 'm' or 'd' or 'h' or 's' or 'e' or 'g')
                {
                    scan.IsDate = true;
                    FlushLiteral();
                    continue;
                }

                literal.Append(ch);
                continue;
            }

            FlushLiteral();
            switch (ch)
            {
                case '%':
                    scan.IsPercent = true;
                    break;
                case '/':
                    scan.IsFraction = true;
                    break;
                case '.':
                    afterPoint = !scan.IsScientific;
                    break;
                case '0' or '#' or '?':
                    scan.Placeholders++;
                    if (afterPoint && !scan.IsScientific)
                    {
                        scan.Decimals++;
                    }

                    break;
            }
        }

        FlushLiteral();
        return scan;
    }

    /// <summary>Resolves a currency marker. <paramref name="lcid"/> comes from a <c>[$symbol-lcid]</c> bracket.</summary>
    private static bool TryResolve(string marker, int? lcid, out string currency)
    {
        currency = string.Empty;
        var token = marker.Trim();
        if (token.Length == 3 && token.All(char.IsAsciiLetter))
        {
            if (IsoCurrencies.Value.Contains(token.ToUpperInvariant()))
            {
                currency = token.ToUpperInvariant();
                return true;
            }

            return false;
        }

        // "[$$-C09]" is the Australian dollar: the locale tells which currency a shared symbol means.
        if (lcid is { } id && RegionCurrency(id) is { } region && string.Equals(region.Symbol, token, StringComparison.Ordinal))
        {
            currency = region.Iso;
            return true;
        }

        return Money.TryResolveCurrency(token, out currency);
    }

    private static (string Symbol, string Iso)? RegionCurrency(int lcid)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(lcid);
            var region = new RegionInfo(culture.Name);
            return (region.CurrencySymbol, region.ISOCurrencySymbol);
        }
        catch (ArgumentException)
        {
            // Unknown or neutral locale id (CultureNotFoundException derives from ArgumentException).
            return null;
        }
    }

    private static FrozenSet<string> LoadIsoCurrencies()
    {
        var codes = new HashSet<string>(CommonCurrencies, StringComparer.Ordinal);
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            try
            {
                var iso = new RegionInfo(culture.Name).ISOCurrencySymbol;
                if (iso.Length == 3)
                {
                    codes.Add(iso);
                }
            }
            catch (ArgumentException)
            {
                // A culture without a region; nothing to add.
            }
        }

        return codes.ToFrozenSet(StringComparer.Ordinal);
    }

    private sealed class SectionScan
    {
        public int Decimals { get; set; }

        public int Placeholders { get; set; }

        public bool IsGeneral { get; set; }

        public bool IsPercent { get; set; }

        public bool IsDate { get; set; }

        public bool IsScientific { get; set; }

        public bool IsFraction { get; set; }

        public List<CurrencyMention> Mentions { get; } = [];

        public SortedSet<string> UnknownMarkers { get; } = new(StringComparer.Ordinal);

        public SortedSet<string> MinorUnits { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Literal text: currency symbols, ISO codes and currency words ("Euro", "Dolar", "Türk Lirası") count, other
        /// words ("adet", "+KDV") do not. A symbol that is not a known currency is recorded, because the price it
        /// labels cannot be checked, and so is a minor unit ("kuruş", "cents").
        /// </summary>
        public void AddLiteral(string text)
        {
            var token = new StringBuilder();
            foreach (var ch in text + " ")
            {
                if (char.IsLetter(ch) || CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.CurrencySymbol)
                {
                    token.Append(ch);
                    continue;
                }

                if (token.Length > 0)
                {
                    AddToken(token.ToString(), lcid: null, explicitCurrency: false);
                    token.Clear();
                }
            }
        }

        /// <summary>
        /// Bracketed parts: <c>[$€-407]</c> names a currency (symbol, then a locale id), <c>[h]</c> is an elapsed
        /// time, and colours and conditions (<c>[Red]</c>, <c>[&gt;=100]</c>) change nothing here.
        /// </summary>
        public void AddBracket(string content)
        {
            if (content.StartsWith('$'))
            {
                var body = content[1..];
                var dash = body.IndexOf('-', StringComparison.Ordinal);
                var symbol = dash >= 0 ? body[..dash] : body;
                int? lcid = dash >= 0 && int.TryParse(body[(dash + 1)..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id) ? id & 0xFFFF : null;
                if (symbol.Trim().Length > 0)
                {
                    AddToken(symbol, lcid, explicitCurrency: true);
                }

                return;
            }

            if (content.Length > 0 && content.All(c => char.ToLowerInvariant(c) is 'h' or 'm' or 's'))
            {
                IsDate = true;
            }
        }

        private void AddToken(string token, int? lcid, bool explicitCurrency)
        {
            var label = token.Trim();
            var word = CatalogKey.TryNormalize(label, out var folded) ? folded : label;
            if (TryResolve(token, lcid, out var currency))
            {
                Mentions.Add(new CurrencyMention(label, FrozenSet.Create(StringComparer.Ordinal, currency)));
            }
            else if (CurrencyWords.TryGetValue(word, out var codes))
            {
                Mentions.Add(new CurrencyMention(label, codes));
            }
            else if (MinorUnitWords.Contains(word))
            {
                MinorUnits.Add(label);
            }
            else if (explicitCurrency || token.Any(c => CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.CurrencySymbol))
            {
                UnknownMarkers.Add(label);
            }
        }
    }

    /// <summary>A currency named in a format: the text as written and the ISO codes it can mean.</summary>
    private sealed record CurrencyMention(string Label, FrozenSet<string> Codes);
}
