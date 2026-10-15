using CatalogEngine.Reading;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace CatalogEngine.Readers.Pdf;

/// <summary>
/// An open PDF that yields rebuilt lines one page at a time. Only the requested page is parsed, and nothing of it is
/// kept after <see cref="ReadPage"/> returns, so price lists with hundreds of image-heavy pages stay cheap to read.
/// </summary>
public sealed class PdfLayoutDocument : IDisposable
{
    private readonly PdfDocument _pdf;
    private readonly string _fileName;

    private PdfLayoutDocument(PdfDocument pdf, string fileName)
    {
        _pdf = pdf;
        _fileName = fileName;
    }

    public int PageCount => _pdf.NumberOfPages;

    /// <exception cref="CatalogEngineException">The content is not a readable PDF.</exception>
    public static PdfLayoutDocument Open(SourceDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        try
        {
            return new PdfLayoutDocument(PdfDocument.Open(document.OpenRead()), document.FileName);
        }
        catch (Exception ex) when (IsParserFailure(ex))
        {
            throw new CatalogEngineException($"{document.FileName} is not a readable PDF: {ex.Message}", ex);
        }
    }

    /// <summary>Extracts the words of page <paramref name="number"/> (1-based) and rebuilds its lines.</summary>
    /// <exception cref="CatalogEngineException">The page cannot be parsed.</exception>
    public PdfPageLayout ReadPage(int number, PdfLayoutOptions? options = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(number, PageCount);

        try
        {
            var page = _pdf.GetPage(number);

            // Rotated words (stamps, vertical side labels) are not part of any row.
            var words = page.GetWords()
                .Where(w => w.TextOrientation == TextOrientation.Horizontal && w.Letters.Count > 0)
                .Select(w => new PdfWord(
                    w.Text,
                    w.BoundingBox.Left,
                    w.BoundingBox.Right,
                    w.Letters[0].StartBaseLine.Y,
                    w.Letters.Max(l => l.PointSize)))
                .ToList();

            return new PdfPageLayout(number, page.Width, page.Height, PdfLineBuilder.Build(number, words, options));
        }
        catch (Exception ex) when (IsParserFailure(ex))
        {
            throw new CatalogEngineException($"{_fileName}: page {number} cannot be read: {ex.Message}", ex);
        }
    }

    public void Dispose() => _pdf.Dispose();

    // PdfPig reports malformed input through a range of exception types; anything but resource exhaustion and our own
    // errors means the file, not the caller, is at fault.
    private static bool IsParserFailure(Exception ex) =>
        ex is not (OutOfMemoryException or CatalogEngineException or OperationCanceledException);
}
