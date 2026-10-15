namespace CatalogEngine.Readers.Tabular;

/// <summary>Header comparison and column naming shared by the spreadsheet and CSV readers.</summary>
internal static class HeaderText
{
    /// <summary>
    /// The form in which a header is compared with a profile's column names. It reuses the key folding rules, so
    /// "ÜRÜN KODU", "Ürün  Kodu" and "urun\nkodu" all match a profile that says "URUN KODU": suppliers retype
    /// headers between editions, and a Turkish machine upper-cases "i" differently from every other machine.
    /// </summary>
    public static string Normalize(string? header) =>
        CatalogKey.TryNormalize(header, out var key) ? key : string.Empty;

    /// <summary>Spreadsheet column name for a 0-based column index (0 → "A", 26 → "AA").</summary>
    public static string ColumnName(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        var name = string.Empty;
        for (var n = index + 1; n > 0; n = (n - 1) / 26)
        {
            name = (char)('A' + ((n - 1) % 26)) + name;
        }

        return name;
    }
}
