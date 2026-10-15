using System.Security.Cryptography;

namespace CatalogEngine.Reading;

/// <summary>
/// A source file loaded into memory and hashed once. Readers get seekable streams (PDF and XLSX libraries need
/// them) and the hash that goes into the snapshot, so every snapshot can be tied to the exact bytes it came from.
/// </summary>
public sealed class SourceDocument
{
    private readonly byte[] _content;

    private SourceDocument(string fileName, byte[] content)
    {
        FileName = fileName;
        _content = content;
        Sha256 = Convert.ToHexStringLower(SHA256.HashData(content));
    }

    /// <summary>File name without directories; used in <see cref="SourceRef.File"/>.</summary>
    public string FileName { get; }

    /// <summary>Lower-case file extension including the dot (".xlsx"), or empty.</summary>
    public string Extension => Path.GetExtension(FileName).ToLowerInvariant();

    public string Sha256 { get; }

    public long Length => _content.LongLength;

    public SourceFile Describe() => new(FileName, Sha256, Length);

    /// <summary>A fresh read-only, seekable stream positioned at the start of the content.</summary>
    public Stream OpenRead() => new MemoryStream(_content, writable: false);

    public static SourceDocument Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new SourceDocument(Path.GetFileName(path), File.ReadAllBytes(path));
    }

    public static SourceDocument FromStream(Stream stream, string fileName)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return new SourceDocument(Path.GetFileName(fileName), buffer.ToArray());
    }

    public static SourceDocument FromBytes(byte[] content, string fileName)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        return new SourceDocument(Path.GetFileName(fileName), (byte[])content.Clone());
    }
}
