using System.Text.RegularExpressions;

namespace CatalogEngine.Readers.Pdf;

/// <summary>
/// Spots price cells printed so close together that the PDF library returned them as one word, such as
/// "1.250,001.300,00", "1.250,00₺1.300,00₺" or "1.2501.300". Such a word fails every sensible price pattern, so
/// without this check the row would turn into plain text and vanish from the snapshot.
/// </summary>
/// <remarks>
/// Only words that are not a valid amount themselves are considered, and every part must be a well-formed amount of
/// one kind: all with two decimals, or all whole amounts with thousands groups (a whole amount without a group cannot
/// be told from the digits around it). Each part may carry a currency sign or "TL" before or after it. So
/// "22.0011,00" (malformed), "1,250.00" (one amount) and "01.03.2026" (a date) do not count.
/// </remarks>
internal static partial class PdfGluedPrices
{
    private const int MaxWordLength = 64;

    /// <summary>The first word of <paramref name="text"/> that consists of two or more amounts run together.</summary>
    public static string? Find(string text, DecimalStyle style)
    {
        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            // Price cells are short; a long run of digits is something else and not worth a backtracking match.
            if (word.Length > MaxWordLength || Money.TryParse(word, style, out _))
            {
                continue;
            }

            if ((style != DecimalStyle.DecimalPoint && (CommaAmounts().IsMatch(word) || DotGroupedWholeAmounts().IsMatch(word)))
                || (style != DecimalStyle.DecimalComma && (PointAmounts().IsMatch(word) || CommaGroupedWholeAmounts().IsMatch(word))))
            {
                return word;
            }
        }

        return null;
    }

    // A currency marker that may stand before or after each amount.
    private const string Mark = "(?:[₺$€£₽]|TL)?";

    // Two or more amounts with ',' decimals: "1.250,00" or "1250,00"...
    [GeneratedRegex($@"^(?:{Mark}(?:[1-9][0-9]{{0,2}}(?:\.[0-9]{{3}})+|[1-9][0-9]*|0),[0-9]{{2}}{Mark}){{2,}}$", RegexOptions.CultureInvariant)]
    private static partial Regex CommaAmounts();

    // ... or with '.' decimals: "1,250.00" or "1250.00"...
    [GeneratedRegex($@"^(?:{Mark}(?:[1-9][0-9]{{0,2}}(?:,[0-9]{{3}})+|[1-9][0-9]*|0)\.[0-9]{{2}}{Mark}){{2,}}$", RegexOptions.CultureInvariant)]
    private static partial Regex PointAmounts();

    // ... or whole amounts grouped with '.': "1.2501.300"...
    [GeneratedRegex($@"^(?:{Mark}[1-9][0-9]{{0,2}}(?:\.[0-9]{{3}})+{Mark}){{2,}}$", RegexOptions.CultureInvariant)]
    private static partial Regex DotGroupedWholeAmounts();

    // ... or grouped with ',': "1,2501,300".
    [GeneratedRegex($@"^(?:{Mark}[1-9][0-9]{{0,2}}(?:,[0-9]{{3}})+{Mark}){{2,}}$", RegexOptions.CultureInvariant)]
    private static partial Regex CommaGroupedWholeAmounts();
}
