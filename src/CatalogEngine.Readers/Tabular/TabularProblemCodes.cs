namespace CatalogEngine.Readers.Tabular;

/// <summary>Problem codes specific to spreadsheets and delimited text, in addition to <see cref="ProblemCodes"/>.</summary>
public static class TabularProblemCodes
{
    /// <summary>A mapped text cell holds a spreadsheet error such as #N/A; the field is left empty.</summary>
    public const string CellError = "cell-error";

    /// <summary>Formula cells had no saved result, so the reader calculated them (results may differ from Excel's).</summary>
    public const string FormulaCalculated = "formula-calculated";

    /// <summary>A CSV file was neither marked nor valid as UTF-8 and was decoded with the fallback code page.</summary>
    public const string EncodingFallback = "encoding-fallback";

    /// <summary>
    /// A CSV field broke the quoting rules: a warning for a stray quote, an error for a quote that is never closed
    /// (the following lines were swallowed into one field).
    /// </summary>
    public const string MalformedField = "malformed-field";

    /// <summary>
    /// A CSV row has more fields than the header (a delimiter inside an unquoted value) or fewer (a missing field).
    /// Either way the columns after the fault are shifted, so the row is not read.
    /// </summary>
    public const string FieldCount = "field-count";

    /// <summary>
    /// Price cells stored more decimals than their number format shows (or, in General format, than the currency
    /// has) and were read as rounded. Info when only sub-cent noise was dropped, a warning when the format hid cents.
    /// </summary>
    public const string PriceRounded = "price-rounded";

    /// <summary>
    /// Price cells use a built-in currency format, whose symbol depends on the computer that opens the file, so the
    /// currency could not be checked against the profile.
    /// </summary>
    public const string CurrencyUnchecked = "currency-unchecked";
}
