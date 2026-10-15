using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using CatalogEngine.Profiles;
using CatalogEngine.Readers.Tabular;
using CatalogEngine.Reading;
using CatalogEngine.Tests.Support;
using ClosedXML.Excel;

namespace CatalogEngine.Tests.Readers.Tabular;

/// <summary>Builds synthetic workbooks, CSV files and profiles for the tabular reader tests.</summary>
internal static class TabularTestKit
{
    public const string Columns = """
        { "code": "PRODUCT CODE", "series": "SERIES", "name": "DESCRIPTION", "type": "TYPE",
          "prices": { "List": "PRICE (USD)" }, "attributes": { "Color": "COLOR" } }
        """;

    public static readonly string[] Header = ["PRODUCT CODE", "SERIES", "DESCRIPTION", "TYPE", "COLOR", "PRICE (USD)"];

    /// <summary>A tabular profile; <paramref name="settings"/> is extra JSON members such as <c>"headerRow": 3,</c>.</summary>
    public static TabularProfile Profile(string settings = "", string columns = Columns, string currency = "USD") =>
        (TabularProfile)ProfileLoader.Parse($$"""
            { "kind": "tabular", "name": "northwind-test", "currency": "{{currency}}", {{settings}}
              "columns": {{columns}} }
            """);

    /// <summary>
    /// Saves a workbook the way Excel does: formulas are calculated and their results stored next to them, unless
    /// <paramref name="storeFormulaResults"/> is false (as with tools that write formulas only).
    /// </summary>
    public static SourceDocument Workbook(Action<XLWorkbook> build, bool storeFormulaResults = true, string fileName = "northwind.xlsx") =>
        SourceDocument.FromBytes(WorkbookBytes(build, storeFormulaResults), fileName);

    public static byte[] WorkbookBytes(Action<XLWorkbook> build, bool storeFormulaResults = true)
    {
        using var workbook = new XLWorkbook();
        build(workbook);
        using var stream = new MemoryStream();
        workbook.SaveAs(stream, new SaveOptions { EvaluateFormulasBeforeSaving = storeFormulaResults });
        return stream.ToArray();
    }

    /// <summary>A one-sheet workbook with <paramref name="rows"/> written from A1; null leaves a cell empty.</summary>
    public static SourceDocument Sheet(params object?[][] rows) => Workbook(w => Fill(w.AddWorksheet("Price List"), 1, rows));

    public static void Fill(IXLWorksheet sheet, int firstRow, params object?[][] rows)
    {
        for (var r = 0; r < rows.Length; r++)
        {
            for (var c = 0; c < rows[r].Length; c++)
            {
                var cell = sheet.Cell(firstRow + r, c + 1);
                switch (rows[r][c])
                {
                    case null:
                        break;
                    case string text when text.StartsWith('='):
                        cell.FormulaA1 = text[1..];
                        break;
                    case string text:
                        cell.Value = text;
                        break;
                    case int number:
                        cell.Value = number;
                        break;
                    case double number:
                        cell.Value = number;
                        break;
                    case decimal number:
                        cell.Value = number;
                        break;
                    case DateTime date:
                        cell.Value = date;
                        break;
                    default:
                        throw new ArgumentException($"Unsupported test cell value {rows[r][c]}.");
                }
            }
        }
    }

    /// <summary>
    /// Replaces the result Excel stored for a formula cell, leaving the formula alone. Proves the reader uses the
    /// stored result (what the supplier saw) instead of recalculating.
    /// </summary>
    public static byte[] ReplaceStoredResult(byte[] xlsx, string cell, string storedValue)
    {
        using var buffer = new MemoryStream();
        buffer.Write(xlsx);
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = zip.GetEntry("xl/worksheets/sheet1.xml") ?? throw new InvalidOperationException("sheet1.xml not found");
            string xml;
            using (var reader = new StreamReader(entry.Open()))
            {
                xml = reader.ReadToEnd();
            }

            var pattern = new Regex($"""(<(?:x:)?c r="{cell}"[^>]*>.*?<(?:x:)?v>)[^<]*(</(?:x:)?v>)""", RegexOptions.Singleline);
            Assert.Matches(pattern, xml);
            xml = pattern.Replace(xml, $"${{1}}{storedValue}${{2}}", 1);

            entry.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("xl/worksheets/sheet1.xml").Open(), new UTF8Encoding(false));
            writer.Write(xml);
        }

        return buffer.ToArray();
    }

    public static SourceDocument Csv(string text, string fileName = "northwind.csv", Encoding? encoding = null, bool bom = false)
    {
        encoding ??= new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var body = encoding.GetBytes(text);
        var bytes = bom ? [.. encoding.GetPreamble(), .. body] : body;
        return SourceDocument.FromBytes(bytes, fileName);
    }

    public static ReadResult ReadExcel(SourceDocument document, TabularProfile? profile = null) =>
        new ExcelReader(new ManualTime()).Read(document, profile ?? Profile());

    public static ReadResult ReadCsv(SourceDocument document, TabularProfile? profile = null) =>
        new CsvReader(new ManualTime()).Read(document, profile ?? Profile());

    public static CatalogItem Item(this ReadResult result, string key) => Assert.Single(result.Snapshot.Items, i => i.Key == key);

    public static Problem ProblemWith(this ReadResult result, string code) => Assert.Single(result.Problems, p => p.Code == code);
}
