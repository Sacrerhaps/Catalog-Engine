using CatalogEngine.Profiles;

namespace CatalogEngine.Tests.Profiles;

public class PageRangeTests
{
    [Theory]
    [InlineData("5-7,9", 12, new[] { 5, 6, 7, 9 })]
    [InlineData("3", 12, new[] { 3 })]
    [InlineData("10-", 12, new[] { 10, 11, 12 })]
    [InlineData(" 1 - 2 , 4 ", 5, new[] { 1, 2, 4 })]
    [InlineData("8-9", 3, new int[0])]
    public void Parses_and_enumerates_pages(string text, int pageCount, int[] expected)
    {
        var range = PageRange.Parse(text);
        Assert.Equal(expected, range.Enumerate(pageCount));
        Assert.Equal(text.Trim(), range.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("7-5")]
    [InlineData("a-b")]
    [InlineData("1,,2")]
    [InlineData("-3")]
    [InlineData("1-2-3")]
    public void Rejects_malformed_ranges(string text)
    {
        Assert.False(PageRange.TryParse(text, out _));
        Assert.Throws<FormatException>(() => PageRange.Parse(text));
    }

    [Fact]
    public void All_contains_every_page() =>
        Assert.True(PageRange.All.Contains(1) && PageRange.All.Contains(10_000) && !PageRange.All.Contains(0));
}
