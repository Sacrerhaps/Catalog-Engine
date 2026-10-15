namespace CatalogEngine.Readers.Tabular;

/// <summary>One cell as the binder sees it, whatever the file format.</summary>
/// <param name="Text">What the cell displays; used for codes, text fields and price text.</param>
/// <param name="Number">
/// The stored value of a numeric spreadsheet cell. Prices are read from it rather than from <paramref name="Text"/>,
/// so a number format such as "#,##0.00 ₺" never has to be parsed back.
/// </param>
/// <param name="IsError">The cell holds a spreadsheet error (#N/A, #REF!...); <paramref name="Text"/> names it.</param>
/// <param name="Format">
/// The number format of a numeric or date spreadsheet cell: it names the currency and the decimals the supplier saw,
/// and tells percentages and dates apart from amounts. Null for text.
/// </param>
internal readonly record struct TabularCell(string Text, decimal? Number = null, bool IsError = false, CellNumberFormat? Format = null)
{
    public static TabularCell Empty { get; } = new(string.Empty);

    public bool IsBlank => !IsError && Number is null && string.IsNullOrWhiteSpace(Text);
}

/// <summary>A data row: 1-based row number, cells by 0-based column, and the row's raw text for provenance.</summary>
internal sealed record TabularRow(int Number, IReadOnlyList<TabularCell> Cells, string RawText)
{
    public TabularCell this[int column] => column >= 0 && column < Cells.Count ? Cells[column] : TabularCell.Empty;
}
