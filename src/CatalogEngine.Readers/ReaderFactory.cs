using CatalogEngine.Profiles;
using CatalogEngine.Reading;

namespace CatalogEngine.Readers;

/// <summary>Picks the reader for a profile and source file.</summary>
/// <remarks>
/// Each format family plugs in through its own partial file (Tabular/, Pdf/), so the readers can evolve
/// independently without touching this dispatch.
/// </remarks>
public static partial class ReaderFactory
{
    private static readonly string[] SpreadsheetExtensions = [".xlsx", ".xlsm"];
    private static readonly string[] DelimitedExtensions = [".csv", ".tsv", ".txt"];

    /// <summary>Returns the reader for <paramref name="profile"/> and the file's extension.</summary>
    /// <exception cref="CatalogEngineException">The profile kind and the file type do not fit together.</exception>
    /// <exception cref="NotImplementedException">The reader for this format has not been implemented yet.</exception>
    public static ICatalogReader Create(CatalogProfile profile, string fileName)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        var extension = Path.GetExtension(fileName).ToLowerInvariant();

        return profile switch
        {
            TabularProfile when SpreadsheetExtensions.Contains(extension) => CreateSpreadsheetReader(),
            TabularProfile when DelimitedExtensions.Contains(extension) => CreateDelimitedReader(),
            TabularProfile => throw new CatalogEngineException(
                $"A tabular profile reads {string.Join(", ", SpreadsheetExtensions.Concat(DelimitedExtensions))} files, not '{extension}'."),
            PdfProfile when extension == ".pdf" => CreatePdfReader(),
            PdfProfile => throw new CatalogEngineException($"A pdf profile reads .pdf files, not '{extension}'."),
            _ => throw new CatalogEngineException($"No reader is registered for profile kind '{profile.Kind}'."),
        };
    }
}
