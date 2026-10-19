namespace CatalogEngine.Connectors.Rest;

/// <summary>How a <see cref="RestTarget"/> reaches a store.</summary>
public sealed record RestTargetOptions
{
    /// <summary>The store's <c>{base}</c>, e.g. <c>https://store.example/api/catalog/v1</c>.</summary>
    /// <remarks>HTTPS is required, except on a local development host (<c>localhost</c>, <c>127.0.0.1</c>, <c>[::1]</c>).</remarks>
    public required Uri BaseUri { get; init; }

    /// <summary>The API key the store issued; sent as <c>Authorization: Bearer</c>.</summary>
    public required string ApiKey { get; init; }

    /// <summary>
    /// How often a change set is sent when the store does not answer (a broken connection, a timeout, a <c>5xx</c>).
    /// Every attempt carries the same change set id, so the store applies it at most once (section 7). Default 3.
    /// </summary>
    public int MaxAttempts { get; init; } = 3;

    /// <summary>Pause between attempts. Default one second.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The <see cref="SourceRef.File"/> of items read from the store, so a review can tell the store's values from a
    /// price list's. Default <c>store</c>.
    /// </summary>
    public string SourceName { get; init; } = "store";

    /// <summary>True when <paramref name="uri"/> may carry an API key: HTTPS, or plain HTTP to a local development host.</summary>
    public static bool IsAllowedBase(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri)
        {
            return false;
        }

        return uri.Scheme == Uri.UriSchemeHttps
            || (uri.Scheme == Uri.UriSchemeHttp && (uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)));
    }
}

/// <summary>The outcome of <see cref="RestTarget.CheckConnection"/>.</summary>
/// <param name="Succeeded">True when the store answered and accepted the key.</param>
/// <param name="Message">What happened, for a person.</param>
/// <param name="StoreName">The name the store gives in <c>health</c>, when it gives one.</param>
/// <param name="ItemCount">Items in the store (active and inactive), when the catalog was read.</param>
/// <param name="ActiveCount">Active items, when the catalog was read.</param>
public sealed record TargetConnectionCheck(bool Succeeded, string Message, string? StoreName = null, int? ItemCount = null, int? ActiveCount = null);
