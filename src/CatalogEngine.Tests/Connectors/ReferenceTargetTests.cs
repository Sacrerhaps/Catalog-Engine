using System.Net;
using CatalogEngine.Connectors.Contract;
using CatalogEngine.Connectors.Contract.Reference;

namespace CatalogEngine.Tests.Connectors;

/// <summary>Rules of docs/target-api-v1.md that the conformance kit does not exercise on its own.</summary>
public sealed class ReferenceTargetTests : IDisposable
{
    private static readonly Uri Base = new("https://store.test/api/catalog/v1/");
    private const string Key = "reference-key-0123456789abcdef0123456789";

    private readonly ReferenceTarget _target;
    private readonly HttpClient _http;
    private readonly TargetApiClient _client;

    public ReferenceTargetTests()
    {
        _target = new ReferenceTarget(Base, Key, [Chair()]);
        _http = new HttpClient(_target);
        _client = new TargetApiClient(_http, Base, Key);
    }

    public void Dispose() => _http.Dispose();

    private static TargetItem Chair() => new()
    {
        Key = "NW 01",
        Code = "NW-01",
        Name = "Aria chair",
        Prices = new Dictionary<string, string> { ["List"] = "310.00" },
        Currency = "USD",
        Active = true,
    };

    private static TargetChangeSet Set(string id, params TargetChange[] changes) => new() { ChangeSetId = id, Actor = "tests", Changes = changes };

    [Fact]
    public async Task Money_is_kept_like_a_decimal_column_and_never_rounded()
    {
        var applied = await _client.PostChangesAsync(Set("cs-1", TargetChange.Set("c1", "NW 01", "price:List", "310", "320.5")));
        Assert.Equal(HttpStatusCode.OK, applied.Status);
        Assert.Equal("320.50", _target.Items.Single().Prices["List"]);

        var tooPrecise = await _client.PostChangesAsync(Set("cs-2", TargetChange.Set("c2", "NW 01", "price:List", "320.5", "320.505")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooPrecise.Status);
        Assert.Equal(TargetApi.ProblemCodes.UnsupportedValue, tooPrecise.Problem?.Code);
        Assert.Equal("c2", Assert.Single(tooPrecise.Problem!.Errors!).ChangeId);
        Assert.Equal("320.50", _target.Items.Single().Prices["List"]);

        // Trailing zeros are not extra precision.
        Assert.Equal(HttpStatusCode.OK, (await _client.PostChangesAsync(Set("cs-3", TargetChange.Set("c3", "NW 01", "price:List", "320.50", "330.500")))).Status);
    }

    [Fact]
    public async Task Old_values_are_checked_against_the_catalog_before_the_set()
    {
        // The second change expects the value the first one writes: not allowed, both target the state before the set.
        var response = await _client.PostChangesAsync(Set(
            "cs-1",
            TargetChange.Set("c1", "NW 01", "name", "Aria chair", "Aria chair II"),
            TargetChange.Set("c2", "NW 01", "series", "Aria chair II", "Aria")));

        Assert.Equal(HttpStatusCode.Conflict, response.Status);
        var conflict = Assert.Single(response.Problem!.Conflicts!);
        Assert.Equal(("c2", "value_mismatch", null), (conflict.ChangeId, conflict.Reason, conflict.Actual));
        Assert.Equal("Aria chair", _target.Items.Single().Name);
    }

    [Fact]
    public async Task A_set_larger_than_the_store_accepts_is_refused_whole()
    {
        var target = new ReferenceTarget(Base, Key, [Chair()]) { MaxChanges = 2 };
        using var http = new HttpClient(target);
        var client = new TargetApiClient(http, Base, Key);
        var changes = new[] { "name", "series", "type" }.Select((f, i) => TargetChange.Set($"c{i}", "NW 01", f, f == "name" ? "Aria chair" : null, "x")).ToArray();

        var response = await client.PostChangesAsync(Set("cs-big", changes));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.Status);
        Assert.Equal(TargetApi.ProblemCodes.TooLarge, response.Problem?.Code);
        Assert.Equal("1", target.Etag);
    }

    [Fact]
    public async Task Concurrent_retries_of_one_change_set_apply_it_once()
    {
        var request = Set("cs-once", TargetChange.Set("c1", "NW 01", "price:List", "310", "315"));

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => _client.PostChangesAsync(request)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.Status));
        Assert.Single(responses.Select(r => r.Body!.ReceiptId).Distinct());
        Assert.Equal(7, responses.Count(r => r.Replayed));
        Assert.Single(_target.Journal);
    }

    [Fact]
    public async Task A_refused_change_set_id_can_be_used_again_after_fixing_the_request()
    {
        var stale = await _client.PostChangesAsync(Set("cs-retry", TargetChange.Set("c1", "NW 01", "price:List", "300", "315")));
        Assert.Equal(HttpStatusCode.Conflict, stale.Status);

        var fixedRequest = await _client.PostChangesAsync(Set("cs-retry", TargetChange.Set("c1", "NW 01", "price:List", "310", "315")));
        Assert.Equal(HttpStatusCode.OK, fixedRequest.Status);
    }

    [Fact]
    public async Task Snapshot_carries_the_etag_in_body_and_header_and_moves_with_every_change()
    {
        var before = await _client.GetSnapshotAsync();
        Assert.Equal(before.Body!.Etag, before.EtagHeader);

        _target.AddLocks("NW 01", "price:List");
        var locked = await _client.GetSnapshotAsync();
        Assert.NotEqual(before.Body.Etag, locked.Body!.Etag);
        Assert.Equal(["price:List"], locked.Body.Items.Single().Locks);
    }

    [Fact]
    public async Task Unknown_paths_and_methods_are_refused_after_authentication()
    {
        var anonymous = new TargetApiClient(_http, new Uri("https://store.test/elsewhere"), apiKey: null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetSnapshotAsync()).Status);

        var elsewhere = new TargetApiClient(_http, new Uri("https://store.test/elsewhere"), Key);
        Assert.Equal(HttpStatusCode.NotFound, (await elsewhere.GetSnapshotAsync()).Status);

        using var delete = new HttpRequestMessage(HttpMethod.Delete, _client.Endpoint(TargetApi.SnapshotPath));
        delete.Headers.Authorization = new("Bearer", Key);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await _http.SendAsync(delete)).StatusCode);
    }
}
