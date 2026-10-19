using System.Net;
using System.Text.RegularExpressions;
using CatalogEngine.Connectors.Contract;
using CatalogEngine.Connectors.Contract.Reference;
using CatalogEngine.Studio.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace CatalogEngine.Studio.Tests;

/// <summary>
/// A workspace connected to a store over the Catalog Target API. The store is the contract's in-memory reference
/// target, plugged in as the HTTP handler of Studio's API client: the same requests a real store would get.
/// </summary>
public sealed partial class TargetApiWorkspaceTests : IDisposable
{
    private const string BaseUrl = "https://store.test/api/catalog/v1";
    private const string ApiKey = "studio-test-key-7f3a9c1d0b7e6a54";

    private readonly ReferenceTarget _store;
    private readonly StudioFactory _factory;

    public TargetApiWorkspaceTests()
    {
        // The store holds last year's demo catalog under its own keys, with one price set by hand.
        _store = new ReferenceTarget(new Uri(BaseUrl), ApiKey, DemoSeeder.LastYear().Items.Select(i => new TargetItem
        {
            Key = i.Code,
            Code = i.Code,
            Series = i.Series,
            Name = i.Name,
            Type = i.Type,
            Attributes = i.Attributes,
            Prices = i.Prices.ToDictionary(p => p.Key, p => Money.ToCanonicalString(p.Value)),
            Currency = i.Currency,
            Active = true,
        }));
        _store.AddLocks("NW 10", "price:A");
        _factory = new StudioFactory(
            new Dictionary<string, string?> { ["Studio:SeedDemo"] = "false" },
            services => services.AddHttpClient(WorkspaceTargets.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new Unowned(_store)));
    }

    public void Dispose()
    {
        _factory.Dispose();
        _store.Dispose();
    }

    [Fact]
    public async Task A_store_reached_over_the_api_is_imported_into_reviewed_applied_and_rolled_back()
    {
        using var client = _factory.Client();
        Assert.Empty(_factory.Store.ListWorkspaces());

        // Workspace with the store's URL and key; the key is kept protected and never shown again.
        var created = await client.Post("/", "Create", [
            new("Input.Name", "Test store"), new("Input.Kind", "TargetApi"), new("Input.ApiUrl", BaseUrl), new("Input.ApiKey", ApiKey), new("Input.PriceJump", "15")]);
        var workspaceUrl = StudioClient.RedirectOf(created);
        var workspace = _factory.Store.ListWorkspaces().Single();
        Assert.Equal($"/w/{workspace.Id}", workspaceUrl);
        Assert.NotEqual(ApiKey, workspace.ProtectedApiKey);
        var settings = await client.GetPage($"{workspaceUrl}/settings");
        Assert.DoesNotContain(ApiKey, settings, StringComparison.Ordinal);

        var test = await client.Post($"{workspaceUrl}/settings", "Test", []);
        var tested = await test.Content.ReadAsStringAsync();
        Assert.Contains("Connected", tested, StringComparison.Ordinal);
        Assert.Contains("Reference target", tested, StringComparison.Ordinal);

        // A profile, then the price list.
        StudioClient.RedirectOf(await client.Post($"{workspaceUrl}/profiles", "Upload", [new("Json", BundledSamples.ReadText("profiles/northwind-pdf.json"))]));
        var profile = _factory.Store.ListProfiles(workspace.Id).Single();
        var importUrl = StudioClient.RedirectOf(await client.PostFile(
            workspaceUrl, "Upload", "file", "northwind-pricelist.pdf", BundledSamples.Read("northwind-pricelist.pdf"), [new("profileId", profile.Id.ToString())]));
        var reviewUrl = StudioClient.RedirectOf(await client.Post(importUrl, "Compare", []));
        var review = await client.GetPage(reviewUrl);

        // The store's lock is a held change; everything unflagged is preselected.
        var boxes = BoxPattern().Matches(review).Select(m => (Id: m.Groups["id"].Value, Held: m.Groups["held"].Value == "1", Checked: m.Groups["box"].Value.Contains("checked", StringComparison.Ordinal))).ToList();
        Assert.Contains("TargetLocked", review, StringComparison.Ordinal);
        Assert.All(boxes, b => Assert.Equal(!b.Held, b.Checked));

        var applied = await client.Post(reviewUrl, "Apply", boxes.Where(b => b.Checked).Select(b => new KeyValuePair<string, string>("ids", b.Id)));
        Assert.Equal($"{workspaceUrl}/history", StudioClient.RedirectOf(applied));

        var items = _store.Items.ToDictionary(i => i.Key);
        Assert.Equal(22001m, Amount(items["NW 01"].Prices["A"]));
        Assert.Equal(39151m, Amount(items["NW 10"].Prices["A"])); // locked: held
        Assert.True(items["NW 13"].Active);                   // created
        Assert.True(items["NW 30"].Active);                   // removal held
        var receipt = Assert.Single(_store.Journal);

        // The engine's journal lives in Studio's database and carries the store's receipt.
        var entry = Assert.Single(_factory.Store.LoadJournal(workspace.Id));
        Assert.Equal(receipt.ChangeSetId, entry.Id);
        Assert.Equal(receipt.ReceiptId, entry.TargetReceiptId);
        Assert.Contains(receipt.ReceiptId, await client.GetPage($"{workspaceUrl}/history/{entry.Id}"), StringComparison.Ordinal);

        // Rollback sends the inverse as a new change set; the created item is deactivated, not deleted.
        StudioClient.RedirectOf(await client.Post($"{workspaceUrl}/history", "Rollback", [new("journalId", entry.Id)]));
        items = _store.Items.ToDictionary(i => i.Key);
        Assert.Equal(20756m, Amount(items["NW 01"].Prices["A"]));
        Assert.False(items["NW 13"].Active);
        Assert.Equal(2, _store.Journal.Count);
        Assert.Equal(2, _factory.Store.LoadJournal(workspace.Id).Count);
    }

    [Fact]
    public async Task A_store_edit_after_the_comparison_applies_nothing_and_says_so()
    {
        using var client = _factory.Client();
        StudioClient.RedirectOf(await client.Post("/", "Create", [
            new("Input.Name", "Test store"), new("Input.Kind", "TargetApi"), new("Input.ApiUrl", BaseUrl), new("Input.ApiKey", ApiKey)]));
        var workspace = _factory.Store.ListWorkspaces().Single();
        var workspaceUrl = $"/w/{workspace.Id}";
        StudioClient.RedirectOf(await client.Post($"{workspaceUrl}/profiles", "Upload", [new("Json", BundledSamples.ReadText("profiles/northwind-pdf.json"))]));
        var profile = _factory.Store.ListProfiles(workspace.Id).Single();
        var importUrl = StudioClient.RedirectOf(await client.PostFile(
            workspaceUrl, "Upload", "file", "northwind-pricelist.pdf", BundledSamples.Read("northwind-pricelist.pdf"), [new("profileId", profile.Id.ToString())]));
        var reviewUrl = StudioClient.RedirectOf(await client.Post(importUrl, "Compare", []));
        var ids = BoxPattern().Matches(await client.GetPage(reviewUrl)).Where(m => m.Groups["box"].Value.Contains("checked", StringComparison.Ordinal)).Select(m => m.Groups["id"].Value).ToList();

        _store.Edit("NW 01", i => i with { Prices = new Dictionary<string, string>(i.Prices) { ["A"] = "21000.00" } });
        var refused = await client.Post(reviewUrl, "Apply", ids.Select(id => new KeyValuePair<string, string>("ids", id)));

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        var page = WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync());
        Assert.Contains("Nothing was applied", page, StringComparison.Ordinal);
        Assert.Contains("NW 01", page, StringComparison.Ordinal);
        Assert.Empty(_store.Journal);
        Assert.Empty(_factory.Store.LoadJournal(workspace.Id));
        var items = _store.Items.ToDictionary(i => i.Key);
        Assert.Equal(21000m, Amount(items["NW 01"].Prices["A"])); // the store's own edit stays
        Assert.Equal(23349m, Amount(items["NW 02"].Prices["A"])); // and nothing else of the set was written
        Assert.False(items.ContainsKey("NW 13"));
    }

    [Fact]
    public async Task A_lock_the_store_sets_after_the_comparison_holds_the_change()
    {
        using var client = _factory.Client();
        var (_, reviewUrl) = await CompareSample(client);
        var ids = BoxPattern().Matches(await client.GetPage(reviewUrl)).Where(m => m.Groups["box"].Value.Contains("checked", StringComparison.Ordinal)).Select(m => m.Groups["id"].Value).ToList();

        _store.AddLocks("NW 01", "price:A");
        var refused = await client.Post(reviewUrl, "Apply", ids.Select(id => new KeyValuePair<string, string>("ids", id)));

        var page = WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync());
        Assert.Contains("Nothing was applied", page, StringComparison.Ordinal);
        Assert.Contains("locked this value after the comparison", page, StringComparison.Ordinal);
        Assert.Empty(_store.Journal);
        Assert.Equal(20756m, Amount(_store.Items.Single(i => i.Key == "NW 01").Prices["A"]));
    }

    [Fact]
    public async Task The_store_address_needs_the_key_again_and_is_fixed_once_there_is_a_history()
    {
        using var client = _factory.Client();
        StudioClient.RedirectOf(await client.Post("/", "Create", [
            new("Input.Name", "Test store"), new("Input.Kind", "TargetApi"), new("Input.ApiUrl", BaseUrl), new("Input.ApiKey", ApiKey)]));
        var settingsUrl = $"/w/{_factory.Store.ListWorkspaces().Single().Id}/settings";
        KeyValuePair<string, string>[] moved = [new("Name", "Test store"), new("PriceJump", "15"), new("ApiUrl", "https://elsewhere.test/api/catalog/v1")];

        var withoutKey = WebUtility.HtmlDecode(await (await client.Post(settingsUrl, "Save", moved)).Content.ReadAsStringAsync());
        Assert.Contains("Enter the store's API key again", withoutKey, StringComparison.Ordinal);
        Assert.Equal(BaseUrl, _factory.Store.ListWorkspaces().Single().ApiUrl);

        // With a history, not even a new key moves it.
        var (_, reviewUrl) = await CompareSample(client, create: false);
        var ids = BoxPattern().Matches(await client.GetPage(reviewUrl)).Where(m => m.Groups["box"].Value.Contains("checked", StringComparison.Ordinal)).Select(m => new KeyValuePair<string, string>("ids", m.Groups["id"].Value));
        StudioClient.RedirectOf(await client.Post(reviewUrl, "Apply", ids));
        var withHistory = WebUtility.HtmlDecode(await (await client.Post(settingsUrl, "Save", [.. moved, new("ApiKey", "another-key-0123456789")])).Content.ReadAsStringAsync());
        Assert.Contains("its address cannot change", withHistory, StringComparison.Ordinal);
        Assert.Equal(BaseUrl, _factory.Store.ListWorkspaces().Single().ApiUrl);
    }

    /// <summary>A Target API workspace (unless one exists), the PDF profile and the sample price list, compared.</summary>
    private async Task<(string WorkspaceUrl, string ReviewUrl)> CompareSample(StudioClient client, bool create = true)
    {
        if (create)
        {
            StudioClient.RedirectOf(await client.Post("/", "Create", [
                new("Input.Name", "Test store"), new("Input.Kind", "TargetApi"), new("Input.ApiUrl", BaseUrl), new("Input.ApiKey", ApiKey)]));
        }

        var workspace = _factory.Store.ListWorkspaces().Single();
        var workspaceUrl = $"/w/{workspace.Id}";
        StudioClient.RedirectOf(await client.Post($"{workspaceUrl}/profiles", "Upload", [new("Json", BundledSamples.ReadText("profiles/northwind-pdf.json"))]));
        var profile = _factory.Store.ListProfiles(workspace.Id).Single();
        var importUrl = StudioClient.RedirectOf(await client.PostFile(
            workspaceUrl, "Upload", "file", "northwind-pricelist.pdf", BundledSamples.Read("northwind-pricelist.pdf"), [new("profileId", profile.Id.ToString())]));
        return (workspaceUrl, StudioClient.RedirectOf(await client.Post(importUrl, "Compare", [])));
    }

    [GeneratedRegex("data-held=\"(?<held>[01])\"[^>]*>\\s*<td>\\s*<input type=\"checkbox\" name=\"ids\" value=\"(?<id>[0-9a-f]+)\"(?<box>[^>]*)>")]
    private static partial Regex BoxPattern();

    /// <summary>The amount of a money string; the contract compares money numerically, so "310" and "310.00" are equal.</summary>
    private static decimal Amount(string money) =>
        TargetValues.TryParseMoney(money, out var amount) ? amount : throw new FormatException($"not a money string: {money}");

    /// <summary>Hands the shared store to HttpClientFactory without letting it dispose the store.</summary>
    private sealed class Unowned(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing)
        {
            // The test owns the store; the factory only borrows it.
        }
    }
}
