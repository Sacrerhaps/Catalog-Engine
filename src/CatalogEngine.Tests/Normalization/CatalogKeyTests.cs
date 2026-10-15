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
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" - - ")]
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
        foreach (var code in new[] { "nw-01", "İskele  ş-3", "Café—9" })
        {
            var once = CatalogKey.Normalize(code);
            Assert.Equal(once, CatalogKey.Normalize(once));
        }
    }
}
