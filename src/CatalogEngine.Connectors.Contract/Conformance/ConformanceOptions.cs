namespace CatalogEngine.Connectors.Contract.Conformance;

/// <summary>How the conformance kit shapes the test items it creates, so they fit what the store can hold.</summary>
public sealed record ConformanceOptions
{
    public static ConformanceOptions Default { get; } = new();

    /// <summary>Currency of the test items; one the store supports.</summary>
    public string Currency { get; init; } = "USD";

    /// <summary>The price point every test item has.</summary>
    public string PricePoint { get; init; } = "List";

    /// <summary>A second price point to add and remove; null when the store keeps one point per item.</summary>
    public string? SecondPricePoint { get; init; } = "Leather";

    /// <summary>An attribute to set, change and remove; null when the store keeps no free attributes.</summary>
    public string? AttributeName { get; init; } = "Color";

    /// <summary>The <c>type</c> of the test items, for stores that need one (for example to pick a category).</summary>
    public string? ItemType { get; init; }

    /// <summary>Start of the test items' keys and codes; a random run id follows it.</summary>
    public string KeyPrefix { get; init; } = "CONFORMANCE";

    /// <summary>The <c>actor</c> sent with every change set.</summary>
    public string Actor { get; init; } = "catalog-target-conformance";

    /// <summary>
    /// Locks a field of an item in the store by other means (an admin call, a database update), since locks cannot be
    /// set through the API: arguments are the item key and the lock entry. When null, lock reporting is not checked.
    /// </summary>
    public Func<string, string, CancellationToken, Task>? LockField { get; init; }
}
