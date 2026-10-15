using System.Text.Json.Nodes;
using CatalogEngine.Cli;
using CatalogEngine.Diff;
using CatalogEngine.Targets;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Diff;

/// <summary>Values a target protects (set by hand in the store) are held for review, never overwritten silently.</summary>
public sealed class TargetLockTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static CatalogItem Chair(decimal list = 310m, decimal leather = 390m, string name = "Aria chair", string color = "Black") =>
        Catalog.Item(
            "NW-01",
            prices: new Dictionary<string, decimal> { ["List"] = list, ["Leather"] = leather },
            name: name,
            attributes: new Dictionary<string, string> { ["Color"] = color });

    private static CatalogSnapshot Store(params (string Key, string[] Locks)[] locks) =>
        Catalog.Snapshot(Chair(), Catalog.Item("NW-02", 100m)) with
        {
            Locks = locks.ToDictionary(l => l.Key, l => (IReadOnlyList<string>)l.Locks),
        };

    private static CatalogSnapshot Supplier() =>
        Catalog.Snapshot(Chair(list: 320m, leather: 400m, name: "Aria chair II", color: "Grey"), Catalog.Item("NW-03", 50m));

    private static Dictionary<string, ChangeFlags> FlagsByField(ChangeSet changeSet, string key) =>
        changeSet.Changes.Where(c => c.Key == key).ToDictionary(c => c.Field, c => c.Flags);

    [Fact]
    public void A_locked_field_is_flagged_and_explained_while_the_rest_of_the_item_is_not()
    {
        var changeSet = CatalogDiffer.Compare(Store(("NW 01", ["price:List"])), Supplier());
        var flags = FlagsByField(changeSet, "NW 01");

        Assert.Equal(ChangeFlags.TargetLocked, flags[ItemField.Price("List")]);
        Assert.Equal(ChangeFlags.None, flags[ItemField.Price("Leather")]);
        Assert.Equal(ChangeFlags.None, flags[ItemField.Name]);
        var locked = changeSet.Changes.Single(c => c.Field == ItemField.Price("List"));
        Assert.Contains("set by hand", locked.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void Wildcards_cover_every_price_or_attribute_and_item_covers_everything()
    {
        var prices = FlagsByField(CatalogDiffer.Compare(Store(("NW 01", ["price:*"])), Supplier()), "NW 01");
        Assert.All(prices.Where(p => p.Key.StartsWith(ItemField.PricePrefix, StringComparison.Ordinal)), p => Assert.Equal(ChangeFlags.TargetLocked, p.Value));
        Assert.Equal(ChangeFlags.None, prices[ItemField.Attribute("Color")]);

        var attributes = FlagsByField(CatalogDiffer.Compare(Store(("NW 01", ["attr:*"])), Supplier()), "NW 01");
        Assert.Equal(ChangeFlags.TargetLocked, attributes[ItemField.Attribute("Color")]);
        Assert.Equal(ChangeFlags.None, attributes[ItemField.Name]);

        var whole = FlagsByField(CatalogDiffer.Compare(Store(("NW 01", ["item"])), Supplier()), "NW 01");
        Assert.All(whole.Values, f => Assert.Equal(ChangeFlags.TargetLocked, f));
    }

    [Fact]
    public void Removal_is_locked_by_item_or_active_only()
    {
        // NW 02 is missing from the supplier's list. A hand-set price does not stop the removal from being reviewed
        // as a removal; a locked listing adds TargetLocked.
        Assert.Equal(ChangeFlags.Removed, FlagsByField(CatalogDiffer.Compare(Store(("NW 02", ["price:List"])), Supplier()), "NW 02")[ItemField.Item]);
        Assert.Equal(ChangeFlags.Removed | ChangeFlags.TargetLocked, FlagsByField(CatalogDiffer.Compare(Store(("NW 02", ["active"])), Supplier()), "NW 02")[ItemField.Item]);
        Assert.Equal(ChangeFlags.Removed | ChangeFlags.TargetLocked, FlagsByField(CatalogDiffer.Compare(Store(("NW 02", ["item"])), Supplier()), "NW 02")[ItemField.Item]);

        // "active" is about the listing, not the fields.
        Assert.All(FlagsByField(CatalogDiffer.Compare(Store(("NW 01", ["active"])), Supplier()), "NW 01").Values, f => Assert.Equal(ChangeFlags.None, f & ChangeFlags.TargetLocked));
    }

    [Fact]
    public void An_addition_is_locked_when_the_target_protects_the_listing_of_that_key()
    {
        // The store took NW 03 off sale by hand (an inactive item its connector does not list) and locked it.
        var changeSet = CatalogDiffer.Compare(Store(("NW 03", ["active"])), Supplier());

        Assert.Equal(ChangeFlags.TargetLocked, FlagsByField(changeSet, "NW 03")[ItemField.Item]);
    }

    [Fact]
    public void Only_the_old_side_locks_count()
    {
        var lockedSupplier = Supplier() with { Locks = new Dictionary<string, IReadOnlyList<string>> { ["NW 01"] = ["item"] } };

        var changeSet = CatalogDiffer.Compare(Store(), lockedSupplier);

        Assert.DoesNotContain(changeSet.Changes, c => c.Flags.HasFlag(ChangeFlags.TargetLocked));
        Assert.Empty(changeSet.Old.Locks);
    }

    [Fact]
    public void The_change_set_records_the_locks_of_the_changed_keys_only()
    {
        var store = Store(("NW 01", ["name"]), ("NW 09", ["item"]));

        var changeSet = CatalogDiffer.Compare(store, Supplier());

        Assert.Equal(["NW 01"], changeSet.Old.Locks.Keys);
        Assert.Equal(["name"], changeSet.Old.Locks["NW 01"]);
        Assert.Empty(changeSet.New.Locks);
    }

    [Fact]
    public void Locks_survive_the_change_file_and_their_flags_are_verified_again()
    {
        var changeSet = CatalogDiffer.Compare(Store(("NW 01", ["price:List"])), Supplier());
        var path = _temp.File("changes.json");
        CatalogJson.WriteChangeSet(path, changeSet);

        var read = CatalogJson.ReadChangeSet(path);
        ChangeApplier.Verify(read);
        Assert.Equal(["price:List"], read.Old.Locks["NW 01"]);

        // Removing the flag, or the lock it was derived from, must not release the held change.
        var stripped = read with { Changes = read.Changes.Select(c => c with { Flags = c.Flags & ~ChangeFlags.TargetLocked }).ToList() };
        Assert.Contains("TargetLocked", Assert.Throws<CatalogEngineException>(() => ChangeApplier.Verify(stripped)).Message, StringComparison.Ordinal);

        var json = JsonNode.Parse(File.ReadAllText(path))!;
        json["old"]!.AsObject().Remove("locks");
        File.WriteAllText(path, json.ToJsonString());
        Assert.Throws<CatalogEngineException>(() => ChangeApplier.Verify(CatalogJson.ReadChangeSet(path)));
    }

    [Fact]
    public void A_lock_is_a_review_hint_and_an_approved_change_is_applied()
    {
        var store = Store(("NW 01", ["price:List"]));
        var target = new InMemoryTarget(store);
        var changeSet = CatalogDiffer.Compare(store, Supplier());
        var locked = changeSet.Changes.Single(c => c.Flags.HasFlag(ChangeFlags.TargetLocked));

        new ChangeApplier().Apply(target, changeSet, [locked.Id], "alice");

        Assert.Equal(320m, target.GetSnapshot().ToDictionary()["NW 01"].Prices["List"]);
    }

    [Fact]
    public void The_cli_holds_a_locked_change_until_it_is_selected()
    {
        var targetDir = _temp.File("target");
        var oldPath = _temp.File("old.json");
        var newPath = _temp.File("new.json");
        var changesPath = _temp.File("changes.json");
        var store = Catalog.Snapshot(Chair()) with { Locks = new Dictionary<string, IReadOnlyList<string>> { ["NW 01"] = ["name"] } };
        CatalogJson.WriteSnapshot(oldPath, store);
        CatalogJson.WriteSnapshot(newPath, Catalog.Snapshot(Chair(name: "Aria chair II")));

        Assert.Equal(CliApp.Success, Run("init", targetDir, "--from", oldPath).Code);
        Assert.Equal(CliApp.Success, Run("diff", Path.Combine(targetDir, "catalog.json"), newPath, "--changes", changesPath, "-o", _temp.File("report.md")).Code);

        var held = Run("apply", changesPath, "--target", targetDir);
        Assert.Equal(CliApp.Refused, held.Code);
        Assert.Contains("Held for review (TargetLocked)", held.Out, StringComparison.Ordinal);
        Assert.Equal("Aria chair", new JsonFileTarget(targetDir).GetSnapshot().ToDictionary()["NW 01"].Name);

        var id = CatalogJson.ReadChangeSet(changesPath).Changes.Single().Id;
        Assert.Equal(CliApp.Success, Run("apply", changesPath, "--target", targetDir, "--only", id).Code);
        Assert.Equal("Aria chair II", new JsonFileTarget(targetDir).GetSnapshot().ToDictionary()["NW 01"].Name);
    }

    [Fact]
    public void Snapshot_locks_are_normalized_and_left_out_of_json_when_empty()
    {
        var snapshot = Catalog.Snapshot(Chair()) with
        {
            Locks = new Dictionary<string, IReadOnlyList<string>> { ["NW 01"] = [" name ", "price:List", "name"], ["NW 02"] = [] },
        };

        Assert.Equal(["name", "price:List"], snapshot.Locks["NW 01"]);
        Assert.False(snapshot.Locks.ContainsKey("NW 02"));
        Assert.DoesNotContain("\"locks\"", CatalogJson.Serialize(Catalog.Snapshot(Chair())), StringComparison.Ordinal);

        var roundTripped = CatalogJson.Deserialize<CatalogSnapshot>(CatalogJson.Serialize(snapshot));
        Assert.Equal(["name", "price:List"], roundTripped.Locks["NW 01"]);
    }

    [Fact]
    public void Invalid_locks_are_refused()
    {
        Assert.Throws<ArgumentException>(() => CatalogSnapshot.Empty with { Locks = new Dictionary<string, IReadOnlyList<string>> { ["nw-01"] = ["name"] } });
        Assert.Throws<ArgumentException>(() => CatalogSnapshot.Empty with { Locks = new Dictionary<string, IReadOnlyList<string>> { ["NW 01"] = [" "] } });
        Assert.Throws<CatalogEngineException>(() => CatalogJson.Deserialize<CatalogSnapshot>("""{"items":[],"locks":{"NW 01":[null]}}"""));
    }

    private static (int Code, string Out, string Err) Run(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = CliApp.Run(args, stdout, stderr, new ManualTime());
        return (code, stdout.ToString(), stderr.ToString());
    }
}
