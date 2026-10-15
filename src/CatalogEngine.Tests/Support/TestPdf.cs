using CatalogEngine.Reading;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace CatalogEngine.Tests.Support;

/// <summary>Builds synthetic PDFs for reader tests by placing text at coordinates (points, origin bottom-left).</summary>
internal sealed class TestPdf : IDisposable
{
    private readonly PdfDocumentBuilder _builder = new();
    private readonly PdfDocumentBuilder.AddedFont _font;
    private PdfPageBuilder? _page;
    private byte[]? _bytes;

    /// <param name="unicode">Embed <see cref="SyntheticFont"/> (Turkish letters, ₺) instead of Helvetica (ASCII).</param>
    public TestPdf(bool unicode = false)
    {
        _font = unicode ? _builder.AddTrueTypeFont(SyntheticFont.Bytes) : _builder.AddStandard14Font(Standard14Font.Helvetica);
    }

    /// <summary>Starts a new A4 page (595 x 842 pt).</summary>
    public TestPdf Page()
    {
        _page = _builder.AddPage(PageSize.A4);
        return this;
    }

    public TestPdf Text(double x, double y, string text, double size = 10)
    {
        (_page ?? Page()._page)!.AddText(text, size, new PdfPoint(x, y), _font);
        return this;
    }

    /// <summary>An item row in the usual layout: code at x 40, description at 100, prices from 300 in 70pt steps.</summary>
    public TestPdf Row(double y, string code, string description, params string[] prices)
    {
        Text(40, y, code).Text(100, y, description);
        for (var i = 0; i < prices.Length; i++)
        {
            if (prices[i].Length > 0)
            {
                Text(300 + (70 * i), y, prices[i]);
            }
        }

        return this;
    }

    /// <summary>A product photo placeholder (a framed rectangle), as price lists put above captions.</summary>
    public TestPdf Photo(double x, double y, double width = 120, double height = 80)
    {
        (_page ?? Page()._page)!.DrawRectangle(new PdfPoint(x, y), width, height);
        return this;
    }

    /// <summary>The PDF bytes; the document is built once, further calls return the same bytes.</summary>
    public byte[] Build() => _bytes ??= _builder.Build();

    public SourceDocument Document(string fileName = "northwind-2026.pdf") => SourceDocument.FromBytes(Build(), fileName);

    public void Dispose() => _builder.Dispose();
}
