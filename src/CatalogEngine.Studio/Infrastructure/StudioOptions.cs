using Microsoft.Extensions.Options;

namespace CatalogEngine.Studio.Infrastructure;

/// <summary>The <c>Studio</c> configuration section.</summary>
public sealed class StudioOptions
{
    public const string Section = "Studio";

    /// <summary>Where Studio keeps its database, JSON file targets, rendered pages and keys. Default: the user's local app data folder.</summary>
    public string? DataDirectory { get; set; }

    /// <summary>Create the "Northwind demo" workspace on first start. Default true.</summary>
    public bool SeedDemo { get; set; } = true;

    /// <summary>Largest upload (price list, profile, snapshot) in megabytes. Default 64.</summary>
    public int MaxUploadMegabytes { get; set; } = 64;

    /// <summary>Resolution of rendered PDF pages. Default 110 dpi.</summary>
    public int PreviewDpi { get; set; } = 110;

    /// <summary>Optional HTTP basic authentication; required before Studio listens on anything but localhost.</summary>
    public BasicAuthOptions BasicAuth { get; set; } = new();
}

public sealed class BasicAuthOptions
{
    public string? Username { get; set; }

    public string? Password { get; set; }

    public bool IsEnabled => !string.IsNullOrEmpty(Username) && !string.IsNullOrEmpty(Password);
}

/// <summary>Studio's folders, resolved once from <see cref="StudioOptions.DataDirectory"/>.</summary>
public sealed class StudioPaths
{
    public StudioPaths(IOptions<StudioOptions> options, IHostEnvironment environment)
    {
        var configured = options.Value.DataDirectory;
        DataDirectory = Path.GetFullPath(string.IsNullOrWhiteSpace(configured) ? DefaultDataDirectory(environment) : configured, environment.ContentRootPath);
        Directory.CreateDirectory(DataDirectory);
    }

    public string DataDirectory { get; }

    public string DatabasePath => Path.Combine(DataDirectory, "studio.db");

    public string KeysDirectory => Path.Combine(DataDirectory, "keys");

    public string CacheDirectory => Path.Combine(DataDirectory, "cache");

    /// <summary>The folder of a workspace's JSON file target.</summary>
    public string TargetDirectory(long workspaceId) =>
        Path.Combine(DataDirectory, "targets", "workspace-" + workspaceId.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static string DefaultDataDirectory(IHostEnvironment environment)
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrEmpty(appData)
            ? Path.Combine(environment.ContentRootPath, "App_Data")
            : Path.Combine(appData, "CatalogEngine.Studio");
    }
}
