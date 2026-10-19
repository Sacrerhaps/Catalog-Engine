using System.Globalization;
using CatalogEngine.Profiles;
using CatalogEngine.Studio.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace CatalogEngine.Studio.Pages.Workspaces;

/// <summary>A workspace's supplier profiles: upload (validated by the engine's loader), view, delete.</summary>
public sealed class ProfilesModel(StudioStore store, TimeProvider time, IStringLocalizer<SharedResource> t) : WorkspacePageModel(store, t)
{
    protected override string Section => "profiles";

    public IReadOnlyList<StoredProfile> Profiles { get; private set; } = [];

    public StoredProfile? Shown { get; private set; }

    public IReadOnlyList<string> Errors { get; private set; } = [];

    [BindProperty]
    public string? Json { get; set; }

    public IActionResult OnGet(long wid, long? show)
    {
        if (!TryLoad(wid))
        {
            return NotFound();
        }

        Fill(show);
        return Page();
    }

    public IActionResult OnPostUpload(long wid, IFormFile? file)
    {
        if (!TryLoad(wid))
        {
            return NotFound();
        }

        var json = Json;
        var origin = "profile";
        if (file is { Length: > 0 })
        {
            using var reader = new StreamReader(file.OpenReadStream());
            json = reader.ReadToEnd();
            origin = Path.GetFileName(file.FileName);
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            Errors = [T["Choose a profile file or paste its JSON."]];
            Fill(null);
            return Page();
        }

        CatalogProfile profile;
        try
        {
            profile = ProfileLoader.Parse(json, origin);
        }
        catch (ProfileException ex)
        {
            Errors = ex.Errors.Count > 0 ? ex.Errors : [ex.Message];
            Json = json;
            Fill(null);
            return Page();
        }
        catch (CatalogEngineException ex)
        {
            Errors = [ex.Message];
            Json = json;
            Fill(null);
            return Page();
        }

        var id = Store.SaveProfile(wid, profile.Name, profile.Kind, profile.Description, json, time.GetUtcNow());
        Flash(T["Profile '{0}' saved.", profile.Name]);
        return Redirect(string.Create(CultureInfo.InvariantCulture, $"/w/{wid}/profiles?show={id}"));
    }

    public IActionResult OnPostDelete(long wid, long profileId)
    {
        if (!TryLoad(wid))
        {
            return NotFound();
        }

        if (Store.FindProfile(wid, profileId) is { } profile)
        {
            Store.DeleteProfile(wid, profileId);
            Flash(T["Profile '{0}' deleted. Imports keep the copy they were read with.", profile.Name]);
        }

        return Redirect(string.Create(CultureInfo.InvariantCulture, $"/w/{wid}/profiles"));
    }

    private void Fill(long? show)
    {
        Profiles = Store.ListProfiles(Workspace.Id);
        Shown = show is { } id ? Profiles.FirstOrDefault(p => p.Id == id) : null;
    }
}
