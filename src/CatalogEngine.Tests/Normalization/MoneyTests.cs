namespace CatalogEngine.Tests.Normalization;

public class MoneyTests
{
    [Theory]
    [InlineData("₺22.001", "22001", "TRY")]
    [InlineData("22.001,50", "22001.50", null)]
    [InlineData("22,001.50", "22001.50", null)]
    [InlineData("$310", "310", "USD")]
    [InlineData("310 USD", "310", "USD")]
    [InlineData("USD 310", "310", "USD")]
    [InlineData("310 usd", "310", "USD")]
    [InlineData("12 TL", "12", "TRY")]
    [InlineData("€ 1.250,00", "1250", "EUR")]
    [InlineData("1 250,00 €", "1250", "EUR")]
    [InlineData("1 250,00", "1250", null)]
    [InlineData("1.250,-", "1250", null)]
    [InlineData("1.250,- TL", "1250", "TRY")]
    [InlineData("22,5", "22.5", null)]
    [InlineData("310.5", "310.5", null)]
    [InlineData("1,234", "1234", null)]
    [InlineData("1.234.567,89", "1234567.89", null)]
    [InlineData("1,234,567.89", "1234567.89", null)]
    [InlineData("0.125", "0.125", null)]
    [InlineData("1.2345", "1.2345", null)]
    [InlineData("0", "0", null)]
    [InlineData("US$ 99.90", "99.90", "USD")]
    [InlineData("£12", "12", "GBP")]
    [InlineData("₽ 1 000", "1000", "RUB")]
    public void Parses_supplier_formats(string text, string expected, string? currency)
    {
        Assert.True(Money.TryParse(text, out var value));
        Assert.NotNull(value);
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), value.Value.Amount);
        Assert.Equal(currency, value.Value.Currency);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-")]
    [InlineData("–")]
    [InlineData("—")]
    [InlineData("n/a")]
    public void Blank_and_dash_mean_no_price(string? text)
    {
        Assert.True(Money.TryParse(text, out var value));
        Assert.Null(value);
        Assert.Null(Money.Parse(text));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("12 abcd")]
    [InlineData("-5")]
    [InlineData("1.2.3,4.5")]
    [InlineData("22.0011,00")]
    [InlineData("1,23,456.00")]
    [InlineData("1.234,567,89")]
    [InlineData("1,234.567,89")]
    [InlineData("12 34")]
    [InlineData("$12 €")]
    [InlineData("12,")]
    [InlineData("%15")]
    public void Rejects_text_that_is_not_a_price(string text)
    {
        Assert.False(Money.TryParse(text, DecimalStyle.Auto, out var value, out var error));
        Assert.Null(value);
        Assert.False(string.IsNullOrEmpty(error));
        Assert.Throws<FormatException>(() => Money.Parse(text));
    }

    [Theory]
    [InlineData("1.234", DecimalStyle.DecimalPoint, "1.234")]
    [InlineData("1.234", DecimalStyle.DecimalComma, "1234")]
    [InlineData("1,234", DecimalStyle.DecimalComma, "1.234")]
    [InlineData("1,234", DecimalStyle.DecimalPoint, "1234")]
    [InlineData("22.001,50", DecimalStyle.DecimalComma, "22001.50")]
    [InlineData("22,001.50", DecimalStyle.DecimalPoint, "22001.50")]
    public void Explicit_styles_resolve_ambiguity(string text, DecimalStyle style, string expected)
    {
        Assert.True(Money.TryParse(text, style, out var value));
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), value!.Value.Amount);
    }

    [Theory]
    [InlineData("1.5", DecimalStyle.DecimalComma)]
    [InlineData("1,5", DecimalStyle.DecimalPoint)]
    [InlineData("22,001.50", DecimalStyle.DecimalComma)]
    public void Explicit_styles_reject_the_other_convention(string text, DecimalStyle style) =>
        Assert.False(Money.TryParse(text, style, out _));

    [Fact]
    public void Amounts_are_exact_decimals()
    {
        var value = Money.Parse("0,10")!.Value.Amount + Money.Parse("0,20")!.Value.Amount;
        Assert.Equal(0.3m, value);
    }

    [Theory]
    [InlineData("22001.50", "22001.5")]
    [InlineData("100.000", "100")]
    [InlineData("0.000001", "0.000001")]
    [InlineData("0", "0")]
    public void Canonical_text_drops_trailing_zeros_without_exponents(string input, string expected)
    {
        var amount = decimal.Parse(input, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(expected, Money.ToCanonicalString(amount));
        Assert.Equal(amount, Money.Canonicalize(amount));
        Assert.Equal(expected, Money.Canonicalize(amount).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
