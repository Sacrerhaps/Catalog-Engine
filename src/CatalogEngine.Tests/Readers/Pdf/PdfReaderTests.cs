using CatalogEngine.Cli;
using CatalogEngine.Profiles;
using CatalogEngine.Readers;
using CatalogEngine.Reading;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Readers.Pdf;

// Placeholder for the PDF (PdfPig) reader tests: synthetic PDFs built with PdfDocumentBuilder, text placed at
// coordinates. These assertions are a tripwire; replace them when the PDF reader lands.
public class PdfReaderTests
{
    [Fact]
    public void The_pdf_reader_is_not_implemented_yet() =>
        Assert.Throws<NotImplementedException>(() => ReaderFactory.Create(ReaderFactoryTests.Pdf, "northwind-2026.pdf"));

    [Fact]
    public void Inspect_pdf_is_not_implemented_yet()
    {
        Assert.Throws<NotImplementedException>(() =>
            ReaderFactory.InspectPdf(SourceDocument.FromBytes([0x25, 0x50, 0x44, 0x46], "x.pdf"), PageRange.All, TextWriter.Null));

        using var temp = new TempDirectory();
        var pdf = temp.File("list.pdf");
        File.WriteAllBytes(pdf, [0x25, 0x50, 0x44, 0x46]);
        using var stderr = new StringWriter();
        Assert.Equal(CliApp.NotImplemented, CliApp.Run(["inspect-pdf", pdf, "--pages", "1-2"], TextWriter.Null, stderr));
        Assert.Contains("inspect-pdf ships with the PDF reader", stderr.ToString(), StringComparison.Ordinal);
    }
}
