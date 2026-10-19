namespace CatalogEngine.Studio.Infrastructure;

/// <summary>How a workspace reaches its store.</summary>
public enum WorkspaceKind
{
    /// <summary>A JSON file target in Studio's data folder (catalog.json + journal.jsonl); for demos and trials.</summary>
    JsonFile,

    /// <summary>A store that serves the Catalog Target API v1.</summary>
    TargetApi,
}

/// <summary>One store and everything Studio keeps for it: profiles, imports, and (for API stores) the journal.</summary>
public sealed record Workspace
{
    public required long Id { get; init; }

    public required string Name { get; init; }

    public required WorkspaceKind Kind { get; init; }

    /// <summary>The store's Target API base URL (API workspaces).</summary>
    public string? ApiUrl { get; init; }

    /// <summary>The API key, protected with ASP.NET Core data protection; never shown again.</summary>
    public string? ProtectedApiKey { get; init; }

    /// <summary>Last four characters of the key, to tell keys apart.</summary>
    public string? ApiKeyHint { get; init; }

    public decimal PriceJumpPercent { get; init; } = 15m;

    public bool IsDemo { get; init; }

    public required DateTimeOffset CreatedUtc { get; init; }
}

/// <summary>A supplier profile kept in a workspace (the JSON as uploaded).</summary>
public sealed record StoredProfile
{
    public required long Id { get; init; }

    public required long WorkspaceId { get; init; }

    public required string Name { get; init; }

    public required string Kind { get; init; }

    public string? Description { get; init; }

    public required string Json { get; init; }

    public required DateTimeOffset UpdatedUtc { get; init; }
}

/// <summary>An uploaded source file (price list), kept so a review can show where every value came from.</summary>
public sealed record StoredFile
{
    public required long Id { get; init; }

    public required long WorkspaceId { get; init; }

    public required string Name { get; init; }

    public required string Sha256 { get; init; }

    public required long Length { get; init; }

    public required DateTimeOffset CreatedUtc { get; init; }

    public bool IsPdf => Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
}

public enum ImportStatus
{
    /// <summary>The file was read; the read summary is ready.</summary>
    Read,

    /// <summary>The read was compared with the store; the review is ready.</summary>
    Compared,

    /// <summary>At least one selection of the review was applied.</summary>
    Applied,
}

/// <summary>One price list read with one profile, its comparison with the store, and what was applied from it.</summary>
public sealed record ImportRecord
{
    public required long Id { get; init; }

    public required long WorkspaceId { get; init; }

    public required long FileId { get; init; }

    public required string FileName { get; init; }

    public long? ProfileId { get; init; }

    public required string ProfileName { get; init; }

    /// <summary>The profile as it was when the file was read, so a later edit of the profile does not change this import.</summary>
    public required string ProfileJson { get; init; }

    public required string SnapshotJson { get; init; }

    public required int ItemCount { get; init; }

    public required int ErrorCount { get; init; }

    /// <summary>Errors that stop the comparison (every error except duplicate keys, which become blocked changes).</summary>
    public required int BlockingErrorCount { get; init; }

    public required int WarningCount { get; init; }

    public string? ChangeSetJson { get; init; }

    public DateTimeOffset? ComparedUtc { get; init; }

    public required ImportStatus Status { get; init; }

    public required DateTimeOffset CreatedUtc { get; init; }

    public required string CreatedBy { get; init; }
}

/// <summary>A journal entry written by applying (part of) an import.</summary>
public sealed record ImportApply(long ImportId, string JournalId, IReadOnlyList<string> ChangeIds, DateTimeOffset Utc);
