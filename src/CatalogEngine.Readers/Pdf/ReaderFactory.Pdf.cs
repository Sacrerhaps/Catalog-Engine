using CatalogEngine.Profiles;
using CatalogEngine.Readers.Pdf;
using CatalogEngine.Reading;

namespace CatalogEngine.Readers;

public static partial class ReaderFactory
{
    /// <summary>
    /// Writes the positioned lines of the selected pages (baseline, x positions, font size, text) to
    /// <paramref name="output"/>, to help author a <see cref="PdfProfile"/>. See <see cref="PdfInspector"/>.
    /// </summary>
    /// <exception cref="CatalogEngineException">The document is not a readable PDF or no page is selected.</exception>
    public static void InspectPdf(SourceDocument document, PageRange pages, TextWriter output, PdfInspectOptions? options = null) =>
        PdfInspector.Write(document, pages, output, options);

    private static ICatalogReader CreatePdfReader() => new PdfReader();
}
