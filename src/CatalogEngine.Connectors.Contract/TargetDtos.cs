namespace CatalogEngine.Connectors.Contract;

/// <summary>One item as the store reports it (section 3.1).</summary>
public sealed record TargetItem
{
    /// <summary>The item's identity in the store; unique among all items, never changes.</summary>
    public required string Key { get; init; }

    /// <summary>The product code as printed by the supplier.</summary>
    public required string Code { get; init; }

    public string? Series { get; init; }

    public string? Name { get; init; }

    public string? Type { get; init; }

    public IReadOnlyDictionary<string, string> Attributes { get; init; } = new Dictionary<string, string>();

    /// <summary>Price point name to money string (section 3.2).</summary>
    public IReadOnlyDictionary<string, string> Prices { get; init; } = new Dictionary<string, string>();

    /// <summary>ISO 4217 code, three upper-case letters.</summary>
    public required string Currency { get; init; }

    /// <summary>False for an item that was removed (deactivated).</summary>
    public required bool Active { get; init; }

    /// <summary>Values the store protects (section 6).</summary>
    public IReadOnlyList<string> Locks { get; init; } = [];
}

/// <summary>Response of <c>GET {base}/snapshot</c> (section 4).</summary>
public sealed record TargetSnapshot
{
    /// <summary>Opaque version token of the whole catalog.</summary>
    public required string Etag { get; init; }

    public DateTimeOffset? GeneratedUtc { get; init; }

    /// <summary>Every item, active and inactive.</summary>
    public required IReadOnlyList<TargetItem> Items { get; init; }
}

/// <summary>The content of an item to create: <see cref="TargetItem"/> without key, active flag and locks.</summary>
public sealed record NewTargetItem
{
    public required string Code { get; init; }

    public string? Series { get; init; }

    public string? Name { get; init; }

    public string? Type { get; init; }

    public IReadOnlyDictionary<string, string> Attributes { get; init; } = new Dictionary<string, string>();

    public IReadOnlyDictionary<string, string> Prices { get; init; } = new Dictionary<string, string>();

    public required string Currency { get; init; }
}

/// <summary>One change of a change set (section 5.1).</summary>
public sealed record TargetChange
{
    /// <summary>Client-chosen id, unique within the change set; echoed in receipts and conflicts.</summary>
    public required string Id { get; init; }

    public required string Key { get; init; }

    /// <summary>A field path (section 3.3), or <c>item</c> to create the item.</summary>
    public required string Field { get; init; }

    /// <summary>The value the field must hold now; null means "no value". Null for <c>item</c>.</summary>
    public string? Old { get; init; }

    /// <summary>The value to write; null removes it. Null for <c>item</c>.</summary>
    public string? New { get; init; }

    /// <summary>For <c>item</c> only: the content of the item to create.</summary>
    public NewTargetItem? Item { get; init; }

    /// <summary>A change that creates <paramref name="key"/> with <paramref name="item"/>.</summary>
    public static TargetChange Create(string id, string key, NewTargetItem item) =>
        new() { Id = id, Key = key, Field = TargetApi.Fields.Item, Item = item };

    /// <summary>A change that sets one field from <paramref name="oldValue"/> to <paramref name="newValue"/>.</summary>
    public static TargetChange Set(string id, string key, string field, string? oldValue, string? newValue) =>
        new() { Id = id, Key = key, Field = field, Old = oldValue, New = newValue };
}

/// <summary>Request body of <c>POST {base}/changes</c>.</summary>
public sealed record TargetChangeSet
{
    /// <summary>Client-chosen id that makes retries safe (section 7).</summary>
    public required string ChangeSetId { get; init; }

    /// <summary>Who asked for the change; the store records it.</summary>
    public required string Actor { get; init; }

    public required IReadOnlyList<TargetChange> Changes { get; init; }
}

/// <summary>Response of an applied (or replayed) change set (section 5.3).</summary>
public sealed record TargetReceipt
{
    public required string ChangeSetId { get; init; }

    /// <summary>The store's journal entry for the change set.</summary>
    public required string ReceiptId { get; init; }

    /// <summary>Every change id of the set, in request order.</summary>
    public required IReadOnlyList<string> AppliedIds { get; init; }

    /// <summary>The catalog's version token right after the change set was applied.</summary>
    public required string Etag { get; init; }

    public required DateTimeOffset AppliedUtc { get; init; }
}

/// <summary>A change whose precondition failed (section 5.3).</summary>
public sealed record TargetConflict
{
    public required string ChangeId { get; init; }

    public required string Key { get; init; }

    public required string Field { get; init; }

    /// <summary>One of <see cref="TargetApi.ConflictReasons"/>.</summary>
    public required string Reason { get; init; }

    /// <summary>The change's <c>old</c> value (value mismatches only).</summary>
    public string? Expected { get; init; }

    /// <summary>The field's current value (value mismatches only).</summary>
    public string? Actual { get; init; }
}

/// <summary>One problem of an invalid or unsupported request.</summary>
public sealed record TargetRequestError
{
    /// <summary>The change the problem is about, when it is about one.</summary>
    public string? ChangeId { get; init; }

    public required string Message { get; init; }
}

/// <summary>An error response (<c>application/problem+json</c>, section 8).</summary>
public sealed record TargetProblem
{
    public string? Type { get; init; }

    public required string Title { get; init; }

    public required int Status { get; init; }

    public string? Detail { get; init; }

    /// <summary>One of <see cref="TargetApi.ProblemCodes"/>.</summary>
    public required string Code { get; init; }

    public IReadOnlyList<TargetRequestError>? Errors { get; init; }

    public IReadOnlyList<TargetConflict>? Conflicts { get; init; }

    /// <summary>The catalog's current version token (conflicts only).</summary>
    public string? Etag { get; init; }
}

/// <summary>Response of the optional <c>GET {base}/health</c> (section 9).</summary>
public sealed record TargetHealth
{
    /// <summary><c>ok</c> when the store can serve the API.</summary>
    public required string Status { get; init; }

    /// <summary>The contract version the store serves at this base URL (<c>1</c>).</summary>
    public required string ApiVersion { get; init; }

    public string? Name { get; init; }
}
