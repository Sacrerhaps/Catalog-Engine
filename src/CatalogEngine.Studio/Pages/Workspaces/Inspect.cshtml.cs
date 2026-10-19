using System.Globalization;
using CatalogEngine.Profiles;
using CatalogEngine.Readers.Pdf;
using CatalogEngine.Reading;
using CatalogEngine.Studio.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace CatalogEngine.Studio.Pages.Workspaces;

/// <summary>
/// The inspect-pdf view of one page: the page itself with every rebuilt line boxed and labelled with what the profile
/// makes of it, and the lines with their positions, fields and problems.
/// </summary>
public sealed class InspectModel(StudioStore store, TimeProvider time, IStringLocalizer<SharedResource> t) : WorkspacePageModel(store, t)
{
    protected override string Section => "profiles";

    public StoredProfile Profile { get; private set; } = null!;

    public IReadOnlyList<StoredFile> Files { get; private set; } = [];

    public StoredFile? Selected { get; private set; }

    public PdfInspectedPage? Inspected { get; private set; }

    public string? Error { get; private set; }

    public IActionResult OnGet(long wid, long pid, long? file, int pg = 1)
    {
        if (!TryLoad(wid) || Store.FindProfile(wid, pid) is not { } profile)
        {
            return NotFound();
        }

        Profile = profile;
        Files = Store.ListFiles(wid).Where(f => f.IsPdf).ToList();
        if (profile.Kind != "pdf")
        {
            Error = T["Inspection is for PDF profiles."];
            return Page();
        }

        Selected = file is { } id ? Files.FirstOrDefault(f => f.Id == id) : null;
        if (Selected is null)
        {
            return Page();
        }

        try
        {
            var pdf = (PdfProfile)ProfileLoader.Parse(profile.Json, profile.Name);
            var content = Store.ReadFileContent(wid, Selected.Id) ?? [];
            Inspected = PdfInspector.InspectPage(SourceDocument.FromBytes(content, Selected.Name), pg, new PdfInspectOptions { Profile = pdf });
        }
        catch (CatalogEngineException ex)
        {
            Error = ex.Message;
        }

        return Page();
    }

    public IActionResult OnPostUpload(long wid, long pid, IFormFile? upload)
    {
        if (!TryLoad(wid) || Store.FindProfile(wid, pid) is null)
        {
            return NotFound();
        }

        if (upload is not { Length: > 0 } || !upload.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            FlashError(T["Choose a PDF file."]);
            return Redirect(string.Create(CultureInfo.InvariantCulture, $"/w/{wid}/profiles/{pid}/inspect"));
        }

        using var buffer = new MemoryStream();
        upload.CopyTo(buffer);
        var stored = Store.SaveFile(wid, Path.GetFileName(upload.FileName), buffer.ToArray(), time.GetUtcNow());
        return Redirect(string.Create(CultureInfo.InvariantCulture, $"/w/{wid}/profiles/{pid}/inspect?file={stored.Id}&pg=1"));
    }

    /// <summary>The CSS class of a line label, so the boxes can be told apart.</summary>
    public static string LabelClass(string? label) => "line-" + (label ?? "none");

    public static string Svg(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
