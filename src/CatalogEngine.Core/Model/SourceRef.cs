namespace CatalogEngine;

/// <summary>
/// Provenance of a value: where in which source file it was read. Every catalog item carries one so a reviewer
/// can always answer "where did this price come from?" without re-reading the supplier file.
/// </summary>
/// <param name="File">Source file name (never a full local path, so snapshots can be shared).</param>
/// <param name="Page">1-based page number for paged sources (PDF).</param>
/// <param name="Row">1-based row (spreadsheet row, CSV record, or line on a PDF page).</param>
/// <param name="RawText">The raw text the value was parsed from, kept verbatim for audits.</param>
public sealed record SourceRef(string File, int? Page = null, int? Row = null, string? RawText = null)
{
    public override string ToString()
    {
        var location = File;
        if (Page is { } page)
        {
            location += $" p.{page}";
        }

        if (Row is { } row)
        {
            location += $" r.{row}";
        }

        return location;
    }
}
