namespace CatalogEngine;

public enum ProblemSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>
/// Something a reader or validator wants a human to look at. Problems are data, not exceptions, so a single run can
/// report every issue in a price list at once instead of stopping at the first one.
/// </summary>
public sealed record Problem
{
    public required ProblemSeverity Severity { get; init; }

    /// <summary>Stable machine-readable code, see <see cref="ProblemCodes"/>.</summary>
    public required string Code { get; init; }

    public required string Message { get; init; }

    public string? Key { get; init; }

    public SourceRef? Source { get; init; }

    /// <summary>Other locations involved, e.g. every row that produced a duplicate key.</summary>
    public IReadOnlyList<SourceRef> Related { get; init; } = [];

    public static Problem Error(string code, string message, string? key = null, SourceRef? source = null) =>
        new() { Severity = ProblemSeverity.Error, Code = code, Message = message, Key = key, Source = source };

    public static Problem Warning(string code, string message, string? key = null, SourceRef? source = null) =>
        new() { Severity = ProblemSeverity.Warning, Code = code, Message = message, Key = key, Source = source };

    public static Problem Info(string code, string message, string? key = null, SourceRef? source = null) =>
        new() { Severity = ProblemSeverity.Info, Code = code, Message = message, Key = key, Source = source };

    public override string ToString()
    {
        var where = Source is null ? string.Empty : $" [{Source}]";
        return $"{Severity.ToString().ToUpperInvariant()} {Code}: {Message}{where}";
    }
}

/// <summary>Well-known problem codes shared by the engine and the readers.</summary>
public static class ProblemCodes
{
    /// <summary>The same normalized key appears more than once in one snapshot.</summary>
    public const string DuplicateKey = "duplicate-key";

    /// <summary>A row looked like an item but had no code.</summary>
    public const string MissingCode = "missing-code";

    /// <summary>A price cell could not be parsed as money.</summary>
    public const string InvalidPrice = "invalid-price";

    /// <summary>A row matched the item pattern but carried no price at all.</summary>
    public const string NoPrices = "no-prices";

    /// <summary>A price cell named a currency that differs from the profile currency.</summary>
    public const string CurrencyMismatch = "currency-mismatch";

    /// <summary>A configured column, sheet or page was not found in the source.</summary>
    public const string LayoutMismatch = "layout-mismatch";

    /// <summary>A row was skipped by a profile rule (informational).</summary>
    public const string Skipped = "skipped";
}
