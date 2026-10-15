namespace CatalogEngine;

/// <summary>A source file that contributed to a snapshot, identified by content hash.</summary>
/// <param name="Name">File name without directories.</param>
/// <param name="Sha256">Lower-case hex SHA-256 of the file content.</param>
/// <param name="Length">Size in bytes, when known.</param>
public sealed record SourceFile(string Name, string Sha256, long? Length = null);
