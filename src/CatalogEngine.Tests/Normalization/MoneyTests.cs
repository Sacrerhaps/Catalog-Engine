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
    [InlineData("1\u00a0250,00 €", "1250", "EUR")]
    [InlineData("1\u00a0250,00", "1250", null)]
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
    [InlineData("₽ 1\u202f000,00", "1000", "RUB")]
    [InlineData("1\u00a0250,-", "1250", null)]
    [InlineData("1250,-", "1250", null)]
    [InlineData("1,250.-", "1250", null)]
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
    [InlineData("310 320")]
    [InlineData("100 200")]
    [InlineData("1 250,00")]
    [InlineData("1\u2009250,00")]
    [InlineData("310\u00a0320")]
    [InlineData("1\u00a025,00")]
    [InlineData("₽ 1 000")]
    [InlineData("1.25,-")]
    [InlineData("1,25,-")]
    [InlineData("1,250,-")]
    [InlineData("12.5,-")]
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

    [Theory]
    [InlineData("1 250,00", "1250")]
    [InlineData("1 250 000,50", "1250000.50")]
    [InlineData("1\u2009250,00", "1250")]
    [InlineData("1 250,-", "1250")]
    [InlineData("€ 1 250,00", "1250")]
    public void Plain_spaces_group_thousands_only_when_the_profile_opts_in(string text, string expected)
    {
        Assert.False(Money.TryParse(text, DecimalStyle.Auto, out _, out var error));
        Assert.Contains("spaceThousands", error, StringComparison.Ordinal);

        Assert.True(Money.TryParse(text, DecimalStyle.Auto, spaceThousands: true, out var value, out _));
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), value!.Value.Amount);
    }

    [Theory]
    [InlineData("310 320")]
    [InlineData("100 200")]
    [InlineData("1 250")]
    [InlineData("1\u00a0250")]
    [InlineData("1 25,00")]
    [InlineData("1 2500,00")]
    public void Space_grouped_amounts_need_valid_groups_and_a_decimal_part_even_when_opted_in(string text)
    {
        // "310 320" is far more often two prices that ran together than one price of 310,320.
        Assert.False(Money.TryParse(text, DecimalStyle.Auto, spaceThousands: true, out var value, out var error));
        Assert.Null(value);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Theory]
    [InlineData("$310$320", "'$'")]
    [InlineData("₺310₺320", "'₺'")]
    [InlineData("310TL320", "'TL'")]
    [InlineData("1.250,00 € 1.300,00", "'€'")]
    [InlineData("310 USD 320", "'USD'")]
    public void A_currency_marker_between_two_numbers_does_not_join_them(string text, string marker)
    {
        // Read as one number, "$310$320" would be a price of 310,320.
        Assert.False(Money.TryParse(text, DecimalStyle.Auto, spaceThousands: true, out var value, out var error));
        Assert.Null(value);
        Assert.Contains(marker, error, StringComparison.Ordinal);
        Assert.Contains("between two numbers", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_after_a_dash_for_the_decimals_is_named_in_the_error()
    {
        Assert.False(Money.TryParse("1.250,-5", DecimalStyle.DecimalComma, out _, out var error));

        Assert.Equal("'5' after the ',-' that ends a whole amount", error);
    }

    [Theory]
    [InlineData("1.25,-", DecimalStyle.Auto)]
    [InlineData("1.250,-", DecimalStyle.DecimalPoint)]
    [InlineData("1,250.-", DecimalStyle.DecimalComma)]
    [InlineData("1,250,-", DecimalStyle.DecimalComma)]
    public void A_dash_for_the_decimals_needs_a_valid_whole_amount_before_it(string text, DecimalStyle style)
    {
        Assert.False(Money.TryParse(text, style, out var value, out var error));
        Assert.Null(value);
        Assert.False(string.IsNullOrEmpty(error));
    }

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
