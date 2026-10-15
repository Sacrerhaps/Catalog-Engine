namespace CatalogEngine.Readers.Pdf;

/// <summary>Problem codes specific to PDF price lists, in addition to <see cref="ProblemCodes"/>.</summary>
public static class PdfProblemCodes
{
    /// <summary>
    /// One rebuilt line holds more than one row (typically two tables side by side whose baselines nearly match).
    /// An error for every code on the line; none of them is read, because their fields cannot be told apart.
    /// </summary>
    public const string MultipleRowsInLine = "multiple-rows-in-line";

    /// <summary>
    /// Two or more amounts printed without a gap read as one word ("1.250,001.300,00"). An error: the row's cells
    /// cannot be assigned to price points.
    /// </summary>
    public const string GluedPrices = "glued-prices";

    /// <summary>
    /// A line that starts with something shaped like a product code but does not match the row pattern (a caption,
    /// a row whose layout changed). A warning; add the line to <c>ignore</c> once it has been checked.
    /// </summary>
    public const string PossibleRow = "possible-row";
}
