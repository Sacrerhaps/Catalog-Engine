using System.Globalization;
using System.Net;
using CatalogEngine.Connectors.Contract;
using CatalogEngine.Diff;
using CatalogEngine.Targets;

namespace CatalogEngine.Connectors.Rest;

/// <summary>
/// A store reached through the Catalog Target API v1 (docs/target-api-v1.md). The engine reads the store's catalog
/// with <c>GET snapshot</c>, sends approved changes as one <c>POST changes</c> (all or nothing, every change checked
/// against the value it expects), and rolls an operation back by sending its inverse as a new change set. The store
/// needs no engine code: it only serves the three endpoints.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The engine sees the store's active items; an inactive item is a removed one. Removing sends <c>active</c>
/// <c>true</c> to <c>false</c>, and adding a key the store still holds inactive activates it again and brings its
/// fields up to date, because nothing can be deleted through the API.</item>
/// <item>The store's <c>locks</c> become <see cref="CatalogSnapshot.Locks"/>, so the differ holds every change they cover
/// (<see cref="ChangeFlags.TargetLocked"/>).</item>
/// <item>The change set id is the journal entry id, so a send that got no answer is repeated with the same id and the
/// store applies it at most once. The engine's journal (with every item's before and after state, which rollback needs)
/// is kept in an <see cref="ITargetJournal"/>; each entry records the store's receipt id.</item>
/// </list>
/// The interface is synchronous, like <see cref="ITarget"/>; each call blocks on one HTTP request (or a few retries).
/// </remarks>
public sealed class RestTarget : ITarget
{
    private readonly TargetApiClient _client;
    private readonly RestTargetOptions _options;
    private readonly ITargetJournal _journal;
    private readonly TimeProvider _time;

    /// <param name="http">The HTTP client (not disposed by the target); its timeout bounds every request.</param>
    /// <param name="options">The store's base URL and key.</param>
    /// <param name="journal">Where the engine's journal entries for this store are kept.</param>
    /// <param name="time">Clock for snapshots without a store timestamp.</param>
    /// <exception cref="ArgumentException">The base URL is not HTTPS (or HTTP to a local development host), or the key is empty.</exception>
    public RestTarget(HttpClient http, RestTargetOptions options, ITargetJournal journal, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ApiKey);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxAttempts, 1);
        if (!RestTargetOptions.IsAllowedBase(options.BaseUri))
        {
            throw new ArgumentException(
                $"'{options.BaseUri}' cannot carry an API key: the Target API is served over HTTPS (plain HTTP only on localhost).",
                nameof(options));
        }

        _client = new TargetApiClient(http, options.BaseUri, options.ApiKey);
        _options = options;
        _journal = journal;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The store's base URL.</summary>
    public Uri BaseUri => _options.BaseUri;

    /// <summary>The store's catalog as the engine sees it: active items, with the store's locks.</summary>
    /// <exception cref="CatalogEngineException">The store cannot be reached, refuses the key, or answers outside the contract.</exception>
    public CatalogSnapshot GetSnapshot() => ReadStore().ToEngineSnapshot(_options.SourceName, _time.GetUtcNow());

    /// <summary>The store's catalog as it sent it, inactive items included.</summary>
    /// <exception cref="CatalogEngineException">The store cannot be reached, refuses the key, or answers outside the contract.</exception>
    public StoreCatalog ReadStore()
    {
        var response = Send("read the catalog", ct => _client.GetSnapshotAsync(ct));
        if (!response.IsSuccess)
        {
            throw Refusal("read the catalog", response);
        }

        var snapshot = response.Body
            ?? throw new CatalogEngineException($"The store's snapshot cannot be read: {response.ReadError ?? "the body is empty"}.");
        return StoreCatalog.From(snapshot);
    }

    public IReadOnlyList<JournalEntry> GetJournal() => _journal.Load();

    /// <summary>
    /// Sends <paramref name="changes"/> as one change set (id = <see cref="JournalEntry.Id"/>) and journals
    /// <paramref name="entry"/> with the store's receipt once the store confirmed it.
    /// </summary>
    /// <exception cref="ApplyConflictException">The store does not hold the values the changes expect (409).</exception>
    /// <exception cref="CatalogEngineException">
    /// The store refused the change set, or did not answer; in the last case the message says so, since the change set may
    /// or may not have been applied.
    /// </exception>
    public void Apply(IReadOnlyList<Change> changes, JournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(entry);
        var verb = entry.Operation == JournalOperation.Apply ? "apply" : "roll back";

        // A fresh read: store keys may differ from engine keys, and an added key may still exist inactive.
        var translation = ReadStore().Translate(changes, entry);
        if (translation.Conflicts.Count > 0)
        {
            throw new ApplyConflictException(translation.Conflicts, verb);
        }

        if (translation.Changes.Count == 0)
        {
            // Every change is already in place (a forced apply over values the store already holds).
            _journal.Append(entry);
            return;
        }

        var changeSet = new TargetChangeSet
        {
            ChangeSetId = entry.Id,
            Actor = Actor(entry.Actor),
            Changes = translation.Changes.Select(c => c.Change).ToList(),
        };
        var invalid = TargetValues.Validate(changeSet);
        if (invalid.Count > 0)
        {
            throw new CatalogEngineException(
                $"Refusing to {verb}: the store cannot accept some values as the Target API defines them:"
                + Environment.NewLine + string.Join(Environment.NewLine, invalid.Select(e => "  - " + Describe(e, translation))));
        }

        var response = Post(changeSet, verb);
        if (response.IsSuccess)
        {
            _journal.Append(entry with { TargetReceiptId = response.Body?.ReceiptId });
            return;
        }

        if (response.Status == HttpStatusCode.Conflict && response.Problem?.Conflicts is { Count: > 0 } conflicts)
        {
            var byWireId = translation.Changes.ToDictionary(c => c.Change.Id, StringComparer.Ordinal);
            throw new ApplyConflictException(conflicts.Select(c => ToApplyConflict(c, byWireId)).ToList(), verb);
        }

        throw Refusal(verb, response, translation);
    }

    /// <summary>
    /// Checks the base URL and the key: <c>GET health</c> when the store serves it, otherwise <c>GET snapshot</c>. Never
    /// throws for an unreachable or refusing store; the result says what happened.
    /// </summary>
    public TargetConnectionCheck CheckConnection()
    {
        try
        {
            var health = Send("check the connection", ct => _client.GetHealthAsync(ct));
            if (health.IsSuccess && health.Body is { } body)
            {
                return string.Equals(body.Status, "ok", StringComparison.Ordinal)
                    ? new TargetConnectionCheck(true, $"Connected; the store serves Target API v{body.ApiVersion}.", body.Name)
                    : new TargetConnectionCheck(false, $"The store reports status '{body.Status}'.", body.Name);
            }

            if (health.Status != HttpStatusCode.NotFound)
            {
                return new TargetConnectionCheck(false, Refusal("check the connection", health).Message);
            }

            var store = ReadStore();
            return new TargetConnectionCheck(
                true,
                "Connected; the store has no health endpoint, so its catalog was read.",
                ItemCount: store.Snapshot.Items.Count,
                ActiveCount: store.Snapshot.Items.Count(i => i.Active));
        }
        catch (CatalogEngineException ex)
        {
            return new TargetConnectionCheck(false, ex.Message);
        }
    }

    private TargetResponse<TargetReceipt> Post(TargetChangeSet changeSet, string verb)
    {
        string? lastFailure = null;
        for (var attempt = 1; attempt <= _options.MaxAttempts; attempt++)
        {
            if (attempt > 1 && _options.RetryDelay > TimeSpan.Zero)
            {
                Thread.Sleep(_options.RetryDelay);
            }

            try
            {
                var response = Run(ct => _client.PostChangesAsync(changeSet, ct));
                if ((int)response.Status < 500 && response.Status != HttpStatusCode.RequestTimeout)
                {
                    return response;
                }

                lastFailure = string.Create(CultureInfo.InvariantCulture, $"{(int)response.Status} {response.Problem?.Title ?? response.Status.ToString()}");
            }
            catch (Exception ex) when (IsTransportFailure(ex))
            {
                lastFailure = ex.Message;
            }
        }

        var attempts = _options.MaxAttempts.ToString(CultureInfo.InvariantCulture);
        throw new CatalogEngineException(
            $"Could not {verb}: the store at {BaseUri} did not confirm change set {changeSet.ChangeSetId} after {attempts} attempt(s) ({lastFailure}). "
            + "It may or may not have been applied, so nothing was journaled: compare with the store again before applying anything else.");
    }

    private TargetResponse<T> Send<T>(string what, Func<CancellationToken, Task<TargetResponse<T>>> request)
        where T : class
    {
        try
        {
            return Run(request);
        }
        catch (Exception ex) when (IsTransportFailure(ex))
        {
            throw new CatalogEngineException($"Could not {what}: the store at {BaseUri} cannot be reached ({ex.Message}).", ex);
        }
    }

    private static T Run<T>(Func<CancellationToken, Task<T>> operation) =>
        Task.Run(() => operation(CancellationToken.None)).GetAwaiter().GetResult();

    private static bool IsTransportFailure(Exception ex) => ex is HttpRequestException or TaskCanceledException or IOException;

    private static string Actor(string actor)
    {
        var trimmed = actor.Trim();
        return trimmed.Length <= TargetValues.MaxActorLength ? trimmed : trimmed[..TargetValues.MaxActorLength].TrimEnd();
    }

    private static ApplyConflict ToApplyConflict(TargetConflict conflict, IReadOnlyDictionary<string, WireChange> byWireId)
    {
        var source = byWireId.GetValueOrDefault(conflict.ChangeId)?.Source;
        var reason = conflict.Reason switch
        {
            TargetApi.ConflictReasons.Exists => "the item already exists in the store",
            TargetApi.ConflictReasons.NotFound => "the item no longer exists in the store",
            TargetApi.ConflictReasons.ValueMismatch => $"the store's value was modified ({conflict.Field})",
            _ => $"the store reports '{conflict.Reason}'",
        };
        return new ApplyConflict(
            source?.Id ?? conflict.ChangeId,
            source?.Key ?? conflict.Key,
            source?.Field ?? conflict.Field,
            conflict.Expected,
            conflict.Actual,
            CanForce: conflict.Reason == TargetApi.ConflictReasons.ValueMismatch,
            reason);
    }

    private static string Describe(TargetRequestError error, Translation? translation)
    {
        var change = error.ChangeId is null ? null : translation?.Changes.FirstOrDefault(c => c.Change.Id == error.ChangeId)?.Source;
        return change is null ? error.Message : $"{change.Key} {change.Field}: {error.Message}";
    }

    private CatalogEngineException Refusal<T>(string verb, TargetResponse<T> response, Translation? translation = null)
        where T : class
    {
        var status = (int)response.Status;
        var problem = response.Problem;
        var reason = response.Status switch
        {
            HttpStatusCode.Unauthorized => "the store refused the API key (401). Check the key in the connection settings.",
            HttpStatusCode.Forbidden => "the API key may not do this (403).",
            HttpStatusCode.NotFound => $"nothing answers at {BaseUri} (404). Check the base URL.",
            HttpStatusCode.RequestEntityTooLarge => "the store accepts fewer changes in one change set (413). Apply a smaller selection.",
            _ when problem?.Code == TargetApi.ProblemCodes.ChangeSetIdReused =>
                "the store already applied a different change set with this id (422 change_set_id_reused).",
            _ when problem is not null => string.Create(CultureInfo.InvariantCulture, $"the store answered {status} {problem.Code}: {problem.Title}"),
            _ => string.Create(CultureInfo.InvariantCulture, $"the store answered {status}{(response.ReadError is null ? string.Empty : " (" + response.ReadError + ")")}."),
        };

        var details = problem?.Errors is { Count: > 0 } errors
            ? Environment.NewLine + string.Join(Environment.NewLine, errors.Take(50).Select(e => "  - " + Describe(e, translation)))
            : string.Empty;
        return new CatalogEngineException($"Could not {verb}: {reason}{details}");
    }
}
