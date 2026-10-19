using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using CatalogEngine.Studio.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace CatalogEngine.Studio.Tests;

/// <summary>Studio in memory (TestServer), with its own data folder that is deleted afterwards.</summary>
public sealed class StudioFactory : WebApplicationFactory<Program>
{
    public StudioFactory(IReadOnlyDictionary<string, string?>? settings = null, Action<IServiceCollection>? services = null)
    {
        Settings = settings ?? new Dictionary<string, string?>();
        ExtraServices = services;
        DataDirectory = Path.Combine(Path.GetTempPath(), "catalog-engine-studio-tests", Guid.NewGuid().ToString("N"));
    }

    public string DataDirectory { get; }

    private IReadOnlyDictionary<string, string?> Settings { get; }

    private Action<IServiceCollection>? ExtraServices { get; }

    public StudioStore Store => Services.GetRequiredService<StudioStore>();

    public WorkspaceTargets Targets => Services.GetRequiredService<WorkspaceTargets>();

    /// <summary>A client that does not follow redirects, so tests can see where a form sends them.</summary>
    public StudioClient Client(string? language = null)
    {
        var http = CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        if (language is not null)
        {
            http.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue(language));
        }

        return new StudioClient(http);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Studio:DataDirectory", DataDirectory);
        foreach (var (key, value) in Settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services => ExtraServices?.Invoke(services));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(DataDirectory, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a leftover temp folder must not fail a test run.
        }
    }
}

/// <summary>An HTTP client that speaks Studio's forms: it reads the antiforgery token from a page and posts with it.</summary>
public sealed partial class StudioClient(HttpClient http) : IDisposable
{
    public HttpClient Http => http;

    public void Dispose() => http.Dispose();

    public async Task<string> GetPage(string url)
    {
        using var response = await http.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {url} answered {(int)response.StatusCode}: {body}");
        return body;
    }

    /// <summary>
    /// Posts a form found on <paramref name="pageUrl"/> to its handler and returns the response. A page that shows no
    /// form (to test that the handler still refuses) takes its antiforgery token from <paramref name="tokenFrom"/>.
    /// </summary>
    public async Task<HttpResponseMessage> Post(string pageUrl, string handler, IEnumerable<KeyValuePair<string, string>> fields, string? tokenFrom = null)
    {
        var html = await GetPage(tokenFrom ?? pageUrl);
        var all = fields.ToList();

        // Like a browser, send the review's comparison stamp along unless the test sets its own.
        if (ComparedPattern().Match(html) is { Success: true } stamp && all.All(f => f.Key != "compared"))
        {
            all.Add(new("compared", WebUtility.HtmlDecode(stamp.Groups[1].Value)));
        }

        var content = new FormUrlEncodedContent(all.Append(new("__RequestVerificationToken", TokenOf(html, tokenFrom ?? pageUrl))));
        return await http.PostAsync(Handler(pageUrl, handler), content);
    }

    /// <summary>Posts a multipart form with one file.</summary>
    public async Task<HttpResponseMessage> PostFile(string pageUrl, string handler, string fileField, string fileName, byte[] file, IEnumerable<KeyValuePair<string, string>>? fields = null)
    {
        var token = await Token(pageUrl);
        using var content = new MultipartFormDataContent();
        foreach (var (name, value) in (fields ?? []).Append(new("__RequestVerificationToken", token)))
        {
            content.Add(new StringContent(value), name);
        }

        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(part, fileField, fileName);
        return await http.PostAsync(Handler(pageUrl, handler), content);
    }

    /// <summary>The redirect target of a response, asserting it is one.</summary>
    public static string RedirectOf(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Found, $"expected a redirect, got {(int)response.StatusCode}: {response.Content.ReadAsStringAsync().Result}");
        return response.Headers.Location!.OriginalString;
    }

    private async Task<string> Token(string pageUrl) => TokenOf(await GetPage(pageUrl), pageUrl);

    private static string TokenOf(string html, string pageUrl)
    {
        var match = TokenPattern().Match(html);
        Assert.True(match.Success, $"no antiforgery token on {pageUrl}");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static string Handler(string pageUrl, string handler) =>
        pageUrl + (pageUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "handler=" + handler;

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("name=\"compared\" value=\"([^\"]*)\"")]
    private static partial Regex ComparedPattern();
}
