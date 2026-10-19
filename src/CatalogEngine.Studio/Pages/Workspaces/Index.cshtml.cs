using System.Globalization;
using CatalogEngine.Studio.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace CatalogEngine.Studio.Pages.Workspaces;

/// <summary>A workspace's imports, and the form that starts one: upload a price list and pick its profile.</summary>
public sealed class IndexModel(StudioStore store, ImportService imports, IStringLocalizer<SharedResource> t) : WorkspacePageModel(store, t)
{
    protected override string Section => "imports";

    public IReadOnlyList<ImportRecord> Imports { get; private set; } = [];

    public IReadOnlyList<StoredProfile> Profiles { get; private set; } = [];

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

    public IActionResult OnPostUpload(long wid, long profileId, IFormFile? file)
    {
        if (!TryLoad(wid))
        {
            return NotFound();
        }

        if (file is null || file.Length == 0)
        {
            return Fail(T["Choose a price list file."]);
        }

        using var buffer = new MemoryStream();
        file.CopyTo(buffer);
        return Read(profileId, file.FileName, buffer.ToArray());
    }

    public IActionResult OnPostSample(long wid, string sample)
    {
        if (!TryLoad(wid))
        {
            return NotFound();
        }

        if (!BundledSamples.PriceLists.Any(p => p.File == sample))
        {
            return NotFound();
        }

        var profileJson = BundledSamples.ReadText("profiles/" + BundledSamples.ProfileFor(sample));
        var profileName = CatalogEngine.Profiles.ProfileLoader.Parse(profileJson).Name;
        var profile = Store.ListProfiles(wid).FirstOrDefault(p => p.Name == profileName);
        if (profile is null)
        {
            return Fail(T["This workspace has no profile named '{0}'.", profileName]);
        }

        return Read(profile.Id, sample, BundledSamples.Read(sample));
    }

    private IActionResult Read(long profileId, string fileName, byte[] content)
    {
        var profile = Store.FindProfile(Workspace.Id, profileId);
        if (profile is null)
        {
            return Fail(T["Choose a profile."]);
        }

        ImportRecord import;
        try
        {
            import = imports.Read(Workspace, profile, fileName, content, Actor);
        }
        catch (CatalogEngineException ex)
        {
            return Fail(T["The file cannot be read: {0}", ex.Message]);
        }

        // One step for the person: a clean read goes straight on to the comparison. A read with errors stops on its
        // summary, which says what could not be read.
        var importUrl = string.Create(CultureInfo.InvariantCulture, $"/w/{Workspace.Id}/imports/{import.Id}");
        if (import.BlockingErrorCount > 0)
        {
            return Redirect(importUrl);
        }

        try
        {
            imports.Compare(Workspace, import);
            return Redirect(importUrl + "/review");
        }
        catch (CatalogEngineException ex)
        {
            FlashError(T["The price list was read but not compared with the store: {0}", ex.Message]);
            return Redirect(importUrl);
        }
    }

    private IActionResult Fail(string error)
    {
        Error = error;
        Fill();
        return Page();
    }

    private void Fill()
    {
        Imports = Store.ListImports(Workspace.Id);
        Profiles = Store.ListProfiles(Workspace.Id);
    }
}
