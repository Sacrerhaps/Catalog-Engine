using System.Globalization;
using CatalogEngine.Diff;
using CatalogEngine.Profiles;
using CatalogEngine.Readers.Pdf;
using CatalogEngine.Reading;
using CatalogEngine.Studio.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace CatalogEngine.Studio.Pages.Imports;

/// <summary>
/// Where a value came from: the PDF page rendered with the row's bounding box highlighted, or the spreadsheet row's raw
/// text. The row is found again with the profile the file was read with, so the box is the line the reader used.
/// </summary>
public sealed class SourceModel(StudioStore store, IStringLocalizer<SharedResource> t) : WorkspacePageModel(store, t)
{
    protected override string Section => "imports";

    public ImportRecord Import { get; private set; } = null!;

    public StoredFile? Stored { get; private set; }

    public Change? Change { get; private set; }

    public SourceRef? Ref { get; private set; }

    public PdfInspectedPage? Inspected { get; private set; }

    public PdfInspectedLine? Line { get; private set; }

    public string? Error { get; private set; }

    public IActionResult OnGet(long wid, long iid, string? change, int? pg, int? row)
    {
        if (!TryLoad(wid) || Store.FindImport(wid, iid) is not { } import)
        {
            return NotFound();
        }

        Import = import;
        Stored = Store.FindFile(wid, import.FileId);
        if (change is not null)
        {
            Change = ImportService.Changes(import)?.Find(change);
            if (Change is null)
            {
                return NotFound();
            }

            Ref = Change.Kind == ChangeKind.Added ? Change.Item?.Source ?? Change.Source : Change.Source;
        }
        else if (pg is not null || row is not null)
        {
            Ref = new SourceRef(import.FileName, pg, row);
        }

        if (Ref is null || !string.Equals(Ref.File, import.FileName, StringComparison.Ordinal))
        {
            Error = T["This value does not come from the imported file (it is the store's own value), so there is no row to show."];
            return Page();
        }

        if (Stored is { IsPdf: true } && Ref is { Page: { } pageNumber, Row: { } rowNumber })
        {
            try
            {
                var profile = ProfileLoader.Parse(import.ProfileJson, import.ProfileName) as PdfProfile;
                var content = Store.ReadFileContent(wid, Stored.Id) ?? [];
                Inspected = PdfInspector.InspectPage(SourceDocument.FromBytes(content, Stored.Name), pageNumber, new PdfInspectOptions { Profile = profile });
                Line = Inspected.FindRow(rowNumber);
                if (Line is null)
                {
                    Error = T["Row {0} was not found on page {1}.", rowNumber, pageNumber];
                }
            }
            catch (CatalogEngineException ex)
            {
                Error = ex.Message;
            }
        }

        return Page();
    }

    public static string Svg(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Code, name and series first, then prices, then everything else, the way a person checks a row.</summary>
    public static int FieldOrder(string field) => field switch
    {
        ItemField.Code => 0,
        ItemField.Name => 1,
        ItemField.Series => 2,
        _ when ItemField.IsPrice(field, out _) => 3,
        ItemField.Currency => 4,
        _ => 5,
    };
}
