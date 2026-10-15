using System.Globalization;
using System.Text;

namespace CatalogEngine;

/// <summary>
/// Turns a supplier product code into the key that identifies an item across price lists.
/// </summary>
/// <remarks>
/// Suppliers are inconsistent between editions: "NW-01", "nw 01" and "NW  01" all name the same product. Turkish
/// layouts add a second trap: culture-sensitive upper-casing turns "i" into "İ" on a Turkish machine, so the key is
/// built with culture-independent folding instead. Only separators and letter forms are normalized; digits, dots
/// and slashes are kept because they usually carry meaning ("NW 01/A" is not "NW 01A").
/// </remarks>
public static class CatalogKey
{
    /// <summary>Normalizes a code: upper-case, diacritics and Turkish letters folded, spaces/hyphens collapsed.</summary>
    /// <exception cref="ArgumentException">The code is empty or contains only separators.</exception>
    public static string Normalize(string code)
    {
        ArgumentNullException.ThrowIfNull(code);

        if (!TryNormalize(code, out var key))
        {
            throw new ArgumentException($"'{code}' does not contain a usable product code.", nameof(code));
        }

        return key;
    }

    /// <summary>Normalizes a code, returning false when nothing but separators is left.</summary>
    public static bool TryNormalize(string? code, out string key)
    {
        key = string.Empty;
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        // Canonical decomposition splits "Ş" into "S" + combining cedilla, "İ" into "I" + combining dot, and so on,
        // which lets one rule (drop combining marks) fold every accented Latin letter.
        var decomposed = code.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        var pendingSeparator = false;

        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (IsSeparator(ch))
            {
                pendingSeparator = builder.Length > 0;
                continue;
            }

            if (pendingSeparator)
            {
                builder.Append(' ');
                pendingSeparator = false;
            }

            builder.Append(Fold(ch));
        }

        if (builder.Length == 0)
        {
            return false;
        }

        key = builder.ToString();
        return true;
    }

    /// <summary>True when <paramref name="key"/> is already in normalized form.</summary>
    public static bool IsNormalized(string? key) =>
        TryNormalize(key, out var normalized) && string.Equals(normalized, key, StringComparison.Ordinal);

    private static bool IsSeparator(char ch) =>
        char.IsWhiteSpace(ch) || ch is '-' or '‐' or '‑' or '‒' or '–' or '—' or '−';

    private static char Fold(char ch) => ch switch
    {
        // Dotless i has no decomposition, so it needs an explicit rule.
        'ı' => 'I',
        _ => char.ToUpperInvariant(ch),
    };
}
