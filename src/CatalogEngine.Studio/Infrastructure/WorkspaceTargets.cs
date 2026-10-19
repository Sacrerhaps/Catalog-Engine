using CatalogEngine.Connectors.Rest;
using CatalogEngine.Targets;
using Microsoft.AspNetCore.DataProtection;

namespace CatalogEngine.Studio.Infrastructure;

/// <summary>Opens the <see cref="ITarget"/> of a workspace: a JSON file target, or a store over the Catalog Target API.</summary>
public sealed class WorkspaceTargets
{
    /// <summary>The named <see cref="HttpClient"/> used for every Target API store (tests swap its handler).</summary>
    public const string HttpClientName = "catalog-target-api";

    private readonly StudioStore _store;
    private readonly StudioPaths _paths;
    private readonly IHttpClientFactory _http;
    private readonly IDataProtector _keys;

    public WorkspaceTargets(StudioStore store, StudioPaths paths, IHttpClientFactory http, IDataProtectionProvider protection)
    {
        _store = store;
        _paths = paths;
        _http = http;
        _keys = protection.CreateProtector("CatalogEngine.Studio.ApiKey.v1");
    }

    /// <exception cref="CatalogEngineException">The workspace's connection settings cannot be used.</exception>
    public ITarget Open(Workspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        return workspace.Kind switch
        {
            WorkspaceKind.JsonFile => OpenJsonFile(workspace.Id),
            WorkspaceKind.TargetApi => OpenApi(workspace),
            _ => throw new CatalogEngineException($"Unknown workspace kind '{workspace.Kind}'."),
        };
    }

    /// <summary>Tests the workspace's connection without changing anything.</summary>
    public TargetConnectionCheck Check(Workspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        try
        {
            if (Open(workspace) is RestTarget rest)
            {
                return rest.CheckConnection();
            }

            var snapshot = OpenJsonFile(workspace.Id).GetSnapshot();
            return new TargetConnectionCheck(true, "JSON file target", ItemCount: snapshot.Items.Count, ActiveCount: snapshot.Items.Count);
        }
        catch (CatalogEngineException ex)
        {
            return new TargetConnectionCheck(false, ex.Message);
        }
    }

    /// <summary>The JSON file target of a workspace, created (empty, or from <paramref name="seed"/>) the first time.</summary>
    public JsonFileTarget OpenJsonFile(long workspaceId, CatalogSnapshot? seed = null)
    {
        var directory = _paths.TargetDirectory(workspaceId);
        var target = new JsonFileTarget(directory);
        return target.IsInitialized ? target : JsonFileTarget.Initialize(directory, seed);
    }

    /// <summary>Removes a deleted workspace's JSON file target (its catalog and journal) from the data folder.</summary>
    public void DeleteFiles(long workspaceId)
    {
        var directory = _paths.TargetDirectory(workspaceId);
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// A new workspace never takes over a catalog left in its folder (a data folder whose database was reset hands
    /// out the same ids again): such files are moved aside, not deleted.
    /// </summary>
    public void SetAsideLeftovers(long workspaceId)
    {
        var directory = _paths.TargetDirectory(workspaceId);
        if (Directory.Exists(directory))
        {
            Directory.Move(directory, directory + "-left-" + Guid.NewGuid().ToString("N"));
        }
    }

    public string Protect(string apiKey) => _keys.Protect(apiKey);

    private RestTarget OpenApi(Workspace workspace)
    {
        if (!Uri.TryCreate(workspace.ApiUrl, UriKind.Absolute, out var baseUri) || !RestTargetOptions.IsAllowedBase(baseUri))
        {
            throw new CatalogEngineException($"'{workspace.ApiUrl}' is not a usable Target API base URL (HTTPS, or HTTP on localhost).");
        }

        string apiKey;
        try
        {
            apiKey = _keys.Unprotect(workspace.ProtectedApiKey ?? string.Empty);
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            throw new CatalogEngineException("The stored API key cannot be read (the data protection keys changed); enter it again in the settings.", ex);
        }

        var options = new RestTargetOptions { BaseUri = baseUri, ApiKey = apiKey };
        return new RestTarget(_http.CreateClient(HttpClientName), options, new SqliteTargetJournal(_store, workspace.Id));
    }
}

/// <summary>The engine journal of an API workspace, kept in Studio's database.</summary>
public sealed class SqliteTargetJournal(StudioStore store, long workspaceId) : ITargetJournal
{
    public IReadOnlyList<JournalEntry> Load() => store.LoadJournal(workspaceId);

    public void Append(JournalEntry entry) => store.AppendJournal(workspaceId, entry);
}
