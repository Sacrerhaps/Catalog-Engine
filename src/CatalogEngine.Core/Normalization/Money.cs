using System.Globalization;
using System.Text;

namespace CatalogEngine;

/// <summary>How to read a lone '.' or ',' in an amount.</summary>
public enum DecimalStyle
{
    /// <summary>
    /// Infer from the text. When both separators appear, the last one is the decimal separator. A single separator
    /// followed by exactly three digits is read as a thousands separator ("22.001" = 22001), because price lists
    /// almost never carry three decimals; otherwise it is the decimal separator.
    /// </summary>
    Auto,

    /// <summary>',' is the decimal separator; '.' and spaces group thousands (Turkish, German, French).</summary>
    DecimalComma,

    /// <summary>'.' is the decimal separator; ',' and spaces group thousands (English).</summary>
    DecimalPoint,
}

/// <summary>An amount with the currency found next to it, if any.</summary>
public readonly record struct MoneyValue(decimal Amount, string? Currency);

/// <summary>
/// Parses prices as they appear in supplier documents ("₺22.001", "22.001,50", "22,001.50", "$310", "310 USD").
/// </summary>
/// <remarks>
/// Always <see cref="decimal"/>, never <see cref="double"/>: binary floating point cannot represent most prices
/// exactly and a catalog diff must not report 0.01 changes that only exist in rounding. Thousands groups are
/// validated (every group after the first has three digits) because a malformed group is the typical symptom of a
/// mis-read PDF column, and silently accepting it would publish a wrong price.
/// </remarks>
public static class Money
{
    private static readonly Dictionary<string, string> CurrencyTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        ["₺"] = "TRY",
        ["TL"] = "TRY",
        ["$"] = "USD",
        ["US$"] = "USD",
        ["€"] = "EUR",
        ["£"] = "GBP",
        ["₽"] = "RUB",
    };

    /// <summary>
    /// Parses <paramref name="text"/>. Returns true with a null value for "no price" (empty, "-", "—"), true with a
    /// value for a valid amount, and false when the text is not a price.
    /// </summary>
    public static bool TryParse(string? text, out MoneyValue? value) => TryParse(text, DecimalStyle.Auto, out value, out _);

    /// <inheritdoc cref="TryParse(string?, out MoneyValue?)"/>
    public static bool TryParse(string? text, DecimalStyle style, out MoneyValue? value) => TryParse(text, style, out value, out _);

    /// <inheritdoc cref="TryParse(string?, out MoneyValue?)"/>
    /// <param name="text">Text to parse.</param>
    /// <param name="style">How to read separators.</param>
    /// <param name="value">The parsed amount, or null for an explicit "no price".</param>
    /// <param name="error">Why the text was rejected, for problem reports.</param>
    public static bool TryParse(string? text, DecimalStyle style, out MoneyValue? value, out string? error)
    {
        value = null;
        error = null;

        var trimmed = (text ?? string.Empty).Trim();
        if (IsBlank(trimmed))
        {
            return true;
        }

        if (!TrySplitCurrency(trimmed, out var number, out var currency, out error))
        {
            return false;
        }

        if (!TryParseNumber(number, style, out var amount, out error))
        {
            return false;
        }

        value = new MoneyValue(amount, currency);
        return true;
    }

    /// <summary>Parses an amount or throws <see cref="FormatException"/>; returns null for "no price".</summary>
    public static MoneyValue? Parse(string? text, DecimalStyle style = DecimalStyle.Auto)
    {
        if (!TryParse(text, style, out var value, out var error))
        {
            throw new FormatException($"'{text}' is not a price: {error}");
        }

        return value;
    }

    /// <summary>
    /// Canonical invariant text for an amount: no trailing zeros, no exponent, '.' as decimal separator.
    /// Used wherever a decimal must compare or hash identically regardless of its scale (22001.50 vs 22001.5).
    /// </summary>
    public static string ToCanonicalString(decimal amount) =>
        Canonicalize(amount).ToString("0.############################", CultureInfo.InvariantCulture);

    /// <summary>Removes trailing zeros from the decimal's scale without changing its value.</summary>
    public static decimal Canonicalize(decimal amount) => amount / 1.0000000000000000000000000000m;

    private static bool IsBlank(string text) =>
        text.Length == 0 || text is "-" or "–" or "—" or "--" or "n/a" or "N/A";

    private static bool TrySplitCurrency(string text, out string number, out string? currency, out string? error)
    {
        currency = null;
        error = null;
        number = string.Empty;
        var builder = new StringBuilder(text.Length);
        var i = 0;

        while (i < text.Length)
        {
            var ch = text[i];
            if (char.IsAsciiDigit(ch) || ch is '.' or ',' || IsGroupSpace(ch))
            {
                builder.Append(ch);
                i++;
                continue;
            }

            // Collect a run of letters/symbols: a currency token such as "USD", "TL", "₺" or "US$".
            var start = i;
            while (i < text.Length && !char.IsAsciiDigit(text[i]) && text[i] is not ('.' or ',') && !IsGroupSpace(text[i]))
            {
                i++;
            }

            var token = text[start..i];

            // Turkish lists often write whole amounts as "1.250,-": the dash replaces the decimals.
            if (token.StartsWith('-') && builder.Length > 0 && builder[^1] is '.' or ',')
            {
                builder.Length--;
                token = token[1..];
                if (token.Length == 0)
                {
                    continue;
                }
            }

            if (!TryResolveCurrency(token, out var code))
            {
                error = $"unexpected '{token}'";
                return false;
            }

            if (currency is not null && currency != code)
            {
                error = $"conflicting currencies {currency} and {code}";
                return false;
            }

            currency = code;
        }

        number = builder.ToString().Trim();
        if (number.Length == 0)
        {
            error = "no digits";
            return false;
        }

        return true;
    }

    private static bool TryResolveCurrency(string token, out string code)
    {
        if (CurrencyTokens.TryGetValue(token, out var mapped))
        {
            code = mapped;
            return true;
        }

        if (token.Length == 3 && token.All(char.IsAsciiLetter))
        {
            code = token.ToUpperInvariant();
            return true;
        }

        code = string.Empty;
        return false;
    }

    private static bool TryParseNumber(string text, DecimalStyle style, out decimal amount, out string? error)
    {
        amount = 0;
        error = null;

        var lastDot = text.LastIndexOf('.');
        var lastComma = text.LastIndexOf(',');
        var decimalSeparator = ResolveDecimalSeparator(text, style, lastDot, lastComma);

        string integerPart;
        var fractionPart = string.Empty;
        if (decimalSeparator is { } separator)
        {
            var at = text.LastIndexOf(separator);
            integerPart = text[..at];
            fractionPart = text[(at + 1)..];
            if (fractionPart.Length == 0 || !fractionPart.All(char.IsAsciiDigit))
            {
                error = "malformed decimal part";
                return false;
            }
        }
        else
        {
            integerPart = text;
        }

        var groups = integerPart.Split(['.', ',', ' ', ' ', ' ', ' '], StringSplitOptions.None);
        if (groups.Length > 1 && decimalSeparator is { } dec && integerPart.Contains(dec, StringComparison.Ordinal))
        {
            error = "decimal separator used twice";
            return false;
        }

        if (groups.Any(g => g.Length == 0 || !g.All(char.IsAsciiDigit)))
        {
            error = "malformed digits";
            return false;
        }

        if (groups.Length > 1 && (groups[0].Length > 3 || groups.Skip(1).Any(g => g.Length != 3)))
        {
            error = "thousands groups must have three digits";
            return false;
        }

        if (MixedGroupSeparators(integerPart))
        {
            error = "mixed thousands separators";
            return false;
        }

        var canonical = string.Concat(groups) + (fractionPart.Length > 0 ? "." + fractionPart : string.Empty);
        if (!decimal.TryParse(canonical, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount))
        {
            error = "out of range";
            return false;
        }

        return true;
    }

    private static char? ResolveDecimalSeparator(string text, DecimalStyle style, int lastDot, int lastComma)
    {
        switch (style)
        {
            case DecimalStyle.DecimalComma:
                return lastComma >= 0 ? ',' : null;
            case DecimalStyle.DecimalPoint:
                return lastDot >= 0 ? '.' : null;
        }

        if (lastDot >= 0 && lastComma >= 0)
        {
            return lastDot > lastComma ? '.' : ',';
        }

        var single = lastDot >= 0 ? '.' : lastComma >= 0 ? ',' : (char?)null;
        if (single is not { } sep)
        {
            return null;
        }

        var occurrences = text.Count(c => c == sep);
        if (occurrences > 1)
        {
            return null;
        }

        var at = text.IndexOf(sep);
        var digitsAfter = text.Length - at - 1;

        // "0.125" cannot be thousands grouping: a group never follows a lone zero.
        var integerDigits = text[..at].Trim();
        return digitsAfter == 3 && integerDigits != "0" ? null : sep;
    }

    private static bool MixedGroupSeparators(string integerPart)
    {
        char? seen = null;
        foreach (var ch in integerPart)
        {
            if (char.IsAsciiDigit(ch))
            {
                continue;
            }

            var kind = IsGroupSpace(ch) ? ' ' : ch;
            if (seen is { } previous && previous != kind)
            {
                return true;
            }

            seen = kind;
        }

        return false;
    }

    private static bool IsGroupSpace(char ch) => ch is ' ' or ' ' or ' ' or ' ';
}
