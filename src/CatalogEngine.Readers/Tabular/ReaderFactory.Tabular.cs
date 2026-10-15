using CatalogEngine.Reading;

namespace CatalogEngine.Readers;

// Hook for the tabular readers (ClosedXML for .xlsx, CsvHelper for .csv). Replace the bodies when they land.
public static partial class ReaderFactory
{
    private static ICatalogReader CreateSpreadsheetReader() =>
        throw new NotImplementedException("The Excel reader is not implemented yet (CatalogEngine.Readers/Tabular).");

    private static ICatalogReader CreateDelimitedReader() =>
        throw new NotImplementedException("The CSV reader is not implemented yet (CatalogEngine.Readers/Tabular).");
}
