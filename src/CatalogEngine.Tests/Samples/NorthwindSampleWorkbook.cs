using CatalogEngine.Tests.Readers.Tabular;
using ClosedXML.Excel;

namespace CatalogEngine.Tests.Samples;

/// <summary>
/// Builds <c>samples/northwind-2026.xlsx</c>: the fictional Northwind Seating 2026 price list laid out the way
/// supplier workbooks usually are (title rows, a two-row header with merged cells, series merged over their rows,
/// a formula price and a footnote).
/// </summary>
internal static class NorthwindSampleWorkbook
{
    public static byte[] Build() => TabularTestKit.WorkbookBytes(workbook =>
    {
        workbook.Properties.Author = "Northwind Seating (fictional)";
        workbook.Properties.Title = "Northwind Seating price list 2026";

        var sheet = workbook.AddWorksheet("Price List");
        sheet.Cell("A1").Value = "Northwind Seating";
        sheet.Cell("A2").Value = "Price list 2026, valid from 1 January 2026. Prices in USD.";
        sheet.Range("A1:H1").Merge();
        sheet.Range("A2:H2").Merge();

        TabularTestKit.Fill(
            sheet,
            3,
            ["PRODUCT CODE", "SERIES", "DESCRIPTION", "TYPE", "COLOR", "PRICE (USD)"],
            [null, null, null, null, null, "LIST", "FABRIC", "LEATHER"]);
        foreach (var column in "ABCDE")
        {
            sheet.Range($"{column}3:{column}4").Merge();
        }

        sheet.Range("F3:H3").Merge();

        TabularTestKit.Fill(
            sheet,
            5,
            ["NW-01", "Aria", "Aria Task Chair", "Task chair", "Black", 325],
            ["NW-02", null, "Aria Task Chair High Back", "Task chair", "Black", "=F5+30"],
            ["NW-10", "Bora", "Bora Lounge Chair", "Lounge", null, null, 860, 1390],
            ["NW-11", null, "Bora Lounge Sofa 2-Seat", "Lounge", null, null, 1450],
            ["NW-30", "Dune", "Dune Bar Stool", "Stool", null, 0],
            ["NW-40", "Eon", "Eon Bench 3-Seat", "Bench", "Oak", 640],
            ["NW-50", "Fjord", "Fjord Side Table", "Table", null, 180],
            ["NW 50", null, "Fjord Side Table Large", "Table", null, 230],
            [],
            ["* Prices exclude VAT and delivery."]);
        sheet.Range("B5:B6").Merge();
        sheet.Range("B7:B8").Merge();
        sheet.Range("B11:B12").Merge();
        sheet.Range("A14:H14").Merge();

        sheet.Range("A3:H4").Style.Font.Bold = true;
        sheet.Range("F5:H12").Style.NumberFormat.Format = "#,##0";
        sheet.Column("C").Width = 30;
    });
}
