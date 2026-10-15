using CatalogEngine.Profiles;
using CatalogEngine.Reading;

namespace CatalogEngine.Readers;

// Hook for the PDF reader (PdfPig) and the profile-authoring dump. Replace the bodies when they land.
public static partial class ReaderFactory
{
    /// <summary>
    /// Writes the positioned lines of the selected pages (baseline, x positions, font size, text) to
    /// <paramref name="output"/>, to help author a <see cref="PdfProfile"/>.
    /// </summary>
    /// <exception cref="NotImplementedException">The PDF reader has not been implemented yet.</exception>
    public static void InspectPdf(SourceDocument document, PageRange pages, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(output);
        throw new NotImplementedException("inspect-pdf ships with the PDF reader, which is not implemented yet (CatalogEngine.Readers/Pdf).");
    }

    private static ICatalogReader CreatePdfReader() =>
        throw new NotImplementedException("The PDF reader is not implemented yet (CatalogEngine.Readers/Pdf).");
}
