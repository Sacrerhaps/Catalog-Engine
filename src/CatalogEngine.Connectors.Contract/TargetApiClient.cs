using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace CatalogEngine.Connectors.Contract;

/// <summary>One answer of a store: the status, the body read as <typeparamref name="T"/> or as a problem, and the raw text.</summary>
public sealed record TargetResponse<T>
    where T : class
{
    public required HttpStatusCode Status { get; init; }

    /// <summary>The body read as <typeparamref name="T"/> (2xx only), or null.</summary>
    public T? Body { get; init; }

    /// <summary>The body read as a problem (4xx and 5xx), or null.</summary>
    public TargetProblem? Problem { get; init; }

    /// <summary>Why the body could not be read as expected, or null.</summary>
    public string? ReadError { get; init; }

    /// <summary>The body as received.</summary>
    public string RawBody { get; init; } = string.Empty;

    /// <summary>The <c>ETag</c> header, without quotes, or null.</summary>
    public string? EtagHeader { get; init; }

    /// <summary>True when the store marked the answer as a replay (<see cref="TargetApi.ReplayedHeader"/>).</summary>
    public bool Replayed { get; init; }

    /// <summary>True when the store asked for Bearer authentication (<c>WWW-Authenticate: Bearer</c>).</summary>
    public bool AsksForBearer { get; init; }

    public bool IsSuccess => (int)Status is >= 200 and < 300;
}

/// <summary>
/// A typed HTTP client for one store's Catalog Target API. It never throws for an HTTP status: every answer, including
/// errors and unreadable bodies, comes back as a <see cref="TargetResponse{T}"/> for the caller to judge.
/// </summary>
public sealed class TargetApiClient
{
    private readonly HttpClient _http;
    private readonly string _base;
    private readonly string? _apiKey;

    /// <param name="http">The HTTP client; its own base address is not used.</param>
    /// <param name="baseUri">The store's <c>{base}</c>, e.g. <c>https://store.example/api/catalog/v1</c>.</param>
    /// <param name="apiKey">The API key, or null to send no <c>Authorization</c> header.</param>
    public TargetApiClient(HttpClient http, Uri baseUri, string? apiKey)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(baseUri);
        if (!baseUri.IsAbsoluteUri)
        {
            throw new ArgumentException("The base URL must be absolute.", nameof(baseUri));
        }

        _http = http;
        _base = baseUri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        _apiKey = apiKey;
    }

    /// <summary>The absolute URL of <paramref name="path"/> under the base URL.</summary>
    public Uri Endpoint(string path) => new($"{_base}/{path}", UriKind.Absolute);

    public Task<TargetResponse<TargetSnapshot>> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
        SendAsync<TargetSnapshot>(HttpMethod.Get, TargetApi.SnapshotPath, content: null, cancellationToken);

    public Task<TargetResponse<TargetHealth>> GetHealthAsync(CancellationToken cancellationToken = default) =>
        SendAsync<TargetHealth>(HttpMethod.Get, TargetApi.HealthPath, content: null, cancellationToken);

    public Task<TargetResponse<TargetReceipt>> PostChangesAsync(TargetChangeSet changeSet, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changeSet);
        return PostChangesAsync(TargetApiJson.Serialize(changeSet), cancellationToken);
    }

    /// <summary>Posts <paramref name="json"/> as it is, for requests the typed model cannot express (malformed ones).</summary>
    public Task<TargetResponse<TargetReceipt>> PostChangesAsync(string json, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(json);
        return SendAsync<TargetReceipt>(HttpMethod.Post, TargetApi.ChangesPath, new StringContent(json, Encoding.UTF8, "application/json"), cancellationToken);
    }

    private async Task<TargetResponse<T>> SendAsync<T>(HttpMethod method, string path, HttpContent? content, CancellationToken cancellationToken)
        where T : class
    {
        using var request = new HttpRequestMessage(method, Endpoint(path)) { Content = content };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (_apiKey is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        }

        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var raw = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var success = response.IsSuccessStatusCode;
        T? body = null;
        TargetProblem? problem = null;
        string? readError = null;
        if ((int)response.StatusCode is not 204 and not 304)
        {
            try
            {
                if (success)
                {
                    body = TargetApiJson.Deserialize<T>(raw);
                }
                else
                {
                    problem = TargetApiJson.Deserialize<TargetProblem>(raw);
                }
            }
            catch (JsonException ex)
            {
                readError = $"The body is not a valid {(success ? typeof(T).Name : nameof(TargetProblem))}: {ex.Message}";
            }
        }

        return new TargetResponse<T>
        {
            Status = response.StatusCode,
            Body = body,
            Problem = problem,
            ReadError = readError,
            RawBody = raw,
            EtagHeader = response.Headers.ETag?.Tag.Trim('"'),
            Replayed = response.Headers.TryGetValues(TargetApi.ReplayedHeader, out var replayed)
                && replayed.Any(v => string.Equals(v.Trim(), "true", StringComparison.OrdinalIgnoreCase)),
            AsksForBearer = response.Headers.WwwAuthenticate.Any(h => string.Equals(h.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)),
        };
    }
}
