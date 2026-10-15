using System.Text.RegularExpressions;

namespace CatalogEngine.Readers.Pdf;

/// <summary>
/// Spots price cells printed so close together that the PDF library returned them as one word, such as
/// "1.250,001.300,00". Such a word fails every sensible price pattern, so without this check the row would turn into
/// plain text and vanish from the snapshot.
/// </summary>
/// <remarks>
/// Only words that are not a valid amount themselves are considered, and every part must be a well-formed amount
/// with two decimals using the same separators, so "22.0011,00" (malformed) and "1,250.00" (one amount) do not count.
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

            if ((style != DecimalStyle.DecimalPoint && CommaAmounts().IsMatch(word))
                || (style != DecimalStyle.DecimalComma && PointAmounts().IsMatch(word)))
            {
                return word;
            }
        }

        return null;
    }

    // Two or more amounts, each optionally preceded by a currency sign: "1.250,00" or "1250,00" with ',' decimals...
    [GeneratedRegex(@"^(?:[₺$€£₽]?(?:[1-9][0-9]{0,2}(?:\.[0-9]{3})+|[1-9][0-9]*|0),[0-9]{2}){2,}$", RegexOptions.CultureInvariant)]
    private static partial Regex CommaAmounts();

    // ... or "1,250.00" or "1250.00" with '.' decimals.
    [GeneratedRegex(@"^(?:[₺$€£₽]?(?:[1-9][0-9]{0,2}(?:,[0-9]{3})+|[1-9][0-9]*|0)\.[0-9]{2}){2,}$", RegexOptions.CultureInvariant)]
    private static partial Regex PointAmounts();
}
