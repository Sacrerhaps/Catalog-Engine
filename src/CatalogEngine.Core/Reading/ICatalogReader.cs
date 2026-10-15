using CatalogEngine.Profiles;

namespace CatalogEngine.Reading;

/// <summary>Turns one source document into a snapshot, driven by a profile.</summary>
public interface ICatalogReader
{
    /// <summary>
    /// Reads <paramref name="document"/>. Bad data inside the document is reported in
    /// <see cref="ReadResult.Problems"/>; exceptions are reserved for unusable input.
    /// </summary>
    /// <exception cref="ProfileException">The profile is of the wrong kind or cannot be applied.</exception>
    ReadResult Read(SourceDocument document, CatalogProfile profile);
}

public static class CatalogReaderExtensions
{
    public static ReadResult Read(this ICatalogReader reader, string path, CatalogProfile profile)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var document = SourceDocument.Open(path);
        return reader.Read(document, profile);
    }

    public static ReadResult Read(this ICatalogReader reader, Stream stream, string fileName, CatalogProfile profile)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var document = SourceDocument.FromStream(stream, fileName);
        return reader.Read(document, profile);
    }
}
