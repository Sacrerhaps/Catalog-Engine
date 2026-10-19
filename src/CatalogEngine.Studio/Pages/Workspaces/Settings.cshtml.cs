using System.Globalization;
using CatalogEngine.Connectors.Rest;
using CatalogEngine.Studio.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace CatalogEngine.Studio.Pages.Workspaces;

/// <summary>A workspace's name, connection and review threshold; the connection test; deletion.</summary>
public sealed class SettingsModel(StudioStore store, WorkspaceTargets targets, IStringLocalizer<SharedResource> t) : WorkspacePageModel(store, t)
{
    protected override string Section => "settings";

    [BindProperty]
    public string? Name { get; set; }

    [BindProperty]
    public string? ApiUrl { get; set; }

    [BindProperty]
    public string? ApiKey { get; set; }

    [BindProperty]
    public string? PriceJump { get; set; }

    public TargetConnectionCheck? Check { get; private set; }

    public string? Error { get; private set; }

    public IActionResult OnGet(long wid)
    {
        if (!TryLoad(wid))
        {
            return NotFound();
        }

        Fill();
        return Page();
    }

    public IActionResult OnPostSave(long wid)
    {
        if (!TryLoad(wid))
        {
            return NotFound();
        }

        var name = Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 100)
        {
            return Fail(T["Give the workspace a name."]);
        }

        if (!WorkspaceForm.TryParseThreshold(PriceJump, out var threshold))
        {
            return Fail(T["The price jump threshold must be a number of percent, 0 or more."]);
        }

        var updated = Workspace with { Name = name, PriceJumpPercent = threshold };
        if (Workspace.Kind == WorkspaceKind.TargetApi)
        {
            if (!WorkspaceForm.IsUsableUrl(ApiUrl))
            {
                return Fail(T["The Target API base URL must be an absolute HTTPS URL (plain HTTP only on localhost)."]);
            }

            var url = ApiUrl!.Trim();
            if (!SameStore(Workspace.ApiUrl, url))
            {
                // The key belongs to the old store and the journal to its catalog: neither may follow a new address,
                // or a test would send the key there and a rollback would write an old store's values into it.
                if (Store.LoadJournal(Workspace.Id).Count > 0)
                {
                    return Fail(T["This workspace has a history with the store at {0}, so its address cannot change. Create a new workspace for another store.", Workspace.ApiUrl ?? string.Empty]);
                }

                if (string.IsNullOrWhiteSpace(ApiKey))
                {
                    return Fail(T["Enter the store's API key again when its address changes."]);
                }
            }

            updated = updated with { ApiUrl = url };
            if (!string.IsNullOrWhiteSpace(ApiKey))
            {
                var key = ApiKey.Trim();
                updated = updated with { ProtectedApiKey = targets.Protect(key), ApiKeyHint = WorkspaceForm.Hint(key) };
            }
        }

        Store.UpdateWorkspace(updated);
        Flash(T["Settings saved."]);
        return Redirect(string.Create(CultureInfo.InvariantCulture, $"/w/{wid}/settings"));
    }

    public IActionResult OnPostTest(long wid)
    {
        if (!TryLoad(wid))
        {
            return NotFound();
        }

        Check = targets.Check(Workspace);
        Fill();
        return Page();
    }

    public IActionResult OnPostDelete(long wid, string? confirm)
    {
        if (!TryLoad(wid))
        {
            return NotFound();
        }

        if (!string.Equals(confirm?.Trim(), Workspace.Name, StringComparison.Ordinal))
        {
            return Fail(T["Type the workspace's name to delete it."]);
        }

        Store.DeleteWorkspace(wid);
        targets.DeleteFiles(wid);
        Flash(T["Workspace '{0}' deleted. The store itself was not changed.", Workspace.Name]);
        return Redirect("/");
    }

    /// <summary>The same store address, ignoring a trailing slash and the case of scheme and host.</summary>
    private static bool SameStore(string? current, string next) =>
        Uri.TryCreate(current?.TrimEnd('/'), UriKind.Absolute, out var a)
        && Uri.TryCreate(next.TrimEnd('/'), UriKind.Absolute, out var b)
        && Uri.Compare(a, b, UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.Unescaped, StringComparison.Ordinal) == 0;

    private IActionResult Fail(string error)
    {
        Error = error;
        Fill();
        return Page();
    }

    private void Fill()
    {
        Name ??= Workspace.Name;
        ApiUrl ??= Workspace.ApiUrl;
        PriceJump ??= Workspace.PriceJumpPercent.ToString("0.##", CultureInfo.CurrentCulture);
        ApiKey = null;
    }
}
