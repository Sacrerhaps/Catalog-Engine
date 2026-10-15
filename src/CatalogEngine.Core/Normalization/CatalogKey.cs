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
/// <para>
/// Text copied out of PDFs and web pages carries characters nobody sees: zero-width spaces, soft hyphens, byte order
/// marks, full-width letters. They are folded away (compatibility normalization, then dropping format characters),
/// so "A-3" and "A-3" followed by a zero-width space are one key rather than a removal plus an addition.
/// </para>
/// <para>
/// Separators themselves stay significant: "NW01" and "NW 01" are different keys. Folding them together could merge
/// two real products, so the differ flags such a pair as <see cref="Diff.ChangeFlags.LikelyRename"/> instead.
/// </para>
/// </remarks>
public static class CatalogKey
{
    /// <summary>
    /// Normalizes a code: compatibility forms folded, invisible format characters dropped, upper-case, diacritics and
    /// Turkish letters folded, spaces/hyphens collapsed.
    /// </summary>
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

        // Compatibility decomposition (NFKD = NFKC folding followed by canonical decomposition) maps full-width and
        // other presentation forms to plain letters ("ＮＷ" → "NW", "ﬁ" → "fi"), and splits "Ş" into "S" + combining
        // cedilla, "İ" into "I" + combining dot, and so on, which lets one rule (drop combining marks) fold every
        // accented Latin letter.
        var decomposed = Decompose(code);
        var builder = new StringBuilder(decomposed.Length);
        var pendingSeparator = false;

        foreach (var rune in decomposed.EnumerateRunes())
        {
            if (IsInvisible(rune))
            {
                continue;
            }

            if (IsSeparator(rune))
            {
                pendingSeparator = builder.Length > 0;
                continue;
            }

            if (pendingSeparator)
            {
                builder.Append(' ');
                pendingSeparator = false;
            }

            builder.Append(Fold(rune).ToString());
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

    private static string Decompose(string code)
    {
        try
        {
            return code.Normalize(NormalizationForm.FormKD);
        }
        catch (ArgumentException)
        {
            // Lone surrogates and U+FFFE (text decoded with the wrong byte order) make Normalize throw. They stay
            // visible in the key as U+FFFD instead of aborting the whole read.
            var builder = new StringBuilder(code.Length);
            var rest = code.AsSpan();
            while (!rest.IsEmpty)
            {
                var status = Rune.DecodeFromUtf16(rest, out var rune, out var consumed);
                builder.Append((status == System.Buffers.OperationStatus.Done && rune.Value != 0xFFFE ? rune : Rune.ReplacementChar).ToString());
                rest = rest[consumed..];
            }

            return builder.ToString().Normalize(NormalizationForm.FormKD);
        }
    }

    /// <summary>
    /// Combining marks left by the decomposition, and format characters (category Cf: zero-width space and joiners,
    /// soft hyphen, byte order mark, bidirectional controls), which change nothing a reader of the code sees.
    /// </summary>
    private static bool IsInvisible(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format;

    private static bool IsSeparator(Rune rune) =>
        Rune.IsWhiteSpace(rune) || rune.Value is '-' or '‐' or '‑' or '‒' or '–' or '—' or '−';

    private static Rune Fold(Rune rune) => rune.Value switch
    {
        // Dotless i has no decomposition, so it needs an explicit rule.
        'ı' => new Rune('I'),
        _ => Rune.ToUpperInvariant(rune),
    };
}
