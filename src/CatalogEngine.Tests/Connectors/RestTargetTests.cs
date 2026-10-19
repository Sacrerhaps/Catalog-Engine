using System.Net;
using System.Text.Json;
using CatalogEngine.Connectors.Contract;
using CatalogEngine.Connectors.Contract.Conformance;
using CatalogEngine.Connectors.Contract.Reference;
using CatalogEngine.Connectors.Rest;
using CatalogEngine.Diff;
using CatalogEngine.Profiles;
using CatalogEngine.Readers;
using CatalogEngine.Reading;
using CatalogEngine.Targets;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Connectors;

/// <summary>
/// <see cref="RestTarget"/> against an in-memory store (<see cref="ReferenceTarget"/>, an HTTP handler: no port, no
/// process). The first test proves that store passes the conformance kit, so everything else is tested against a store
/// that follows the contract.
/// </summary>
public sealed class RestTargetTests : IDisposable
{
    private static readonly Uri Base = new("https://store.test/api/catalog/v1");
    private const string ApiKey = "rest-target-test-key-0123456789abcdef";

    private readonly List<IDisposable> _disposables = [];

    public void Dispose()
    {
        foreach (var disposable in _disposables)
        {
            disposable.Dispose();
        }
    }

    private static TargetItem StoreItem(string key, string price, string? code = null, bool active = true, string? name = null, string currency = "USD") => new()
    {
        Key = key,
        Code = code ?? key.Replace(' ', '-'),
        Name = name ?? $"Northwind {key}",
        Prices = new Dictionary<string, string> { ["List"] = price },
        Currency = currency,
        Active = active,
    };

    private static ReferenceTarget Store(params TargetItem[] items) => new(Base, ApiKey, items);

    private (RestTarget Target, InMemoryTargetJournal Journal) Connect(HttpMessageHandler handler, int attempts = 3, string key = ApiKey)
    {
        var http = new HttpClient(handler, disposeHandler: false);
        _disposables.Add(http);
        var journal = new InMemoryTargetJournal();
        var target = new RestTarget(http, new RestTargetOptions { BaseUri = Base, ApiKey = key, MaxAttempts = attempts, RetryDelay = TimeSpan.Zero }, journal);
        return (target, journal);
    }

    private static CatalogItem Engine(string code, decimal list, string? name = null) => Catalog.Item(code, list, name ?? $"Northwind {CatalogKey.Normalize(code)}");

    [Fact]
    public async Task The_in_memory_store_these_tests_use_passes_the_conformance_kit()
    {
        var store = Store(StoreItem("NW 01", "310.00"));
        using var http = new HttpClient(store, disposeHandler: false);
        var options = new ConformanceOptions { LockField = (key, entry, _) => { store.AddLocks(key, entry); return Task.CompletedTask; } };

        var report = await TargetConformance.RunAsync(http, Base, ApiKey, options);

        Assert.True(report.Passed, report.ToString());
        Assert.All(report.Checks, c => Assert.Equal(ConformanceOutcome.Passed, c.Outcome));
    }

    [Fact]
    public void The_engine_sees_active_items_with_numeric_prices_and_the_stores_locks()
    {
        var store = Store(StoreItem("NW 01", "310.00"), StoreItem("NW 02", "355.00", active: false), StoreItem("NW-03", "120.50"));
        store.AddLocks("NW 01", "price:List");
        store.AddLocks("NW 02", "active");
        var (target, _) = Connect(store);

        var snapshot = target.GetSnapshot();

        Assert.Equal(["NW 01", "NW 03"], snapshot.Items.Select(i => i.Key));
        Assert.Equal(310m, snapshot.Items[0].Prices["List"]);
        Assert.Equal("NW-03", snapshot.Items[1].Code);
        Assert.Equal("store", snapshot.Items[0].Source.File);
        Assert.Equal(["price:List"], snapshot.Locks["NW 01"]);
        Assert.Equal(["active"], snapshot.Locks["NW 02"]);
    }

    [Fact]
    public void Values_the_store_locked_are_flagged_and_held()
    {
        var store = Store(StoreItem("NW 01", "310.00"), StoreItem("NW 02", "355.00", active: false));
        store.AddLocks("NW 01", "price:List");
        store.AddLocks("NW 02", "active");
        var (target, _) = Connect(store);

        var changes = CatalogDiffer.Compare(target.GetSnapshot(), Catalog.Snapshot(Engine("NW-01", 320), Engine("NW-02", 355)));

        Assert.All(changes.Changes, c => Assert.True(c.Flags.HasFlag(ChangeFlags.TargetLocked), c.ToString()));
        Assert.Equal(2, changes.Changes.Count);
    }

    [Fact]
    public void Apply_sends_one_change_set_and_journals_the_stores_receipt()
    {
        var store = Store(StoreItem("NW 01", "310.00"), StoreItem("NW 02", "355.00"), StoreItem("NW 03", "99.00"));
        var (target, journal) = Connect(store);
        var changes = CatalogDiffer.Compare(
            target.GetSnapshot(),
            Catalog.Snapshot(Engine("NW-01", 320), Engine("NW-02", 355, "Aria high back"), Engine("NW-04", 640)));

        var entry = new ChangeApplier().Apply(target, changes, changes.Changes.Select(c => c.Id), "tester");

        var items = store.Items.ToDictionary(i => i.Key);
        Assert.Equal("320.00", items["NW 01"].Prices["List"]);
        Assert.Equal("Aria high back", items["NW 02"].Name);
        Assert.False(items["NW 03"].Active);
        Assert.Equal("99.00", items["NW 03"].Prices["List"]);
        Assert.True(items["NW 04"].Active);
        Assert.Equal("640.00", items["NW 04"].Prices["List"]);

        var receipt = Assert.Single(store.Journal);
        Assert.Equal(entry.Id, receipt.ChangeSetId);
        var journaled = Assert.Single(journal.Load());
        Assert.Equal(entry.Id, journaled.Id);
        Assert.Equal(receipt.ReceiptId, journaled.TargetReceiptId);
        Assert.Equal(journaled.Id, Assert.Single(target.GetJournal()).Id);
    }

    [Fact]
    public void Writes_go_to_the_key_the_store_uses()
    {
        var store = Store(StoreItem("NW-01", "310.00", code: "NW-01"));
        var (target, _) = Connect(store);
        var changes = CatalogDiffer.Compare(target.GetSnapshot(), Catalog.Snapshot(Engine("NW-01", 330)));

        new ChangeApplier().Apply(target, changes, null, "tester");

        var item = Assert.Single(store.Items);
        Assert.Equal(("NW-01", "330.00"), (item.Key, item.Prices["List"]));
    }

    [Fact]
    public void Rollback_sends_the_inverse_and_activates_a_removed_item_again()
    {
        var store = Store(StoreItem("NW 01", "310.00"), StoreItem("NW 03", "99.00"));
        var (target, journal) = Connect(store);
        var before = target.GetSnapshot();
        var changes = CatalogDiffer.Compare(before, Catalog.Snapshot(Engine("NW-01", 320), Engine("NW-04", 640)));
        var applier = new ChangeApplier();
        var applied = applier.Apply(target, changes, changes.Changes.Select(c => c.Id), "tester");

        var rollback = applier.Rollback(target, applied.Id, "tester");

        var items = store.Items.ToDictionary(i => i.Key);
        Assert.Equal("310.00", items["NW 01"].Prices["List"]);
        Assert.True(items["NW 03"].Active);
        Assert.False(items["NW 04"].Active); // created, then deactivated: nothing is deleted
        var after = target.GetSnapshot();
        Assert.Equal(before.Items.Count, after.Items.Count);
        Assert.All(before.Items.Zip(after.Items), pair => Assert.True(pair.First.ContentEquals(pair.Second), pair.ToString()));

        Assert.Equal(applied.Id, rollback.Reverts);
        Assert.Equal(2, store.Journal.Count);
        Assert.Equal([applied.Id, rollback.Id], journal.Load().Select(e => e.Id));
        Assert.Throws<CatalogEngineException>(() => applier.Rollback(target, applied.Id, "tester"));
    }

    [Fact]
    public void Adding_a_key_the_store_holds_inactive_activates_it_and_brings_it_up_to_date()
    {
        var stale = StoreItem("NW 05", "200.00", active: false, name: "Old name") with
        {
            Attributes = new Dictionary<string, string> { ["Color"] = "Red" },
        };
        var store = Store(stale);
        var (target, _) = Connect(store);
        var wanted = Catalog.Item("NW-05", 210, "New name", attributes: new Dictionary<string, string> { ["Material"] = "Oak" });
        var changes = CatalogDiffer.Compare(target.GetSnapshot(), Catalog.Snapshot(wanted));
        var added = Assert.Single(changes.Changes);
        Assert.Equal(ChangeKind.Added, added.Kind);

        new ChangeApplier().Apply(target, changes, null, "tester");

        var item = Assert.Single(store.Items);
        Assert.True(item.Active);
        Assert.Equal(("NW 05", "NW-05", "New name", "210.00"), (item.Key, item.Code, item.Name, item.Prices["List"]));
        Assert.Equal(new Dictionary<string, string> { ["Material"] = "Oak" }, item.Attributes);
        Assert.True(Assert.Single(target.GetSnapshot().Items).ContentEquals(wanted));
    }

    [Fact]
    public void A_store_edit_after_the_engines_read_is_a_conflict_and_nothing_is_applied()
    {
        var store = Store(StoreItem("NW 01", "310.00"), StoreItem("NW 02", "355.00"));
        var gate = new HookHandler(store) { BeforePost = () => store.Edit("NW 01", i => i with { Prices = new Dictionary<string, string> { ["List"] = "315.00" } }) };
        var (target, journal) = Connect(gate);
        var changes = CatalogDiffer.Compare(target.GetSnapshot(), Catalog.Snapshot(Engine("NW-01", 320), Engine("NW-02", 360)));
        var priceChange = changes.Changes.Single(c => c.Key == "NW 01");

        var ex = Assert.Throws<ApplyConflictException>(() => new ChangeApplier().Apply(target, changes, null, "tester"));

        var conflict = Assert.Single(ex.Conflicts);
        Assert.Equal((priceChange.Id, "NW 01", "price:List", "310", "315.00"), (conflict.ChangeId, conflict.Key, conflict.Field, conflict.Expected, conflict.Actual));
        Assert.True(conflict.CanForce);
        Assert.Equal("355.00", store.Items.Single(i => i.Key == "NW 02").Prices["List"]); // all or nothing
        Assert.Empty(store.Journal);
        Assert.Empty(journal.Load());
    }

    [Fact]
    public void A_forced_apply_overwrites_the_value_it_read()
    {
        var store = Store(StoreItem("NW 01", "310.00"));
        var (target, journal) = Connect(store);
        var changes = CatalogDiffer.Compare(target.GetSnapshot(), Catalog.Snapshot(Engine("NW-01", 320)));
        store.Edit("NW 01", i => i with { Prices = new Dictionary<string, string> { ["List"] = "315.00" } });

        Assert.Throws<ApplyConflictException>(() => new ChangeApplier().Apply(target, changes, null, "tester"));
        var entry = new ChangeApplier().Apply(target, changes, null, "tester", new ApplyOptions { Force = true });

        Assert.True(entry.Forced);
        Assert.Equal("320.00", Assert.Single(store.Items).Prices["List"]);
        Assert.Single(journal.Load());
    }

    [Fact]
    public void A_lost_answer_is_sent_again_with_the_same_change_set_id_and_applied_once()
    {
        var store = Store(StoreItem("NW 01", "310.00"));
        var flaky = new HookHandler(store) { LoseAnswers = 1 };
        var (target, journal) = Connect(flaky);
        var changes = CatalogDiffer.Compare(target.GetSnapshot(), Catalog.Snapshot(Engine("NW-01", 320)));

        var entry = new ChangeApplier().Apply(target, changes, null, "tester");

        Assert.Equal(2, flaky.ChangeSetIds.Count);
        Assert.All(flaky.ChangeSetIds, id => Assert.Equal(entry.Id, id));
        var receipt = Assert.Single(store.Journal);
        Assert.Equal(receipt.ReceiptId, Assert.Single(journal.Load()).TargetReceiptId);
        Assert.Equal("320.00", Assert.Single(store.Items).Prices["List"]);
    }

    [Fact]
    public void A_store_that_never_confirms_leaves_nothing_journaled()
    {
        var store = Store(StoreItem("NW 01", "310.00"));
        var down = new HookHandler(store) { FailPosts = true };
        var (target, journal) = Connect(down, attempts: 2);
        var changes = CatalogDiffer.Compare(target.GetSnapshot(), Catalog.Snapshot(Engine("NW-01", 320)));

        var ex = Assert.Throws<CatalogEngineException>(() => new ChangeApplier().Apply(target, changes, null, "tester"));

        Assert.Contains("may or may not have been applied", ex.Message, StringComparison.Ordinal);
        Assert.Equal(2, down.ChangeSetIds.Count);
        Assert.Empty(journal.Load());
    }

    [Fact]
    public void Values_the_api_cannot_carry_are_refused_before_anything_is_sent()
    {
        var store = Store(StoreItem("NW 01", "310.00"));
        var spy = new HookHandler(store);
        var (target, _) = Connect(spy);
        var changes = CatalogDiffer.Compare(target.GetSnapshot(), Catalog.Snapshot(Engine("NW-01", 310.12345678901m)));

        var ex = Assert.Throws<CatalogEngineException>(() => new ChangeApplier().Apply(target, changes, null, "tester"));

        Assert.Contains("NW 01 price:List", ex.Message, StringComparison.Ordinal);
        Assert.Empty(spy.ChangeSetIds);
    }

    [Fact]
    public void A_value_the_store_cannot_hold_exactly_is_refused_not_rounded()
    {
        var store = Store(StoreItem("NW 01", "310.00"));
        var (target, journal) = Connect(store);
        var changes = CatalogDiffer.Compare(target.GetSnapshot(), Catalog.Snapshot(Engine("NW-01", 310.555m)));

        var ex = Assert.Throws<CatalogEngineException>(() => new ChangeApplier().Apply(target, changes, null, "tester"));

        Assert.Contains("unsupported_value", ex.Message, StringComparison.Ordinal);
        Assert.Equal("310.00", Assert.Single(store.Items).Prices["List"]);
        Assert.Empty(journal.Load());
    }

    [Fact]
    public void A_refused_key_is_reported_and_the_connection_check_says_why()
    {
        var store = Store(StoreItem("NW 01", "310.00"));
        var (target, _) = Connect(store, key: "wrong-key");

        var ex = Assert.Throws<CatalogEngineException>(target.GetSnapshot);
        var check = target.CheckConnection();

        Assert.Contains("401", ex.Message, StringComparison.Ordinal);
        Assert.False(check.Succeeded);
        Assert.Contains("401", check.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_connection_check_uses_health_or_falls_back_to_the_catalog()
    {
        var (withHealth, _) = Connect(Store(StoreItem("NW 01", "310.00")));
        var (withoutHealth, _) = Connect(new ReferenceTarget(Base, ApiKey, [StoreItem("NW 01", "310.00"), StoreItem("NW 02", "1", active: false)]) { HealthEnabled = false });

        var healthy = withHealth.CheckConnection();
        var fallback = withoutHealth.CheckConnection();

        Assert.True(healthy.Succeeded, healthy.Message);
        Assert.Equal("Reference target", healthy.StoreName);
        Assert.True(fallback.Succeeded, fallback.Message);
        Assert.Equal((2, 1), (fallback.ItemCount, fallback.ActiveCount));
    }

    [Fact]
    public void An_unreachable_store_is_reported()
    {
        var (target, _) = Connect(new HookHandler(Store()) { Unreachable = true });

        var ex = Assert.Throws<CatalogEngineException>(target.GetSnapshot);

        Assert.Contains("cannot be reached", ex.Message, StringComparison.Ordinal);
        Assert.False(target.CheckConnection().Succeeded);
    }

    [Theory]
    [InlineData("http://store.example/api/catalog/v1", false)]
    [InlineData("https://store.example/api/catalog/v1", true)]
    [InlineData("http://localhost:5000/api/catalog/v1", true)]
    [InlineData("http://127.0.0.1:5000/api/catalog/v1", true)]
    public void An_api_key_travels_over_https_or_to_a_local_host_only(string url, bool allowed)
    {
        using var http = new HttpClient();
        var options = new RestTargetOptions { BaseUri = new Uri(url), ApiKey = ApiKey };

        if (allowed)
        {
            Assert.NotNull(new RestTarget(http, options, new InMemoryTargetJournal()));
        }
        else
        {
            Assert.Throws<ArgumentException>(() => new RestTarget(http, options, new InMemoryTargetJournal()));
        }
    }

    [Fact]
    public void A_json_lines_journal_keeps_entries_and_receipts()
    {
        using var temp = new TempDirectory();
        var store = Store(StoreItem("NW 01", "310.00"));
        using var http = new HttpClient(store, disposeHandler: false);
        var path = temp.File("journal/store.jsonl");
        var target = new RestTarget(http, new RestTargetOptions { BaseUri = Base, ApiKey = ApiKey }, new JsonLinesTargetJournal(path));
        var changes = CatalogDiffer.Compare(target.GetSnapshot(), Catalog.Snapshot(Engine("NW-01", 320)));

        var entry = new ChangeApplier().Apply(target, changes, null, "tester");
        var reloaded = new JsonLinesTargetJournal(path).Load();

        var journaled = Assert.Single(reloaded);
        Assert.Equal(entry.Id, journaled.Id);
        Assert.Equal(Assert.Single(store.Journal).ReceiptId, journaled.TargetReceiptId);
        Assert.Equal(entry.Changes.Single().Id, journaled.Changes.Single().Id);
    }

    [Fact]
    public void The_sample_price_list_goes_to_a_store_and_back()
    {
        var profile = ProfileLoader.Load(RepoPaths.Combine("samples", "profiles", "northwind-pdf.json"));
        var document = SourceDocument.Open(RepoPaths.Combine("samples", "northwind-pricelist.pdf"));
        var read = ReaderFactory.Create(profile, document.FileName).Read(document, profile).Snapshot;

        // Last year's store: every item 5% cheaper, under the store's own keys.
        var store = Store([.. read.Items.Select(i => new TargetItem
        {
            Key = i.Code,
            Code = i.Code,
            Series = i.Series,
            Name = i.Name,
            Attributes = i.Attributes,
            Prices = i.Prices.ToDictionary(p => p.Key, p => Money.ToCanonicalString(Math.Round(p.Value / 1.05m, 0))),
            Currency = i.Currency,
            Active = true,
        })]);
        var (target, _) = Connect(store);
        var changes = CatalogDiffer.Compare(target.GetSnapshot(), read);
        Assert.NotEmpty(changes.Changes);

        var applier = new ChangeApplier();
        var entry = applier.Apply(target, changes, changes.Changes.Where(c => !c.IsBlocked).Select(c => c.Id), "tester");
        Assert.True(CatalogDiffer.Compare(target.GetSnapshot(), read).IsEmpty);

        applier.Rollback(target, entry.Id, "tester");
        Assert.Equal(changes.Changes.Select(c => c.Id), CatalogDiffer.Compare(target.GetSnapshot(), read).Changes.Select(c => c.Id));
    }

    /// <summary>Sits between the target and the store to simulate what networks and other writers do.</summary>
    private sealed class HookHandler(HttpMessageHandler store) : DelegatingHandler(store)
    {
        public Action? BeforePost { get; init; }

        /// <summary>How many posts reach the store but lose their answer.</summary>
        public int LoseAnswers { get; set; }

        /// <summary>Every post fails with 503 without reaching the store.</summary>
        public bool FailPosts { get; init; }

        /// <summary>Every request fails as if the host were down.</summary>
        public bool Unreachable { get; init; }

        public List<string> ChangeSetIds { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Unreachable)
            {
                throw new HttpRequestException("Connection refused (store.test:443)");
            }

            if (request.Method != HttpMethod.Post)
            {
                return await base.SendAsync(request, cancellationToken);
            }

            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            using (var json = JsonDocument.Parse(body))
            {
                ChangeSetIds.Add(json.RootElement.GetProperty("changeSetId").GetString()!);
            }

            if (FailPosts)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            BeforePost?.Invoke();
            var response = await base.SendAsync(request, cancellationToken);
            if (LoseAnswers > 0)
            {
                LoseAnswers--;
                response.Dispose();
                throw new HttpRequestException("The response ended prematurely.");
            }

            return response;
        }
    }
}
