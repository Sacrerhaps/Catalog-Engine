using System.Net;
using CatalogEngine.Connectors.Contract;
using CatalogEngine.Connectors.Contract.Conformance;
using CatalogEngine.Connectors.Contract.Reference;

namespace CatalogEngine.Tests.Connectors;

/// <summary>The conformance kit passes a correct target and names the rule a broken one breaks.</summary>
public class TargetConformanceTests
{
    private static readonly Uri Base = new("https://store.test/api/catalog/v1");
    private const string Key = "test-key-0123456789abcdef0123456789abcdef";

    private static TargetItem Existing() => new()
    {
        Key = "NW 01",
        Code = "NW-01",
        Name = "Aria chair",
        Prices = new Dictionary<string, string> { ["List"] = "310.00" },
        Currency = "USD",
        Active = true,
    };

    private static async Task<(ConformanceReport Report, ReferenceTarget Target)> RunAsync(
        ReferenceTargetFaults faults = ReferenceTargetFaults.None,
        bool health = true,
        bool withLockHook = false)
    {
        var target = new ReferenceTarget(Base, Key, [Existing()]) { HealthEnabled = health, Faults = faults };
        using var http = new HttpClient(target, disposeHandler: false);
        var options = withLockHook
            ? new ConformanceOptions { LockField = (key, entry, _) => { target.AddLocks(key, entry); return Task.CompletedTask; } }
            : ConformanceOptions.Default;
        return (await TargetConformance.RunAsync(http, Base, Key, options), target);
    }

    [Fact]
    public async Task The_reference_target_conforms_and_is_left_with_its_test_items_deactivated()
    {
        var (report, target) = await RunAsync(withLockHook: true);

        Assert.True(report.Passed, report.ToString());
        Assert.All(report.Checks, c => Assert.Equal(ConformanceOutcome.Passed, c.Outcome));
        Assert.Contains("CONFORMS", report.ToString(), StringComparison.Ordinal);
        report.EnsureSuccess();

        // Nothing is deleted: the two test items stay, deactivated; the store's own item is untouched.
        var items = target.Items;
        var testItems = items.Where(i => i.Key.StartsWith("CONFORMANCE ", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, testItems.Count);
        Assert.All(testItems, i => Assert.False(i.Active));
        var own = items.Single(i => i.Key == "NW 01");
        Assert.Equal(("Aria chair", "310.00", true), (own.Name, own.Prices["List"], own.Active));
    }

    [Fact]
    public async Task Optional_parts_are_skipped_rather_than_failed()
    {
        var (report, _) = await RunAsync(health: false);

        Assert.True(report.Passed, report.ToString());
        Assert.Equal(ConformanceOutcome.Skipped, report["health"].Outcome);
        Assert.Equal(ConformanceOutcome.Skipped, report["locks"].Outcome);
    }

    [Theory]
    [InlineData("IgnoreAuth", "auth.missing-key")]
    [InlineData("IgnoreAuth", "auth.wrong-key")]
    [InlineData("NoIdempotency", "changes.replay")]
    [InlineData("PartialApply", "changes.atomic-conflict")]
    [InlineData("HardDelete", "changes.deactivate")]
    [InlineData("StringPriceCompare", "changes.fields")]
    [InlineData("FirstConflictOnly", "changes.conflict-reasons")]
    [InlineData("SkipValidation", "changes.validation")]
    public async Task A_broken_rule_fails_its_check(string fault, string check)
    {
        var (report, _) = await RunAsync(Enum.Parse<ReferenceTargetFaults>(fault));

        Assert.False(report.Passed);
        Assert.Equal(ConformanceOutcome.Failed, report[check].Outcome);
        var error = Assert.Throws<ConformanceException>(report.EnsureSuccess);
        Assert.Contains(check, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unreachable_store_fails_the_run_without_throwing()
    {
        using var http = new HttpClient(new Unreachable());

        var report = await TargetConformance.RunAsync(http, Base, Key);

        Assert.False(report.Passed);
        Assert.Equal(ConformanceOutcome.Failed, report["snapshot.read"].Outcome);
        Assert.Contains("HttpRequestException", report["snapshot.read"].Detail, StringComparison.Ordinal);
        Assert.Equal(ConformanceOutcome.Skipped, report["changes.*"].Outcome);
    }

    [Fact]
    public async Task A_store_answering_with_the_wrong_shape_fails_with_the_reason()
    {
        using var http = new HttpClient(new Fixed(HttpStatusCode.OK, """{"items":[{"key":"A","code":"A","currency":"usd","active":true}]}"""));

        var report = await TargetConformance.RunAsync(http, Base, Key);

        var read = report["snapshot.read"];
        Assert.Equal(ConformanceOutcome.Failed, read.Outcome);
        Assert.Contains("Etag", read.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_401_without_the_bearer_challenge_fails()
    {
        using var http = new HttpClient(new WithoutChallenge(new ReferenceTarget(Base, Key)));

        var report = await TargetConformance.RunAsync(http, Base, Key);

        Assert.Equal(ConformanceOutcome.Failed, report["auth.missing-key"].Outcome);
        Assert.Contains("WWW-Authenticate", report["auth.missing-key"].Detail, StringComparison.Ordinal);
    }

    private sealed class WithoutChallenge(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            response.Headers.WwwAuthenticate.Clear();
            return response;
        }
    }

    private sealed class Unreachable : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Connection refused (store.test:443)");
    }

    private sealed class Fixed(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }
}
