using System.Globalization;

namespace CatalogEngine.Tests.Normalization;

public class CatalogKeyTests
{
    [Theory]
    [InlineData("NW-01", "NW 01")]
    [InlineData("nw 01", "NW 01")]
    [InlineData("NW  01", "NW 01")]
    [InlineData("  nw - 01  ", "NW 01")]
    [InlineData("NW 01", "NW 01")]
    [InlineData("NW\t01", "NW 01")]
    [InlineData("NW–01", "NW 01")]
    [InlineData("NW—01", "NW 01")]
    [InlineData("NW-01/A", "NW 01/A")]
    [InlineData("NW.01", "NW.01")]
    [InlineData("NW01", "NW01")]
    [InlineData("-NW 01-", "NW 01")]
    public void Separators_and_case_are_normalized(string code, string expected) =>
        Assert.Equal(expected, CatalogKey.Normalize(code));

    [Theory]
    [InlineData("İskele 1", "ISKELE 1")]
    [InlineData("ıslak 1", "ISLAK 1")]
    [InlineData("iskele 1", "ISKELE 1")]
    [InlineData("şezlong-2", "SEZLONG 2")]
    [InlineData("ŞEZLONG 2", "SEZLONG 2")]
    [InlineData("Ğ-ğ", "G G")]
    [InlineData("Üçlü-Öz", "UCLU OZ")]
    [InlineData("çÇ", "CC")]
    [InlineData("Café 9", "CAFE 9")]
    public void Turkish_and_accented_letters_are_folded(string code, string expected) =>
        Assert.Equal(expected, CatalogKey.Normalize(code));

    [Fact]
    public void Normalization_does_not_depend_on_the_current_culture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            Assert.Equal("NW 1I", CatalogKey.Normalize("nw-1i"));
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal("NW 1I", CatalogKey.Normalize("nw-1i"));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Theory]
    [InlineData("A-3\u200B", "A 3")]
    [InlineData("A\u200B-3", "A 3")]
    [InlineData("\uFEFFNW-01", "NW 01")]
    [InlineData("NW\u00AD01", "NW01")]
    [InlineData("NW-\u200D01\u2060", "NW 01")]
    [InlineData("\u202ANW 01\u202C", "NW 01")]
    public void Invisible_format_characters_are_dropped(string code, string expected) =>
        Assert.Equal(expected, CatalogKey.Normalize(code));

    [Theory]
    [InlineData("\uFF2E\uFF37-\uFF10\uFF11", "NW 01")]
    [InlineData("\uFF4E\uFF57\uFF0D\uFF10\uFF11", "NW 01")]
    [InlineData("NW\u300001", "NW 01")]
    [InlineData("NW\u00A001", "NW 01")]
    [InlineData("NW\u2011\u0030\u0031", "NW 01")]
    [InlineData("\uFB01X 2", "FIX 2")]
    public void Compatibility_forms_are_folded(string code, string expected) =>
        Assert.Equal(expected, CatalogKey.Normalize(code));

    [Fact]
    public void Separators_are_kept_strict_so_NW01_and_NW_01_stay_different_keys()
    {
        // Merging them here would silently join two products; the differ flags the pair as a likely rename instead.
        Assert.NotEqual(CatalogKey.Normalize("NW01"), CatalogKey.Normalize("NW-01"));
    }

    [Fact]
    public void Turkish_folding_makes_lookalike_codes_share_a_key()
    {
        // Both rows end up under one key, which the readers report as a duplicate and the differ blocks.
        Assert.Equal(CatalogKey.Normalize("ŞK-10"), CatalogKey.Normalize("SK-10"));
    }

    [Fact]
    public void Invalid_text_stays_visible_instead_of_failing_the_read()
    {
        // In code rather than InlineData: attribute strings cannot carry a lone surrogate.
        Assert.Equal("NW\uFFFD 01", CatalogKey.Normalize("NW\uD800-01"));
        Assert.Equal("NW\uFFFD 01", CatalogKey.Normalize("NW\uFFFE-01"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" - - ")]
    [InlineData("\u200B")]
    [InlineData("\u00AD-\uFEFF")]
    [InlineData(null)]
    public void Empty_codes_are_rejected(string? code)
    {
        Assert.False(CatalogKey.TryNormalize(code, out _));
        if (code is not null)
        {
            Assert.Throws<ArgumentException>(() => CatalogKey.Normalize(code));
        }
    }

    [Theory]
    [InlineData("NW 01", true)]
    [InlineData("NW-01", false)]
    [InlineData("nw 01", false)]
    [InlineData("NW  01", false)]
    [InlineData("", false)]
    public void IsNormalized_detects_canonical_keys(string key, bool expected) =>
        Assert.Equal(expected, CatalogKey.IsNormalized(key));

    [Fact]
    public void Normalization_is_idempotent()
    {
        foreach (var code in new[] { "nw-01", "İskele  ş-3", "Café—9", "\uFF4E\uFF57-\u200B01", "ǆ-ﬃ-µ" })
        {
            var once = CatalogKey.Normalize(code);
            Assert.Equal(once, CatalogKey.Normalize(once));
        }
    }

    [Fact]
    public void Every_character_normalizes_to_a_stable_key()
    {
        // CatalogItem only accepts keys that are already normalized, so a key that changed on a second pass would make
        // its item impossible to construct.
        var unstable = new List<string>();
        for (var c = 0; c <= 0xFFFF; c++)
        {
            var code = "A" + (char)c + "1";
            if (CatalogKey.TryNormalize(code, out var once) && !CatalogKey.IsNormalized(once))
            {
                unstable.Add($"U+{c:X4}");
            }
        }

        Assert.Empty(unstable);
    }
}
