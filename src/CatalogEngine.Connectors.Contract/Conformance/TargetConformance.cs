using System.Globalization;
using System.Net;
using System.Security.Cryptography;

namespace CatalogEngine.Connectors.Contract.Conformance;

/// <summary>
/// Checks a running store against the Catalog Target API v1 over HTTP. Run it against a test instance: it creates two
/// items (keys starting with <see cref="ConformanceOptions.KeyPrefix"/> and a random run id), changes them, and leaves
/// them deactivated, since the API deletes nothing. The store needs no code from this library.
/// </summary>
public static class TargetConformance
{
    /// <summary>Runs every check and returns the report; it never throws for a non-conforming store.</summary>
    /// <param name="http">Used for every request; its base address is not used.</param>
    /// <param name="baseUri">The store's <c>{base}</c>.</param>
    /// <param name="apiKey">A key allowed to read and write.</param>
    /// <param name="options">Test item shape and the optional lock callback.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    public static async Task<ConformanceReport> RunAsync(
        HttpClient http,
        Uri baseUri,
        string apiKey,
        ConformanceOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(baseUri);
        ArgumentException.ThrowIfNullOrEmpty(apiKey);
        var run = new Run(http, baseUri, apiKey, options ?? ConformanceOptions.Default, cancellationToken);
        await run.ExecuteAsync().ConfigureAwait(false);
        return new ConformanceReport(baseUri, run.Checks);
    }

    private sealed class Run
    {
        private readonly TargetApiClient _client;
        private readonly TargetApiClient _anonymous;
        private readonly TargetApiClient _wrongKey;
        private readonly ConformanceOptions _options;
        private readonly CancellationToken _cancellation;
        private readonly string _runId = Convert.ToHexString(RandomNumberGenerator.GetBytes(4));
        private readonly List<ConformanceCheck> _checks = [];
        private int _sequence;
        private bool _created;
        private string? _etag;
        private TargetChangeSet? _creation;
        private TargetReceipt? _creationReceipt;

        public Run(HttpClient http, Uri baseUri, string apiKey, ConformanceOptions options, CancellationToken cancellation)
        {
            _client = new TargetApiClient(http, baseUri, apiKey);
            _anonymous = new TargetApiClient(http, baseUri, apiKey: null);
            _wrongKey = new TargetApiClient(http, baseUri, "wrong-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
            _options = options;
            _cancellation = cancellation;
            KeyA = $"{options.KeyPrefix} {_runId} A";
            KeyB = $"{options.KeyPrefix} {_runId} B";
        }

        public IReadOnlyList<ConformanceCheck> Checks => _checks;

        private string KeyA { get; }

        private string KeyB { get; }

        private string Price => TargetApi.Fields.Price(_options.PricePoint);

        public async Task ExecuteAsync()
        {
            var readable = await CheckAsync("snapshot.read", ReadSnapshotAsync).ConfigureAwait(false);
            await CheckAsync("auth.missing-key", MissingKeyAsync).ConfigureAwait(false);
            await CheckAsync("auth.wrong-key", WrongKeyAsync).ConfigureAwait(false);
            await CheckAsync("health", HealthAsync).ConfigureAwait(false);
            if (!readable)
            {
                Skip("changes.*", "the snapshot could not be read, so no change can be verified.");
                return;
            }

            _created = await CheckAsync("changes.create", CreateAsync).ConfigureAwait(false);
            if (!_created)
            {
                Skip("changes.*", "the test items could not be created.");
                return;
            }

            await CheckAsync("changes.replay", ReplayAsync).ConfigureAwait(false);
            await CheckAsync("changes.reused-id", ReusedIdAsync).ConfigureAwait(false);
            await CheckAsync("changes.fields", FieldsAsync).ConfigureAwait(false);
            await CheckAsync("changes.remove-values", RemoveValuesAsync).ConfigureAwait(false);
            await CheckAsync("changes.atomic-conflict", AtomicConflictAsync).ConfigureAwait(false);
            await CheckAsync("changes.conflict-reasons", ConflictReasonsAsync).ConfigureAwait(false);
            await CheckAsync("changes.validation", ValidationAsync).ConfigureAwait(false);
            await CheckAsync("changes.deactivate", DeactivateAsync).ConfigureAwait(false);
            await CheckAsync("changes.inactive-item", InactiveItemAsync).ConfigureAwait(false);
            await CheckAsync("locks", LocksAsync).ConfigureAwait(false);
            await CheckAsync("cleanup", CleanupAsync).ConfigureAwait(false);
        }

        // ---- checks ----

        private async Task<string> ReadSnapshotAsync()
        {
            var response = await _client.GetSnapshotAsync(_cancellation).ConfigureAwait(false);
            var snapshot = Ok(response, "GET snapshot");
            var problems = TargetValues.Validate(snapshot);
            Expect(problems.Count == 0, $"the snapshot breaks section 3: {string.Join(" ", problems.Take(5))}{(problems.Count > 5 ? $" (+{problems.Count - 5} more)" : string.Empty)}");
            Expect(!snapshot.Items.Any(i => i.Key == KeyA || i.Key == KeyB), "the test keys already exist; run again.");
            _etag = snapshot.Etag;
            var header = response.EtagHeader is null ? "no ETag header (recommended)" : "ETag header present";
            return $"200, {snapshot.Items.Count} item(s), etag '{snapshot.Etag}', {header}.";
        }

        private async Task<string> MissingKeyAsync()
        {
            var response = await _anonymous.GetSnapshotAsync(_cancellation).ConfigureAwait(false);
            ExpectUnauthorized(response, "GET snapshot without a key");
            Expect(response.AsksForBearer, "the 401 carries no WWW-Authenticate: Bearer header (section 2).");
            return "401 unauthorized without a key, with WWW-Authenticate: Bearer.";
        }

        private async Task<string> WrongKeyAsync()
        {
            ExpectUnauthorized(await _wrongKey.GetSnapshotAsync(_cancellation).ConfigureAwait(false), "GET snapshot with a wrong key");

            var probeKey = $"{_options.KeyPrefix} {_runId} WRONG KEY";
            var post = await _wrongKey.PostChangesAsync(ChangeSet(TargetChange.Create(NextId(), probeKey, NewItem(probeKey, "1"))), _cancellation).ConfigureAwait(false);
            ExpectUnauthorized(post, "POST changes with a wrong key");

            var after = Ok(await _client.GetSnapshotAsync(_cancellation).ConfigureAwait(false), "GET snapshot");
            Expect(!after.Items.Any(i => i.Key == probeKey), "a change set sent with a wrong key was applied.");
            return "401 for GET snapshot and POST changes with a wrong key; nothing applied.";
        }

        private async Task<string> HealthAsync()
        {
            var response = await _client.GetHealthAsync(_cancellation).ConfigureAwait(false);
            if (response.Status == HttpStatusCode.NotFound)
            {
                throw new SkipException("not implemented (optional, section 9).");
            }

            var health = Ok(response, "GET health");
            Expect(health.Status == "ok", $"status is '{health.Status}', expected 'ok'.");
            Expect(health.ApiVersion == TargetApi.Version, $"apiVersion is '{health.ApiVersion}', expected '{TargetApi.Version}'.");
            ExpectUnauthorized(await _wrongKey.GetHealthAsync(_cancellation).ConfigureAwait(false), "GET health with a wrong key");
            return $"200 ok, apiVersion {health.ApiVersion}; 401 with a wrong key.";
        }

        private async Task<string> CreateAsync()
        {
            _creation = ChangeSet(
                TargetChange.Create(NextId(), KeyA, NewItem(KeyA, "100.5", attribute: "Black")),
                TargetChange.Create(NextId(), KeyB, NewItem(KeyB, "20")));
            var receipt = await ApplyAsync(_creation, "POST changes creating two items").ConfigureAwait(false);
            Expect(receipt.Etag != _etag, "the receipt's etag equals the etag before the change set.");
            _creationReceipt = receipt;

            var snapshot = await SnapshotAsync().ConfigureAwait(false);
            foreach (var change in _creation.Changes)
            {
                var item = Find(snapshot, change.Key) ?? throw new CheckException($"created item '{change.Key}' is not in the snapshot.");
                var content = change.Item!;
                Expect(item.Active, $"created item '{change.Key}' is not active.");
                Expect(item.Locks.Count == 0, $"created item '{change.Key}' has locks.");
                Expect(item.Code == content.Code && item.Name == content.Name && item.Type == content.Type && item.Series == content.Series && item.Currency == content.Currency,
                    $"created item '{change.Key}' does not hold the content that was sent.");
                ExpectPrices(item, content.Prices);
                Expect(item.Attributes.Count == content.Attributes.Count && content.Attributes.All(a => item.Attributes.GetValueOrDefault(a.Key) == a.Value),
                    $"created item '{change.Key}' does not hold the attributes that were sent.");
            }

            return $"200, receipt '{receipt.ReceiptId}', both items listed with the content sent.";
        }

        private async Task<string> ReplayAsync()
        {
            var response = await _client.PostChangesAsync(_creation!, _cancellation).ConfigureAwait(false);
            var replay = Ok(response, "replaying the creation");
            var original = _creationReceipt!;
            Expect(replay.ReceiptId == original.ReceiptId, $"the replay returned receipt '{replay.ReceiptId}', not the original '{original.ReceiptId}'.");
            Expect(replay.AppliedIds.SequenceEqual(original.AppliedIds), "the replay's appliedIds differ from the original receipt.");
            Expect(replay.Etag == original.Etag, $"the replay's etag '{replay.Etag}' differs from the original receipt's '{original.Etag}'.");
            Expect(replay.AppliedUtc == original.AppliedUtc, "the replay's appliedUtc differs from the original receipt.");

            var snapshot = await ExpectUnchangedAsync("a replay").ConfigureAwait(false);
            Expect(snapshot.Items.Count(i => i.Key == KeyA) == 1 && snapshot.Items.Count(i => i.Key == KeyB) == 1, "the replay created the items again.");
            return "200 with the original receipt, nothing applied again" + (response.Replayed ? ", Idempotent-Replayed: true." : "; Idempotent-Replayed header missing (recommended).");
        }

        private async Task<string> ReusedIdAsync()
        {
            var reused = _creation! with { Changes = [TargetChange.Set(NextId(), KeyA, TargetApi.Fields.Name, NameA, "Reused id")] };
            var response = await _client.PostChangesAsync(reused, _cancellation).ConfigureAwait(false);
            ExpectProblem(response, HttpStatusCode.UnprocessableEntity, TargetApi.ProblemCodes.ChangeSetIdReused, "a known changeSetId with other changes");
            await ExpectUnchangedAsync("the change set with a reused id").ConfigureAwait(false);
            return "422 change_set_id_reused; nothing applied.";
        }

        private async Task<string> FieldsAsync()
        {
            var changes = new List<TargetChange>
            {
                // The store may report "100.50"; old values are compared as amounts.
                TargetChange.Set(NextId(), KeyA, Price, "100.5", "110"),
                TargetChange.Set(NextId(), KeyA, TargetApi.Fields.Name, NameA, NameA + " II"),
                TargetChange.Set(NextId(), KeyB, TargetApi.Fields.Series, null, "Conformance series"),
            };
            if (_options.AttributeName is { } attribute)
            {
                changes.Add(TargetChange.Set(NextId(), KeyA, TargetApi.Fields.Attribute(attribute), "Black", "Grey"));
            }

            if (_options.SecondPricePoint is { } point)
            {
                changes.Add(TargetChange.Set(NextId(), KeyA, TargetApi.Fields.Price(point), null, "130"));
            }

            await ApplyAsync(ChangeSet([.. changes]), "POST changes setting fields").ConfigureAwait(false);
            await ExpectValuesAsync(changes).ConfigureAwait(false);
            return $"200; {changes.Count} field(s) hold the new values, '100.5' matched as an amount.";
        }

        private async Task<string> RemoveValuesAsync()
        {
            var changes = new List<TargetChange> { TargetChange.Set(NextId(), KeyB, TargetApi.Fields.Series, "Conformance series", null) };
            if (_options.AttributeName is { } attribute)
            {
                changes.Add(TargetChange.Set(NextId(), KeyA, TargetApi.Fields.Attribute(attribute), "Grey", null));
            }

            if (_options.SecondPricePoint is { } point)
            {
                changes.Add(TargetChange.Set(NextId(), KeyA, TargetApi.Fields.Price(point), "130", null));
            }

            await ApplyAsync(ChangeSet([.. changes]), "POST changes removing values").ConfigureAwait(false);
            await ExpectValuesAsync(changes).ConfigureAwait(false);
            return $"200; {changes.Count} value(s) removed.";
        }

        private async Task<string> AtomicConflictAsync()
        {
            var valid = TargetChange.Set(NextId(), KeyA, TargetApi.Fields.Name, NameA + " II", "Must not be applied");
            var stale = TargetChange.Set(NextId(), KeyB, Price, "999", "21");
            var response = await _client.PostChangesAsync(ChangeSet(valid, stale), _cancellation).ConfigureAwait(false);
            var problem = ExpectProblem(response, HttpStatusCode.Conflict, TargetApi.ProblemCodes.Conflict, "a change set with one stale old value");

            var conflicts = problem.Conflicts ?? [];
            Expect(conflicts.Count == 1, $"expected exactly the stale change in conflicts, found {conflicts.Count}.");
            var conflict = conflicts[0];
            Expect(conflict.ChangeId == stale.Id && conflict.Key == KeyB && conflict.Field == Price, "the conflict does not name the stale change.");
            Expect(conflict.Reason == TargetApi.ConflictReasons.ValueMismatch, $"reason is '{conflict.Reason}', expected 'value_mismatch'.");
            Expect(conflict.Expected == "999", $"expected is '{conflict.Expected}', expected the change's old value '999'.");
            Expect(TargetValues.ValuesEqual(Price, conflict.Actual, "20"), $"actual is '{conflict.Actual}', expected the current value 20.");
            Expect(!string.IsNullOrEmpty(problem.Etag), "the 409 carries no etag.");
            await ExpectUnchangedAsync("the change set with a conflict (the valid change was applied)").ConfigureAwait(false);
            return "409 conflict naming only the stale change; the valid change was not applied.";
        }

        private async Task<string> ConflictReasonsAsync()
        {
            var exists = TargetChange.Create(NextId(), KeyA, NewItem(KeyA, "1"));
            var missingKey = $"{_options.KeyPrefix} {_runId} MISSING";
            var missing = TargetChange.Set(NextId(), missingKey, TargetApi.Fields.Name, null, "Nothing");
            var stale = TargetChange.Set(NextId(), KeyB, TargetApi.Fields.Name, "Not the name", "Nothing");
            var response = await _client.PostChangesAsync(ChangeSet(exists, missing, stale), _cancellation).ConfigureAwait(false);
            var problem = ExpectProblem(response, HttpStatusCode.Conflict, TargetApi.ProblemCodes.Conflict, "a change set with three failing changes");

            var reasons = (problem.Conflicts ?? []).ToDictionary(c => c.ChangeId, c => c.Reason, StringComparer.Ordinal);
            Expect(reasons.Count == 3, $"expected all 3 failing changes in conflicts, found {reasons.Count}.");
            Expect(reasons.GetValueOrDefault(exists.Id) == TargetApi.ConflictReasons.Exists, "creating an existing key is not reported as 'exists'.");
            Expect(reasons.GetValueOrDefault(missing.Id) == TargetApi.ConflictReasons.NotFound, "changing a missing key is not reported as 'not_found'.");
            Expect(reasons.GetValueOrDefault(stale.Id) == TargetApi.ConflictReasons.ValueMismatch, "a stale old value is not reported as 'value_mismatch'.");
            await ExpectUnchangedAsync("the change set with conflicts").ConfigureAwait(false);
            return "409 listing every conflict: exists, not_found, value_mismatch.";
        }

        private async Task<string> ValidationAsync()
        {
            var cases = new (string Name, string Json)[]
            {
                ("not JSON", "{"),
                ("actor missing", Json(ChangeSet(Set(KeyA, TargetApi.Fields.Name, "x")) with { Actor = null! })),
                ("no changes", Json(ChangeSet())),
                ("unknown field 'colour'", Json(ChangeSet(Set(KeyA, "colour", "Red")))),
                ("price '1,5'", Json(ChangeSet(TargetChange.Set(NextId(), KeyA, Price, "110", "1,5")))),
                ("price '-1'", Json(ChangeSet(TargetChange.Set(NextId(), KeyA, Price, "110", "-1")))),
                ("price '1e3'", Json(ChangeSet(TargetChange.Set(NextId(), KeyA, Price, "110", "1e3")))),
                ("currency 'usd'", Json(ChangeSet(TargetChange.Set(NextId(), KeyA, TargetApi.Fields.Currency, _options.Currency, "usd")))),
                ("active 'yes'", Json(ChangeSet(TargetChange.Set(NextId(), KeyA, TargetApi.Fields.Active, "true", "yes")))),
                ("null code", Json(ChangeSet(TargetChange.Set(NextId(), KeyA, TargetApi.Fields.Code, CodeOf(KeyA), null)))),
                ("old equals new", Json(ChangeSet(TargetChange.Set(NextId(), KeyA, Price, "110", "110.00")))),
                ("two changes on one field", Json(ChangeSet(Set(KeyA, TargetApi.Fields.Name, "x"), Set(KeyA, TargetApi.Fields.Name, "y")))),
                ("duplicate change id", Json(ChangeSet(TargetChange.Set("dup", KeyA, TargetApi.Fields.Name, NameA + " II", "x"), TargetChange.Set("dup", KeyB, TargetApi.Fields.Name, NameB, "y")))),
                ("created and changed in one set", Json(ChangeSet(TargetChange.Create(NextId(), "NEW " + _runId, NewItem("NEW " + _runId, "1")), Set("NEW " + _runId, TargetApi.Fields.Name, "x")))),
                ("old and new on a creation", Json(ChangeSet(TargetChange.Create(NextId(), "NEW2 " + _runId, NewItem("NEW2 " + _runId, "1")) with { New = "x" }))),
                ("change set id with a space", Json(ChangeSet(Set(KeyA, TargetApi.Fields.Name, "x")) with { ChangeSetId = "has space" })),
            };

            var wrong = new List<string>();
            foreach (var (name, json) in cases)
            {
                var response = await _client.PostChangesAsync(json, _cancellation).ConfigureAwait(false);
                if (response.Status != HttpStatusCode.BadRequest || response.Problem?.Code != TargetApi.ProblemCodes.InvalidRequest)
                {
                    wrong.Add($"{name}: {Describe(response)}");
                }
            }

            Expect(wrong.Count == 0, $"expected 400 invalid_request for: {string.Join("; ", wrong)}");
            await ExpectUnchangedAsync("an invalid request").ConfigureAwait(false);
            return $"400 invalid_request for all {cases.Length} invalid requests; nothing applied.";
        }

        private async Task<string> DeactivateAsync()
        {
            await ApplyAsync(ChangeSet(TargetChange.Set(NextId(), KeyB, TargetApi.Fields.Active, "true", "false")), "POST changes deactivating an item").ConfigureAwait(false);
            var item = Find(await SnapshotAsync().ConfigureAwait(false), KeyB)
                ?? throw new CheckException("the deactivated item disappeared from the snapshot; removal must deactivate, never delete.");
            Expect(!item.Active, "the item is still active.");
            Expect(TargetValues.ValuesEqual(Price, item.Prices.GetValueOrDefault(_options.PricePoint), "20") && item.Name == NameB,
                "deactivation changed the item's other fields.");
            return "200; the item is listed with active: false and its data intact.";
        }

        private async Task<string> InactiveItemAsync()
        {
            await ApplyAsync(ChangeSet(TargetChange.Set(NextId(), KeyB, Price, "20.0", "22")), "POST changes on an inactive item").ConfigureAwait(false);
            await ApplyAsync(ChangeSet(TargetChange.Set(NextId(), KeyB, TargetApi.Fields.Active, "false", "true")), "POST changes activating the item again").ConfigureAwait(false);
            var item = Find(await SnapshotAsync().ConfigureAwait(false), KeyB) ?? throw new CheckException("the item is missing.");
            Expect(item.Active, "the item was not activated again.");
            Expect(TargetValues.ValuesEqual(Price, item.Prices.GetValueOrDefault(_options.PricePoint), "22"), "the price change on the inactive item was not kept.");
            return "200; an inactive item's price can change, and the item can be activated again.";
        }

        private async Task<string> LocksAsync()
        {
            if (_options.LockField is not { } lockField)
            {
                throw new SkipException("no LockField callback was given (locks cannot be set through the API).");
            }

            await lockField(KeyA, Price, _cancellation).ConfigureAwait(false);
            var item = Find(await SnapshotAsync().ConfigureAwait(false), KeyA) ?? throw new CheckException("the item is missing.");
            Expect(item.Locks.Contains(Price), $"the snapshot does not list the lock '{Price}' (locks: [{string.Join(", ", item.Locks)}]).");

            await ApplyAsync(ChangeSet(TargetChange.Set(NextId(), KeyA, Price, "110", "111")), "POST changes on a locked field").ConfigureAwait(false);
            var after = Find(await SnapshotAsync().ConfigureAwait(false), KeyA)!;
            Expect(TargetValues.ValuesEqual(Price, after.Prices.GetValueOrDefault(_options.PricePoint), "111"), "a change to a locked field was not applied; locks are a review signal, not a write barrier.");
            return "the lock is listed, and an approved change to the locked field is applied.";
        }

        private async Task<string> CleanupAsync()
        {
            var snapshot = await SnapshotAsync().ConfigureAwait(false);
            var active = snapshot.Items.Where(i => (i.Key == KeyA || i.Key == KeyB) && i.Active).ToList();
            if (active.Count > 0)
            {
                await ApplyAsync(ChangeSet([.. active.Select(i => TargetChange.Set(NextId(), i.Key, TargetApi.Fields.Active, "true", "false"))]), "POST changes deactivating the test items").ConfigureAwait(false);
            }

            return $"the test items '{KeyA}' and '{KeyB}' are left deactivated.";
        }

        // ---- helpers ----

        private string NameA => $"Conformance {_runId} A";

        private string NameB => $"Conformance {_runId} B";

        private string CodeOf(string key) => key.Replace(' ', '-');

        private NewTargetItem NewItem(string key, string price, string? attribute = null) => new()
        {
            Code = CodeOf(key),
            Name = key == KeyA ? NameA : key == KeyB ? NameB : $"Conformance {_runId}",
            Type = _options.ItemType,
            Currency = _options.Currency,
            Prices = new Dictionary<string, string> { [_options.PricePoint] = price },
            Attributes = attribute is not null && _options.AttributeName is { } name
                ? new Dictionary<string, string> { [name] = attribute }
                : new Dictionary<string, string>(),
        };

        private string NextId() => $"{_runId}-{++_sequence}";

        private TargetChange Set(string key, string field, string newValue) => TargetChange.Set(NextId(), key, field, null, newValue);

        private TargetChangeSet ChangeSet(params TargetChange[] changes) =>
            new() { ChangeSetId = $"conformance-{NextId()}", Actor = _options.Actor, Changes = changes };

        private static string Json(TargetChangeSet changeSet) => TargetApiJson.Serialize(changeSet);

        private static TargetItem? Find(TargetSnapshot snapshot, string key) => snapshot.Items.FirstOrDefault(i => i.Key == key);

        private async Task<TargetReceipt> ApplyAsync(TargetChangeSet changeSet, string what)
        {
            var receipt = Ok(await _client.PostChangesAsync(changeSet, _cancellation).ConfigureAwait(false), what);
            Expect(receipt.ChangeSetId == changeSet.ChangeSetId, $"{what}: the receipt names change set '{receipt.ChangeSetId}'.");
            Expect(!string.IsNullOrEmpty(receipt.ReceiptId), $"{what}: the receipt has no receiptId.");
            Expect(!string.IsNullOrEmpty(receipt.Etag), $"{what}: the receipt has no etag.");
            Expect(receipt.AppliedIds.SequenceEqual(changeSet.Changes.Select(c => c.Id)), $"{what}: appliedIds are not the change ids in request order.");
            return receipt;
        }

        private async Task<TargetSnapshot> SnapshotAsync()
        {
            var snapshot = Ok(await _client.GetSnapshotAsync(_cancellation).ConfigureAwait(false), "GET snapshot");
            _etag = snapshot.Etag;
            return snapshot;
        }

        /// <summary>The catalog must be exactly as it was at the last snapshot: same etag.</summary>
        private async Task<TargetSnapshot> ExpectUnchangedAsync(string after)
        {
            var before = _etag;
            var snapshot = Ok(await _client.GetSnapshotAsync(_cancellation).ConfigureAwait(false), "GET snapshot");
            Expect(snapshot.Etag == before, $"the catalog changed (etag '{before}' -> '{snapshot.Etag}') after {after}; nothing may be applied.");
            return snapshot;
        }

        private async Task ExpectValuesAsync(IEnumerable<TargetChange> changes)
        {
            var snapshot = await SnapshotAsync().ConfigureAwait(false);
            foreach (var change in changes)
            {
                var item = Find(snapshot, change.Key) ?? throw new CheckException($"'{change.Key}' is missing from the snapshot.");
                var actual = TargetValues.Read(item, change.Field);
                Expect(TargetValues.ValuesEqual(change.Field, actual, change.New), $"{change.Key} {change.Field} is '{actual ?? "null"}', expected '{change.New ?? "null"}'.");
            }
        }

        private static void ExpectPrices(TargetItem item, IReadOnlyDictionary<string, string> expected)
        {
            Expect(item.Prices.Count == expected.Count && expected.All(p => TargetValues.ValuesEqual(TargetApi.Fields.Price(p.Key), item.Prices.GetValueOrDefault(p.Key), p.Value)),
                $"'{item.Key}' prices are {{{string.Join(", ", item.Prices.Select(p => $"{p.Key}: {p.Value}"))}}}, expected {{{string.Join(", ", expected.Select(p => $"{p.Key}: {p.Value}"))}}}.");
        }

        private static T Ok<T>(TargetResponse<T> response, string what)
            where T : class
        {
            if (response.Status != HttpStatusCode.OK || response.Body is null)
            {
                throw new CheckException($"{what}: expected 200 with a valid body, got {Describe(response)}");
            }

            return response.Body;
        }

        private static void ExpectUnauthorized<T>(TargetResponse<T> response, string what)
            where T : class
        {
            ExpectProblem(response, HttpStatusCode.Unauthorized, TargetApi.ProblemCodes.Unauthorized, what);
        }

        private static TargetProblem ExpectProblem<T>(TargetResponse<T> response, HttpStatusCode status, string code, string what)
            where T : class
        {
            if (response.Status != status || response.Problem is null || response.Problem.Code != code)
            {
                throw new CheckException($"{what}: expected {(int)status} {code}, got {Describe(response)}");
            }

            return response.Problem;
        }

        private static string Describe<T>(TargetResponse<T> response)
            where T : class
        {
            var code = response.Problem?.Code is { } c ? $" {c}" : string.Empty;
            var error = response.ReadError is { } e ? $" ({e})" : string.Empty;
            return $"{(int)response.Status}{code}{error}";
        }

        private static void Expect(bool condition, string message)
        {
            if (!condition)
            {
                throw new CheckException(message);
            }
        }

        private void Skip(string name, string reason) => _checks.Add(new ConformanceCheck(name, ConformanceOutcome.Skipped, reason));

        private async Task<bool> CheckAsync(string name, Func<Task<string>> check)
        {
            try
            {
                _checks.Add(new ConformanceCheck(name, ConformanceOutcome.Passed, await check().ConfigureAwait(false)));
                return true;
            }
            catch (SkipException ex)
            {
                _checks.Add(new ConformanceCheck(name, ConformanceOutcome.Skipped, ex.Message));
                return true;
            }
            catch (CheckException ex)
            {
                _checks.Add(new ConformanceCheck(name, ConformanceOutcome.Failed, ex.Message));
                return false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !_cancellation.IsCancellationRequested)
            {
                // A transport error, a timeout or an answer the kit cannot interpret fails the check, not the run.
                _checks.Add(new ConformanceCheck(name, ConformanceOutcome.Failed, string.Create(CultureInfo.InvariantCulture, $"request failed: {ex.GetType().Name}: {ex.Message}")));
                return false;
            }
        }
    }

    private sealed class CheckException(string message) : Exception(message);

    private sealed class SkipException(string message) : Exception(message);
}
