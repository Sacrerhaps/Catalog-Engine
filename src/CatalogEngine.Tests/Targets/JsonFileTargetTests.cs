using CatalogEngine.Diff;
using CatalogEngine.Targets;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Targets;

public sealed class JsonFileTargetTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly ManualTime _time = new();

    private static CatalogSnapshot Old() => Catalog.Snapshot(Catalog.Item("NW 01", 310m), Catalog.Item("NW 20", 210m));

    private static CatalogSnapshot New() => Catalog.Snapshot(
        Catalog.Item("NW 01", 325m, name: "Şezlong İskele", attributes: new Dictionary<string, string> { ["Renk"] = "Kırmızı" }),
        Catalog.Item("NW 40", 640m));

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Initialize_creates_an_empty_or_seeded_catalog_once()
    {
        var empty = JsonFileTarget.Initialize(_temp.File("empty"), time: _time);
        Assert.True(empty.IsInitialized);
        Assert.Empty(empty.GetSnapshot().Items);
        Assert.Equal(Catalog.Epoch, empty.GetSnapshot().CreatedUtc);
        Assert.Empty(empty.GetJournal());

        var seeded = JsonFileTarget.Initialize(_temp.File("seeded"), Old());
        Assert.Equal(Old().Items, seeded.GetSnapshot().Items);

        Assert.Throws<CatalogEngineException>(() => JsonFileTarget.Initialize(_temp.File("seeded"), Old()));
        var duplicate = Catalog.Snapshot(Catalog.Item("NW 01", 1m), Catalog.Item("NW-01", 2m));
        Assert.Throws<CatalogEngineException>(() => JsonFileTarget.Initialize(_temp.File("dup"), duplicate));
        Assert.False(Directory.Exists(_temp.File("dup")));
    }

    [Fact]
    public void Reading_an_uninitialized_target_explains_what_to_do()
    {
        var error = Assert.Throws<CatalogEngineException>(() => new JsonFileTarget(_temp.File("missing")).GetSnapshot());
        Assert.Contains("Initialize", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_and_rollback_persist_catalog_and_journal_lines()
    {
        var target = JsonFileTarget.Initialize(_temp.File("t"), Old());
        var applier = new ChangeApplier(_time);

        var applied = applier.Apply(target, CatalogDiffer.Compare(Old(), New()), null, "alice");
        var reopened = new JsonFileTarget(_temp.File("t"));

        Assert.Equal(New().Items, reopened.GetSnapshot().Items);
        Assert.Equal(Catalog.Epoch, reopened.GetSnapshot().CreatedUtc);
        var journal = reopened.GetJournal();
        var entry = Assert.Single(journal);
        Assert.Equal(applied, entry with
        {
            Changes = applied.Changes,
            Items = applied.Items,
            SourceFiles = applied.SourceFiles,
            CatalogSourceFilesBefore = applied.CatalogSourceFilesBefore,
            CatalogSourceFilesAfter = applied.CatalogSourceFilesAfter,
        });
        Assert.Equal(applied.Changes, entry.Changes);
        Assert.Equal(applied.Items, entry.Items);
        Assert.Equal(applied.CatalogSourceFilesBefore, entry.CatalogSourceFilesBefore);
        Assert.Equal(applied.CatalogSourceFilesAfter, entry.CatalogSourceFilesAfter);

        // Turkish text stays readable on disk instead of becoming \u escapes.
        Assert.Contains("Şezlong İskele", File.ReadAllText(reopened.CatalogPath), StringComparison.Ordinal);
        Assert.Contains("Kırmızı", File.ReadAllText(reopened.JournalPath), StringComparison.Ordinal);

        _time.Advance(TimeSpan.FromMinutes(5));
        applier.Rollback(reopened, applied.Id, "bob");
        Assert.Equal(Old().Items, new JsonFileTarget(_temp.File("t")).GetSnapshot().Items);
        Assert.Equal(2, File.ReadAllLines(reopened.JournalPath).Length);
        Assert.Empty(Directory.GetFiles(_temp.File("t"), "*.tmp-*"));
    }

    [Fact]
    public void Apply_with_stale_state_writes_nothing()
    {
        var target = JsonFileTarget.Initialize(_temp.File("t"), Old());
        var stale = new JournalEntry
        {
            Id = "stale",
            Actor = "alice",
            Utc = Catalog.Epoch,
            Operation = JournalOperation.Apply,
            Changes = [],
            Items = [new ItemTransition("NW 01", Catalog.Item("NW 01", 1m), null)],
        };
        var before = File.ReadAllText(target.CatalogPath);

        Assert.Throws<TargetConcurrencyException>(() => target.Apply([], stale));

        Assert.Equal(before, File.ReadAllText(target.CatalogPath));
        Assert.False(File.Exists(target.JournalPath));
    }

    [Fact]
    public void A_second_writer_is_refused_while_the_lock_is_held()
    {
        var target = JsonFileTarget.Initialize(_temp.File("t"), Old());
        var changeSet = CatalogDiffer.Compare(Old(), New());

        using (new FileStream(Path.Combine(target.Directory, ".catalog.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<TargetConcurrencyException>(() => new ChangeApplier(_time).Apply(target, changeSet, null, "alice"));
        }

        new ChangeApplier(_time).Apply(target, changeSet, null, "alice");
        Assert.Single(target.GetJournal());
    }

    [Fact]
    public void Corrupt_or_newer_journal_lines_are_reported_with_their_location()
    {
        var target = JsonFileTarget.Initialize(_temp.File("t"), Old());
        File.WriteAllText(target.JournalPath, "\n{ not json\n");
        var error = Assert.Throws<CatalogEngineException>(() => target.GetJournal());
        Assert.Contains("journal.jsonl line 2", error.Message, StringComparison.Ordinal);

        File.WriteAllText(target.JournalPath, """{"schemaVersion":99,"id":"x","actor":"a","utc":"2026-01-01T00:00:00Z","operation":"apply","changes":[],"items":[]}""");
        Assert.Contains("schema version 99", Assert.Throws<CatalogEngineException>(() => target.GetJournal()).Message, StringComparison.Ordinal);
    }
}
