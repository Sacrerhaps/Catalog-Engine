using CatalogEngine.Diff;
using CatalogEngine.Targets;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Targets;

/// <summary>Rollback restores catalog metadata too, and the journal knows which entries are in effect.</summary>
public sealed class RollbackStateTests : IDisposable
{
    private static readonly SourceFile OldList = new("northwind-2025.pdf", new string('a', 64), 1024);
    private static readonly SourceFile NewList = new("northwind-2026.pdf", new string('c', 64), 2048);

    private readonly TempDirectory _temp = new();
    private readonly ManualTime _time = new();

    public void Dispose() => _temp.Dispose();

    private static CatalogSnapshot Old() => Catalog.Snapshot(Catalog.Item("NW 01", 310m), Catalog.Item("NW 20", 210m)) with { SourceFiles = [OldList] };

    private static CatalogSnapshot New() => Catalog.Snapshot(Catalog.Item("NW 01", 325m), Catalog.Item("NW 40", 640m)) with { SourceFiles = [NewList] };

    public static TheoryData<string> Targets => ["memory", "json"];

    private ITarget Create(string kind) => kind == "json"
        ? JsonFileTarget.Initialize(_temp.File("target"), Old())
        : new InMemoryTarget(Old());

    [Theory]
    [MemberData(nameof(Targets))]
    public void Rollback_restores_the_catalog_source_files(string kind)
    {
        var target = Create(kind);
        var applier = new ChangeApplier(_time);

        var applied = applier.Apply(target, CatalogDiffer.Compare(Old(), New()), null, "alice");
        Assert.Equal([OldList, NewList], target.GetSnapshot().SourceFiles);

        var rollback = applier.Rollback(target, applied.Id, "bob");
        Assert.Equal([OldList], target.GetSnapshot().SourceFiles);

        applier.Rollback(target, rollback.Id, "carol");
        Assert.Equal([OldList, NewList], target.GetSnapshot().SourceFiles);
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void Rolling_back_a_rollback_puts_the_original_entry_back_in_effect(string kind)
    {
        var target = Create(kind);
        var applier = new ChangeApplier(_time);
        var applied = applier.Apply(target, CatalogDiffer.Compare(Old(), New()), null, "alice");
        var rollback = applier.Rollback(target, applied.Id, "bob");
        applier.Rollback(target, rollback.Id, "carol");

        // The import is live again, so it can be rolled back again.
        var again = applier.Rollback(target, applied.Id, "dave");

        Assert.Equal(applied.Id, again.Reverts);
        Assert.Equal(Old().Items, target.GetSnapshot().Items);
        Assert.Equal([OldList], target.GetSnapshot().SourceFiles);
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void A_source_file_stays_while_another_entry_from_it_is_in_effect(string kind)
    {
        // One change set applied in two steps: the unflagged changes first, then the held removal.
        var target = Create(kind);
        var applier = new ChangeApplier(_time);
        var changeSet = CatalogDiffer.Compare(Old(), New());
        var first = applier.Apply(target, changeSet, changeSet.Changes.Where(c => c.Flags == ChangeFlags.None).Select(c => c.Id), "alice");
        var second = applier.Apply(target, changeSet, changeSet.Changes.Where(c => c.Flags != ChangeFlags.None).Select(c => c.Id), "alice");
        Assert.Equal([OldList, NewList], target.GetSnapshot().SourceFiles);

        // The second step's removal still comes from the 2026 list, so rolling back the first step keeps the file.
        applier.Rollback(target, first.Id, "bob");
        Assert.Equal([OldList, NewList], target.GetSnapshot().SourceFiles);

        applier.Rollback(target, second.Id, "bob");
        Assert.Equal([OldList], target.GetSnapshot().SourceFiles);
    }

    [Fact]
    public void JournalHistory_knows_which_entries_are_undone()
    {
        var target = new InMemoryTarget(Old());
        var applier = new ChangeApplier(_time);
        var applied = applier.Apply(target, CatalogDiffer.Compare(Old(), New()), null, "alice");
        Assert.Empty(JournalHistory.ActiveRollbacks(target.GetJournal()));

        var rollback = applier.Rollback(target, applied.Id, "bob");
        Assert.Equal(rollback.Id, JournalHistory.FindActiveRollback(target.GetJournal(), applied.Id)?.Id);

        var redo = applier.Rollback(target, rollback.Id, "carol");
        var active = JournalHistory.ActiveRollbacks(target.GetJournal());
        Assert.False(active.ContainsKey(applied.Id));
        Assert.Equal(redo.Id, active[rollback.Id].Id);

        // The rollback that was undone cannot be undone twice.
        Assert.Contains(redo.Id, Assert.Throws<CatalogEngineException>(() => applier.Rollback(target, rollback.Id, "dave")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Entries_without_a_recorded_source_file_list_keep_the_old_behaviour()
    {
        var target = new InMemoryTarget(Old());
        var legacy = new JournalEntry
        {
            Id = "legacy",
            Actor = "alice",
            Utc = Catalog.Epoch,
            Operation = JournalOperation.Apply,
            SourceFiles = [NewList],
            Changes = [],
            Items = [],
        };

        target.Apply([], legacy);

        Assert.Equal([OldList, NewList], target.GetSnapshot().SourceFiles);
        var rollback = new ChangeApplier(_time).Rollback(target, "legacy", "bob");
        Assert.Equal(rollback.CatalogSourceFilesBefore, rollback.CatalogSourceFilesAfter);
        Assert.Equal([OldList, NewList], target.GetSnapshot().SourceFiles);
    }
}
