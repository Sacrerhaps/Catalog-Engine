using System.Globalization;
using CatalogEngine.Studio.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace CatalogEngine.Studio.Pages.Imports;

/// <summary>
/// The read summary: what the reader found in the file and every problem it reported. Errors other than duplicate
/// keys block the comparison, because a rejected row is missing from the read and would look like a removed product.
/// </summary>
public sealed class ReadModel(StudioStore store, ImportService imports, IStringLocalizer<SharedResource> t) : WorkspacePageModel(store, t)
{
    protected override string Section => "imports";

    public ImportRecord Import { get; private set; } = null!;

    public CatalogSnapshot Snapshot { get; private set; } = CatalogSnapshot.Empty;

    public StoredFile? Stored { get; private set; }

    public string? Error { get; private set; }

    public bool Blocked => Import.BlockingErrorCount > 0;

    public IActionResult OnGet(long wid, long iid)
    {
        if (!Load(wid, iid))
        {
            return NotFound();
        }

        return Page();
    }

    public IActionResult OnPostCompare(long wid, long iid)
    {
        if (!Load(wid, iid))
        {
            return NotFound();
        }

        try
        {
            imports.Compare(Workspace, Import);
            return Redirect(string.Create(CultureInfo.InvariantCulture, $"/w/{wid}/imports/{iid}/review"));
        }
        catch (CatalogEngineException ex)
        {
            Error = ex.Message;
            return Page();
        }
    }

    private bool Load(long wid, long iid)
    {
        if (!TryLoad(wid) || Store.FindImport(wid, iid) is not { } import)
        {
            return false;
        }

        Import = import;
        Snapshot = ImportService.Snapshot(import);
        Stored = Store.FindFile(wid, import.FileId);
        return true;
    }
}
