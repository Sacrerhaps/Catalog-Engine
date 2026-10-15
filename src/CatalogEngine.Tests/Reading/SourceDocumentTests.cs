using System.Security.Cryptography;
using System.Text;
using CatalogEngine.Profiles;
using CatalogEngine.Reading;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Reading;

public class SourceDocumentTests
{
    [Fact]
    public void Documents_are_hashed_once_and_streams_are_independent()
    {
        var bytes = Encoding.UTF8.GetBytes("PRODUCT CODE;PRICE\nNW-01;310\n");
        var document = SourceDocument.FromBytes(bytes, "/some/where/Northwind.CSV");

        Assert.Equal("Northwind.CSV", document.FileName);
        Assert.Equal(".csv", document.Extension);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), document.Sha256);
        Assert.Equal(new SourceFile("Northwind.CSV", document.Sha256, bytes.Length), document.Describe());

        using var first = document.OpenRead();
        first.ReadByte();
        using var second = document.OpenRead();
        Assert.True(second.CanSeek);
        Assert.Equal(0, second.Position);
        Assert.False(second.CanWrite);
    }

    [Fact]
    public void Open_and_FromStream_produce_the_same_hash()
    {
        using var temp = new TempDirectory();
        var path = temp.File("list.csv");
        File.WriteAllText(path, "a;b\n1;2\n");

        var fromFile = SourceDocument.Open(path);
        using var stream = File.OpenRead(path);
        var fromStream = SourceDocument.FromStream(stream, "list.csv");
        Assert.Equal(fromFile.Sha256, fromStream.Sha256);
    }

    [Fact]
    public void Reader_extensions_wrap_paths_and_streams()
    {
        using var temp = new TempDirectory();
        var path = temp.File("list.csv");
        File.WriteAllText(path, "x");
        var reader = new RecordingReader();
        var profile = ProfileLoader.Parse("""{ "kind": "tabular", "name": "t", "currency": "USD", "columns": { "code": "C", "prices": { "List": "P" } } }""");

        reader.Read(path, profile);
        Assert.Equal("list.csv", reader.LastDocument!.FileName);

        using var stream = new MemoryStream([1, 2, 3]);
        reader.Read(stream, "other.csv", profile);
        Assert.Equal(3, reader.LastDocument!.Length);
    }

    private sealed class RecordingReader : ICatalogReader
    {
        public SourceDocument? LastDocument { get; private set; }

        public ReadResult Read(SourceDocument document, CatalogProfile profile)
        {
            LastDocument = document;
            return new CatalogSnapshotBuilder(profile.Name).AddSourceFile(document.Describe()).Build();
        }
    }
}
