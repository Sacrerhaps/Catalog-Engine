using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.Extensions.Options;

namespace CatalogEngine.Studio.Infrastructure;

/// <summary>
/// Studio is a local tool: by default it listens on 127.0.0.1 only. Listening on any other address is refused unless
/// basic authentication is configured, so a catalog and its store keys are never served to a network unprotected.
/// </summary>
public static class LocalBinding
{
    public const string DefaultUrl = "http://127.0.0.1:5310";

    /// <summary>Binds to <see cref="DefaultUrl"/> when no URL is configured; refuses non-local URLs without basic auth.</summary>
    /// <exception cref="InvalidOperationException">A configured URL is not local and basic auth is off.</exception>
    public static void Apply(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var configured = ConfiguredUrls(builder.Configuration);
        var basicAuth = builder.Configuration.GetSection(StudioOptions.Section).Get<StudioOptions>()?.BasicAuth.IsEnabled ?? false;
        if (configured.Count == 0)
        {
            builder.WebHost.UseUrls(DefaultUrl);
        }
        else
        {
            EnsureAllowed(configured, basicAuth);
        }

        if (configured.All(IsLocal))
        {
            RestrictHostsToLoopback(builder);
        }
    }

    /// <summary>The host names Studio answers to while it listens on loopback only.</summary>
    public static readonly string[] LoopbackHosts = ["localhost", "127.0.0.1", "[::1]"];

    /// <summary>
    /// Listening on 127.0.0.1 alone does not keep other web pages out: a page whose own name resolves to 127.0.0.1
    /// (DNS rebinding) reaches Studio from the browser as a same-origin page and could read a form and post it. Such
    /// a request carries the page's name in its Host header, so only loopback names are accepted, unless
    /// <c>AllowedHosts</c> is configured to something narrower than <c>*</c>.
    /// </summary>
    private static void RestrictHostsToLoopback(WebApplicationBuilder builder)
    {
        var allowed = builder.Configuration["AllowedHosts"]?.Trim();
        if (string.IsNullOrEmpty(allowed) || allowed == "*")
        {
            builder.Services.Configure<HostFilteringOptions>(options => options.AllowedHosts = [.. LoopbackHosts]);
        }
    }

    /// <exception cref="InvalidOperationException">A URL is not local and <paramref name="basicAuth"/> is false.</exception>
    public static void EnsureAllowed(IEnumerable<string> urls, bool basicAuth)
    {
        ArgumentNullException.ThrowIfNull(urls);
        var remote = urls.Where(u => !IsLocal(u)).ToList();
        if (remote.Count > 0 && !basicAuth)
        {
            throw new InvalidOperationException(
                $"Studio listens on localhost only. To listen on {string.Join(", ", remote)}, configure Studio:BasicAuth:Username and Studio:BasicAuth:Password.");
        }
    }

    /// <summary>True for a URL whose host is a loopback address or <c>localhost</c>.</summary>
    public static bool IsLocal(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false; // "http://*:80", "http://+:80" bind every address
        }

        return uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));
    }

    private static List<string> ConfiguredUrls(IConfiguration configuration)
    {
        var urls = (configuration["urls"] ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        urls.AddRange(configuration.GetSection("Kestrel:Endpoints").GetChildren().Select(e => e["Url"]).OfType<string>());
        if (configuration["http_ports"] is { Length: > 0 } || configuration["https_ports"] is { Length: > 0 })
        {
            urls.Add("http://*"); // ports without a host bind every address
        }

        return urls;
    }
}

/// <summary>Optional HTTP basic authentication over every request (<see cref="StudioOptions.BasicAuth"/>).</summary>
public sealed class BasicAuthMiddleware(RequestDelegate next, IOptions<StudioOptions> options)
{
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var auth = options.Value.BasicAuth;
        if (!auth.IsEnabled)
        {
            return next(context);
        }

        if (TryRead(context.Request.Headers.Authorization.ToString(), out var user, out var password)
            && FixedTimeEquals(user, auth.Username!) && FixedTimeEquals(password, auth.Password!))
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, user)], "Basic"));
            return next(context);
        }

        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.Headers.WWWAuthenticate = "Basic realm=\"Catalog Engine Studio\", charset=\"UTF-8\"";
        return Task.CompletedTask;
    }

    private static bool TryRead(string header, out string user, out string password)
    {
        user = password = string.Empty;
        if (!header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header["Basic ".Length..].Trim()));
            var colon = decoded.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0)
            {
                return false;
            }

            (user, password) = (decoded[..colon], decoded[(colon + 1)..]);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool FixedTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));
}

/// <summary>Who is doing something, for the journal's actor.</summary>
public static class StudioActor
{
    public static string Of(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var user = context.User.Identity?.IsAuthenticated == true ? context.User.Identity.Name : Environment.UserName;
        return "studio:" + (string.IsNullOrWhiteSpace(user) ? "local" : user.Trim());
    }
}
