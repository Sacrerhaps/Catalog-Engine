using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CatalogEngine.Connectors.Contract.Reference;

/// <summary>
/// An in-memory store that follows the Catalog Target API v1 to the letter, served as an
/// <see cref="HttpMessageHandler"/>: no port, no process, nothing left running. It is the executable reading of
/// docs/target-api-v1.md, the target the conformance kit is tested against, and a stand-in store for demos and
/// connector tests (<c>new HttpClient(new ReferenceTarget(...))</c>).
/// </summary>
/// <remarks>
/// It keeps money like a DECIMAL column with <see cref="MoneyScale"/> decimals: amounts are reported with exactly that
/// many decimals ("310.00") and an amount with more is refused with <c>422 unsupported_value</c>, never rounded.
/// </remarks>
public sealed class ReferenceTarget : HttpMessageHandler
{
    private readonly Lock _gate = new();
    private readonly string _basePath;
    private readonly byte[] _apiKey;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, TargetItem> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (IReadOnlyList<TargetChange> Changes, TargetReceipt Receipt)> _applied = new(StringComparer.Ordinal);
    private readonly List<TargetReceipt> _journal = [];
    private long _version = 1;

    /// <param name="baseUri">The <c>{base}</c> the handler answers under; other paths get 404.</param>
    /// <param name="apiKey">The only API key it accepts.</param>
    /// <param name="items">The initial catalog.</param>
    /// <param name="time">Clock for receipts.</param>
    public ReferenceTarget(Uri baseUri, string apiKey, IEnumerable<TargetItem>? items = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        ArgumentException.ThrowIfNullOrEmpty(apiKey);
        _basePath = baseUri.AbsolutePath.TrimEnd('/');
        _apiKey = Encoding.UTF8.GetBytes(apiKey);
        _time = time ?? TimeProvider.System;
        foreach (var item in items ?? [])
        {
            _items.Add(item.Key, item);
        }
    }

    /// <summary>Decimals the store keeps for money (2, like a DECIMAL(18,2) column).</summary>
    public int MoneyScale { get; init; } = 2;

    /// <summary>Whether <c>GET {base}/health</c> is served (it is optional).</summary>
    public bool HealthEnabled { get; init; } = true;

    /// <summary>Most changes accepted in one change set.</summary>
    public int MaxChanges { get; init; } = TargetApi.MinimumAcceptedChanges;

    /// <summary>Deliberate deviations from the contract, so tests can show the conformance kit catches them.</summary>
    internal ReferenceTargetFaults Faults { get; set; }

    /// <summary>The catalog now, sorted by key.</summary>
    public IReadOnlyList<TargetItem> Items
    {
        get
        {
            lock (_gate)
            {
                return [.. _items.Values.OrderBy(i => i.Key, StringComparer.Ordinal)];
            }
        }
    }

    /// <summary>The catalog's current version token.</summary>
    public string Etag
    {
        get
        {
            lock (_gate)
            {
                return _version.ToString(CultureInfo.InvariantCulture);
            }
        }
    }

    /// <summary>Receipts of the applied change sets, oldest first.</summary>
    public IReadOnlyList<TargetReceipt> Journal
    {
        get
        {
            lock (_gate)
            {
                return [.. _journal];
            }
        }
    }

    /// <summary>Protects <paramref name="entries"/> of item <paramref name="key"/>, as a store's staff would by hand.</summary>
    public void AddLocks(string key, params string[] entries) =>
        Edit(key, item => item with { Locks = [.. item.Locks.Union(entries, StringComparer.Ordinal).Order(StringComparer.Ordinal)] });

    /// <summary>Changes an item outside the API (a manual edit in the store); the version token moves.</summary>
    /// <exception cref="KeyNotFoundException">No item has <paramref name="key"/>.</exception>
    public void Edit(string key, Func<TargetItem, TargetItem> edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        lock (_gate)
        {
            _items[key] = edit(_items[key]);
            _version++;
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var path = request.RequestUri?.AbsolutePath ?? string.Empty;
        if (!Faults.HasFlag(ReferenceTargetFaults.IgnoreAuth) && !IsAuthorized(request))
        {
            var unauthorized = Problem(HttpStatusCode.Unauthorized, TargetApi.ProblemCodes.Unauthorized, "A valid API key is required.");
            unauthorized.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Bearer"));
            return unauthorized;
        }

        var endpoint = path.StartsWith(_basePath + "/", StringComparison.Ordinal) ? path[(_basePath.Length + 1)..] : null;
        switch (endpoint)
        {
            case TargetApi.SnapshotPath when request.Method == HttpMethod.Get:
                return Snapshot();
            case TargetApi.HealthPath when request.Method == HttpMethod.Get && HealthEnabled:
                return Json(HttpStatusCode.OK, new TargetHealth { Status = "ok", ApiVersion = TargetApi.Version, Name = "Reference target" });
            case TargetApi.ChangesPath when request.Method == HttpMethod.Post:
                var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    return Changes(body);
                }
                catch (Exception ex) when (Faults != ReferenceTargetFaults.None)
                {
                    // Only a deliberately broken target gets here; a correct one validates before it writes.
                    return Problem(HttpStatusCode.InternalServerError, "internal", ex.Message);
                }

            case TargetApi.SnapshotPath or TargetApi.ChangesPath:
                return Problem(HttpStatusCode.MethodNotAllowed, TargetApi.ProblemCodes.InvalidRequest, $"{request.Method} is not allowed on {endpoint}.");
            default:
                return Problem(HttpStatusCode.NotFound, TargetApi.ProblemCodes.NotFound, $"No endpoint at {path}.");
        }
    }

    private bool IsAuthorized(HttpRequestMessage request)
    {
        var header = request.Headers.Authorization;
        return header is not null
            && string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            && header.Parameter is { } key
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), _apiKey);
    }

    private HttpResponseMessage Snapshot()
    {
        TargetSnapshot snapshot;
        lock (_gate)
        {
            snapshot = new TargetSnapshot
            {
                Etag = _version.ToString(CultureInfo.InvariantCulture),
                GeneratedUtc = _time.GetUtcNow(),
                Items = [.. _items.Values.OrderBy(i => i.Key, StringComparer.Ordinal)],
            };
        }

        var response = Json(HttpStatusCode.OK, snapshot);
        response.Headers.ETag = new EntityTagHeaderValue($"\"{snapshot.Etag}\"");
        return response;
    }

    private HttpResponseMessage Changes(string body)
    {
        TargetChangeSet request;
        try
        {
            request = TargetApiJson.Deserialize<TargetChangeSet>(body);
        }
        catch (JsonException ex)
        {
            return Invalid([new TargetRequestError { Message = $"The body is not a change set: {ex.Message}" }]);
        }

        lock (_gate)
        {
            // Section 5.2, in order: idempotency, validation, preconditions, apply; all under one lock, so nothing
            // can change between the check and the write.
            if (!Faults.HasFlag(ReferenceTargetFaults.NoIdempotency) && request.ChangeSetId is { } id && _applied.TryGetValue(id, out var remembered))
            {
                if (request.Changes is not null && !request.Changes.Any(c => c is null) && TargetValues.SameChanges(remembered.Changes, request.Changes))
                {
                    var replay = Json(HttpStatusCode.OK, remembered.Receipt);
                    replay.Headers.Add(TargetApi.ReplayedHeader, "true");
                    return replay;
                }

                return Problem(HttpStatusCode.UnprocessableEntity, TargetApi.ProblemCodes.ChangeSetIdReused, $"Change set '{id}' was already applied with other changes.");
            }

            if (!Faults.HasFlag(ReferenceTargetFaults.SkipValidation))
            {
                var errors = TargetValues.Validate(request);
                if (errors.Count > 0)
                {
                    return Invalid(errors);
                }
            }

            if (request.Changes.Count > MaxChanges)
            {
                return Problem(HttpStatusCode.RequestEntityTooLarge, TargetApi.ProblemCodes.TooLarge, $"At most {MaxChanges} changes are accepted in one change set.");
            }

            var unsupported = Unsupported(request.Changes);
            if (unsupported.Count > 0)
            {
                return Problem(HttpStatusCode.UnprocessableEntity, TargetApi.ProblemCodes.UnsupportedValue, "The store cannot hold some values exactly.", errors: unsupported);
            }

            var conflicts = request.Changes.Select(Check).OfType<TargetConflict>().ToList();
            if (conflicts.Count > 0)
            {
                if (Faults.HasFlag(ReferenceTargetFaults.PartialApply))
                {
                    var failed = conflicts.Select(c => c.ChangeId).ToHashSet(StringComparer.Ordinal);
                    request.Changes.Where(c => !failed.Contains(c.Id)).ToList().ForEach(Apply);
                    _version++;
                }

                return Problem(
                    HttpStatusCode.Conflict,
                    TargetApi.ProblemCodes.Conflict,
                    "The catalog does not hold the values the change set expects.",
                    conflicts: Faults.HasFlag(ReferenceTargetFaults.FirstConflictOnly) ? conflicts.Take(1).ToList() : conflicts,
                    etag: _version.ToString(CultureInfo.InvariantCulture));
            }

            foreach (var change in request.Changes)
            {
                Apply(change);
            }

            _version++;
            var receipt = new TargetReceipt
            {
                ChangeSetId = request.ChangeSetId,
                ReceiptId = $"R-{_journal.Count + 1:D6}",
                AppliedIds = [.. request.Changes.Select(c => c.Id)],
                Etag = _version.ToString(CultureInfo.InvariantCulture),
                AppliedUtc = _time.GetUtcNow(),
            };
            _journal.Add(receipt);
            _applied[request.ChangeSetId] = (request.Changes, receipt);
            return Json(HttpStatusCode.OK, receipt);
        }
    }

    private List<TargetRequestError> Unsupported(IReadOnlyList<TargetChange> changes)
    {
        var errors = new List<TargetRequestError>();
        foreach (var change in changes)
        {
            IEnumerable<string> amounts = change.Item is { } item
                ? item.Prices.Values
                : TargetValues.IsPrice(change.Field, out _) && change.New is { } amount ? [amount] : [];
            foreach (var text in amounts.Where(a => TargetValues.TryParseMoney(a, out var value) && Rescale(value) is null))
            {
                errors.Add(new TargetRequestError { ChangeId = change.Id, Message = $"{text} has more than {MoneyScale} decimals." });
            }
        }

        return errors;
    }

    private TargetConflict? Check(TargetChange change)
    {
        var existing = _items.GetValueOrDefault(change.Key);
        if (change.Field == TargetApi.Fields.Item)
        {
            return existing is null ? null : Conflict(change, TargetApi.ConflictReasons.Exists);
        }

        if (existing is null)
        {
            return Conflict(change, TargetApi.ConflictReasons.NotFound);
        }

        var actual = TargetValues.Read(existing, change.Field);
        var equal = Faults.HasFlag(ReferenceTargetFaults.StringPriceCompare)
            ? string.Equals(actual, change.Old, StringComparison.Ordinal)
            : TargetValues.ValuesEqual(change.Field, actual, change.Old);
        return equal ? null : Conflict(change, TargetApi.ConflictReasons.ValueMismatch) with { Expected = change.Old, Actual = actual };
    }

    private static TargetConflict Conflict(TargetChange change, string reason) =>
        new() { ChangeId = change.Id, Key = change.Key, Field = change.Field, Reason = reason };

    private void Apply(TargetChange change)
    {
        if (change.Field == TargetApi.Fields.Item)
        {
            var content = change.Item!;
            _items[change.Key] = new TargetItem
            {
                Key = change.Key,
                Code = content.Code,
                Series = content.Series,
                Name = content.Name,
                Type = content.Type,
                Attributes = new SortedDictionary<string, string>(content.Attributes.ToDictionary(), StringComparer.Ordinal),
                Prices = new SortedDictionary<string, string>(content.Prices.ToDictionary(p => p.Key, p => Money(p.Value)), StringComparer.Ordinal),
                Currency = content.Currency,
                Active = true,
                Locks = [],
            };
            return;
        }

        if (change.Field == TargetApi.Fields.Active && change.New == "false" && Faults.HasFlag(ReferenceTargetFaults.HardDelete))
        {
            _items.Remove(change.Key);
            return;
        }

        _items[change.Key] = Write(_items[change.Key], change.Field, change.New);
    }

    private TargetItem Write(TargetItem item, string field, string? value)
    {
        switch (field)
        {
            case TargetApi.Fields.Code:
                return item with { Code = value! };
            case TargetApi.Fields.Series:
                return item with { Series = value };
            case TargetApi.Fields.Name:
                return item with { Name = value };
            case TargetApi.Fields.Type:
                return item with { Type = value };
            case TargetApi.Fields.Currency:
                return item with { Currency = value! };
            case TargetApi.Fields.Active:
                return item with { Active = value == "true" };
        }

        if (TargetValues.IsPrice(field, out var point))
        {
            return item with { Prices = Updated(item.Prices, point, value is null ? null : Money(value)) };
        }

        if (TargetValues.IsAttribute(field, out var name))
        {
            return item with { Attributes = Updated(item.Attributes, name, value) };
        }

        throw new ArgumentException($"'{field}' is not a writable field.", nameof(field));
    }

    private static SortedDictionary<string, string> Updated(IReadOnlyDictionary<string, string> values, string name, string? value)
    {
        var updated = new SortedDictionary<string, string>(values.ToDictionary(), StringComparer.Ordinal);
        if (value is null)
        {
            updated.Remove(name);
        }
        else
        {
            updated[name] = value;
        }

        return updated;
    }

    /// <summary>A money string as the store keeps it: exactly <see cref="MoneyScale"/> decimals.</summary>
    private string Money(string text) =>
        Rescale(decimal.Parse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture))!.Value
            .ToString("F" + MoneyScale.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    /// <summary>The amount with <see cref="MoneyScale"/> decimals, or null when that would lose a digit.</summary>
    private decimal? Rescale(decimal amount)
    {
        var rounded = Math.Round(amount, MoneyScale, MidpointRounding.ToEven);
        return rounded == amount ? rounded : null;
    }

    private static HttpResponseMessage Invalid(IReadOnlyList<TargetRequestError> errors) =>
        Problem(HttpStatusCode.BadRequest, TargetApi.ProblemCodes.InvalidRequest, "The request breaks the Catalog Target API v1.", errors: errors);

    private static HttpResponseMessage Problem(
        HttpStatusCode status,
        string code,
        string title,
        IReadOnlyList<TargetRequestError>? errors = null,
        IReadOnlyList<TargetConflict>? conflicts = null,
        string? etag = null)
    {
        var problem = new TargetProblem { Title = title, Status = (int)status, Code = code, Errors = errors, Conflicts = conflicts, Etag = etag };
        return new HttpResponseMessage(status)
        {
            Content = new StringContent(TargetApiJson.Serialize(problem), Encoding.UTF8, TargetApi.ProblemMediaType),
        };
    }

    private static HttpResponseMessage Json<T>(HttpStatusCode status, T body) =>
        new(status) { Content = new StringContent(TargetApiJson.Serialize(body), Encoding.UTF8, "application/json") };
}

/// <summary>Ways the reference target can be told to break the contract (tests of the conformance kit only).</summary>
[Flags]
internal enum ReferenceTargetFaults
{
    None = 0,

    /// <summary>Serves every request without checking the API key.</summary>
    IgnoreAuth = 1,

    /// <summary>Forgets applied change sets, so a retry applies again.</summary>
    NoIdempotency = 2,

    /// <summary>Applies the changes without conflicts before answering 409.</summary>
    PartialApply = 4,

    /// <summary>Deletes an item instead of deactivating it.</summary>
    HardDelete = 8,

    /// <summary>Compares prices as text ("310" differs from "310.00").</summary>
    StringPriceCompare = 16,

    /// <summary>Reports only the first conflict.</summary>
    FirstConflictOnly = 32,

    /// <summary>Applies whatever arrives, without validating it.</summary>
    SkipValidation = 64,
}
