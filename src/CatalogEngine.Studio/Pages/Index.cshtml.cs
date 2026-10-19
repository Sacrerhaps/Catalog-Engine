using System.ComponentModel.DataAnnotations;
using System.Globalization;
using CatalogEngine.Connectors.Rest;
using CatalogEngine.Studio.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace CatalogEngine.Studio.Pages;

/// <summary>The workspaces: one per store, plus the demo.</summary>
public sealed class IndexModel(StudioStore store, WorkspaceTargets targets, TimeProvider time, IStringLocalizer<SharedResource> t) : PageModel
{
    public IReadOnlyList<Workspace> Workspaces { get; private set; } = [];

    [BindProperty]
    public NewWorkspace Input { get; set; } = new();

    public string? Error { get; private set; }

    public void OnGet() => Workspaces = store.ListWorkspaces();

    public IActionResult OnPostCreate(IFormFile? seed)
    {
        Workspaces = store.ListWorkspaces();
        var name = Input.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 100)
        {
            Error = t["Give the workspace a name."];
            return Page();
        }

        if (!Enum.IsDefined(Input.Kind))
        {
            Error = t["Choose how Studio reaches the store."];
            return Page();
        }

        if (!WorkspaceForm.TryParseThreshold(Input.PriceJump, out var threshold))
        {
            Error = t["The price jump threshold must be a number of percent, 0 or more."];
            return Page();
        }

        CatalogSnapshot? seedSnapshot = null;
        if (Input.Kind == WorkspaceKind.TargetApi)
        {
            if (!WorkspaceForm.IsUsableUrl(Input.ApiUrl))
            {
                Error = t["The Target API base URL must be an absolute HTTPS URL (plain HTTP only on localhost)."];
                return Page();
            }

            if (string.IsNullOrWhiteSpace(Input.ApiKey))
            {
                Error = t["Enter the API key the store issued."];
                return Page();
            }
        }
        else if (seed is { Length: > 0 })
        {
            try
            {
                using var reader = new StreamReader(seed.OpenReadStream());
                seedSnapshot = CatalogJson.Deserialize<CatalogSnapshot>(reader.ReadToEnd(), seed.FileName);
            }
            catch (CatalogEngineException ex)
            {
                Error = t["The starting catalog cannot be read: {0}", ex.Message];
                return Page();
            }
        }

        var key = Input.Kind == WorkspaceKind.TargetApi ? Input.ApiKey!.Trim() : null;
        var id = store.AddWorkspace(new Workspace
        {
            Id = 0,
            Name = name,
            Kind = Input.Kind,
            ApiUrl = Input.Kind == WorkspaceKind.TargetApi ? Input.ApiUrl!.Trim() : null,
            ProtectedApiKey = key is null ? null : targets.Protect(key),
            ApiKeyHint = key is null ? null : WorkspaceForm.Hint(key),
            PriceJumpPercent = threshold,
            CreatedUtc = time.GetUtcNow(),
        });

        if (Input.Kind == WorkspaceKind.JsonFile)
        {
            try
            {
                targets.SetAsideLeftovers(id);
                targets.OpenJsonFile(id, seedSnapshot);
            }
            catch (CatalogEngineException ex)
            {
                store.DeleteWorkspace(id);
                targets.DeleteFiles(id);
                Error = t["The starting catalog cannot be used: {0}", ex.Message];
                return Page();
            }
        }

        TempData["Message"] = t["Workspace '{0}' created.", name].Value;
        return Redirect("/w/" + id.ToString(CultureInfo.InvariantCulture));
    }

    public sealed class NewWorkspace
    {
        [StringLength(100)]
        public string? Name { get; set; }

        public WorkspaceKind Kind { get; set; } = WorkspaceKind.TargetApi;

        public string? ApiUrl { get; set; }

        public string? ApiKey { get; set; }

        public string? PriceJump { get; set; } = "15";
    }
}

/// <summary>Rules shared by the workspace forms.</summary>
public static class WorkspaceForm
{
    public static bool IsUsableUrl(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && RestTargetOptions.IsAllowedBase(uri) && string.IsNullOrEmpty(uri.Query);

    public static bool TryParseThreshold(string? text, out decimal threshold)
    {
        threshold = 15m;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var normalized = text.Trim().Replace(',', '.');
        return decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out threshold) && threshold >= 0 && threshold <= 10000;
    }

    public static string Hint(string key) => key.Length <= 4 ? "…" : "…" + key[^4..];
}
