using CatalogEngine.Diff;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Model;

public class CatalogJsonTests
{
    [Fact]
    public void Snapshots_round_trip_with_canonical_prices_and_readable_text()
    {
        var snapshot = Catalog.Snapshot(
            Catalog.Item("NW 01", 22001.50m, name: "Şezlong İskele", attributes: new Dictionary<string, string> { ["Renk"] = "Kırmızı" }),
            Catalog.Item("NW 02", prices: new Dictionary<string, decimal> { ["A"] = 1m, ["B"] = 2.10m }));

        var json = CatalogJson.Serialize(snapshot);
        var copy = CatalogJson.Deserialize<CatalogSnapshot>(json);

        Assert.Equal(snapshot.Items, copy.Items);
        Assert.Equal(snapshot.SourceFiles, copy.SourceFiles);
        Assert.Equal(snapshot.CreatedUtc, copy.CreatedUtc);
        Assert.Contains("\"List\": 22001.5", json, StringComparison.Ordinal);
        Assert.Contains("Şezlong İskele", json, StringComparison.Ordinal);
        Assert.Contains("\"profileName\": \"northwind-test\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"series\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Change_sets_round_trip_with_string_enums_and_derived_fields()
    {
        var old = Catalog.Snapshot(Catalog.Item("NW 01", 100m), Catalog.Item("NW 11", 5m));
        var @new = Catalog.Snapshot(Catalog.Item("NW 01", 0m), Catalog.Item("NW 40", 1m), Catalog.Item("NW 50", 1m), Catalog.Item("NW-50", 2m));
        var changeSet = CatalogDiffer.Compare(old, @new);

        var json = CatalogJson.Serialize(changeSet);
        var copy = CatalogJson.Deserialize<ChangeSet>(json);

        Assert.Equal(changeSet.Changes, copy.Changes);
        Assert.Equal(changeSet.Summary, copy.Summary);
        Assert.Contains("\"kind\": \"changed\"", json, StringComparison.Ordinal);
        Assert.Contains("\"flags\": \"priceJump, suspiciousZero\"", json, StringComparison.Ordinal);
        Assert.Contains("\"flags\": \"keyCollision\"", json, StringComparison.Ordinal);
        Assert.Contains("\"deltaPercent\": -100", json, StringComparison.Ordinal);
        Assert.Contains("\"summary\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("isBlocked", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Files_are_read_and_written()
    {
        using var temp = new TempDirectory();
        var snapshot = Catalog.Snapshot(Catalog.Item("NW 01", 1m));
        var path = temp.File("nested/dir/snapshot.json");

        CatalogJson.WriteSnapshot(path, snapshot);
        Assert.Equal(snapshot.Items, CatalogJson.ReadSnapshot(path).Items);

        var changes = CatalogDiffer.Compare(CatalogSnapshot.Empty, snapshot);
        CatalogJson.WriteChangeSet(temp.File("changes.json"), changes);
        Assert.Equal(changes.Changes, CatalogJson.ReadChangeSet(temp.File("changes.json")).Changes);

        Assert.Contains("not found", Assert.Throws<CatalogEngineException>(() => CatalogJson.ReadSnapshot(temp.File("none.json"))).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "schemaVersion": 2, "items": [] }""", "schema version 2")]
    [InlineData("""{ "schemaVersion": 0, "items": [] }""", "schema version 0")]
    [InlineData("""{ "items": [ { "key": "nw-01", "code": "NW-01", "currency": "USD", "source": { "file": "f" } } ] }""", "not normalized")]
    [InlineData("""{ "items": [ { "key": "NW 01", "code": "NW-01", "currency": "USD", "prices": { "A": -1 }, "source": { "file": "f" } } ] }""", "negative")]
    [InlineData("""{ "items": [ { "key": "NW 01", "code": "NW-01", "source": { "file": "f" } } ] }""", "currency")]
    [InlineData("""{ "items": [ """, "invalid JSON")]
    [InlineData("null", "empty")]
    public void Invalid_snapshots_fail_with_a_clear_message(string json, string expected)
    {
        using var temp = new TempDirectory();
        var path = temp.File("bad.json");
        File.WriteAllText(path, json);

        var error = Assert.Throws<CatalogEngineException>(() => CatalogJson.ReadSnapshot(path));
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.StartsWith("bad.json", error.Message, StringComparison.Ordinal);
    }
}
