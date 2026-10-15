using System.Globalization;
using CatalogEngine.Profiles;
using CatalogEngine.Reading;
using ClosedXML.Excel;

namespace CatalogEngine.Readers.Tabular;

/// <summary>Reads .xlsx / .xlsm workbooks with ClosedXML, driven by a <see cref="TabularProfile"/>.</summary>
/// <remarks>
/// <list type="bullet">
/// <item>Formula cells are read from the result saved in the file, which is what the supplier saw in Excel. Only
/// formulas without a saved result are calculated by ClosedXML, and the read reports how many.</item>
/// <item>A merged range's value belongs to its first column and is repeated down that column for every row the range
/// spans. A series name merged over five product rows therefore applies to all five, while a heading merged across
/// the sheet does not leak into the price columns. A title merged down into the header row labels its column, so a
/// two-row header works with the lower row as <see cref="TabularProfile.HeaderRow"/>; merges that start in or above
/// the header row never fill data rows.</item>
/// <item>Numeric cells keep their stored value for prices (never the formatted text) and their displayed text for
/// codes and text fields, so a code formatted "00000" keeps its leading zeros.</item>
/// <item>The number format travels with the value (<see cref="CellNumberFormat"/>), so the binder can check the
/// currency it shows, round to the decimals it shows and refuse percentages and dates as prices.</item>
/// </list>
/// </remarks>
public sealed class ExcelReader : ICatalogReader
{
    private readonly TimeProvider _time;

    public ExcelReader(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    public ReadResult Read(SourceDocument document, CatalogProfile profile)
    {
        ArgumentNullException.ThrowIfNull(document);
        var tabular = TabularBinder.RequireProfile(profile, document.FileName);
        var builder = new CatalogSnapshotBuilder(tabular.Name, _time).AddSourceFile(document.Describe());

        using var workbook = Open(document);
        if (SelectSheet(workbook, tabular, document.FileName, builder) is { } sheet)
        {
            ReadSheet(sheet, tabular, document.FileName, builder);
        }

        return builder.Build();
    }

    private static XLWorkbook Open(SourceDocument document)
    {
        try
        {
            using var stream = document.OpenRead();
            return new XLWorkbook(stream, new LoadOptions { RecalculateAllFormulas = false });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The packaging and OpenXML layers throw many unrelated exception types for damaged, encrypted or
            // mislabelled files; to a caller they all mean the same thing.
            throw new CatalogEngineException($"'{document.FileName}' is not a readable .xlsx workbook ({ex.Message}). Password-protected and old .xls files are not supported.", ex);
        }
    }

    private static IXLWorksheet? SelectSheet(XLWorkbook workbook, TabularProfile profile, string fileName, CatalogSnapshotBuilder builder)
    {
        var sheets = workbook.Worksheets.ToList();
        var sheet = profile.Sheet switch
        {
            null => sheets.FirstOrDefault(),
            { Index: { } index } => index <= sheets.Count ? sheets[index - 1] : null,
            { Name: { } name } => FindSheet(sheets, name),
            _ => null,
        };

        if (sheet is null)
        {
            var wanted = profile.Sheet is { Name: { } name } ? $"'{name}'" : $"{profile.Sheet}";
            var available = string.Join(", ", sheets.Select((s, i) => $"{i + 1} '{s.Name}'"));
            builder.AddProblem(Problem.Error(
                ProblemCodes.LayoutMismatch,
                $"Sheet {wanted} was not found in {fileName}. Sheets: {(available.Length > 0 ? available : "none")}.",
                source: new SourceRef(fileName)));
        }

        return sheet;
    }

    /// <summary>Exact name first, then the header comparison rules ("Fiyat Listesi" finds "FİYAT LİSTESİ").</summary>
    private static IXLWorksheet? FindSheet(IReadOnlyList<IXLWorksheet> sheets, string name)
    {
        var exact = sheets.Where(s => string.Equals(s.Name, name, StringComparison.Ordinal)).ToList();
        if (exact.Count == 1)
        {
            return exact[0];
        }

        var normalized = HeaderText.Normalize(name);
        var similar = sheets.Where(s => HeaderText.Normalize(s.Name) == normalized).ToList();
        return similar.Count == 1 ? similar[0] : null;
    }

    private static void ReadSheet(IXLWorksheet sheet, TabularProfile profile, string fileName, CatalogSnapshotBuilder builder)
    {
        var lastRow = sheet.LastRowUsed(XLCellsUsedOptions.Contents)?.RowNumber() ?? 0;
        if (profile.HeaderRow > lastRow)
        {
            builder.AddProblem(Problem.Error(
                ProblemCodes.LayoutMismatch,
                lastRow == 0
                    ? $"Sheet '{sheet.Name}' is empty."
                    : $"Header row {profile.HeaderRow} is below the last used row ({lastRow}) of sheet '{sheet.Name}'.",
                source: new SourceRef(fileName, Row: profile.HeaderRow)));
            return;
        }

        var cells = new SheetCells(sheet, profile.HeaderRow, lastRow);
        var binder = TabularBinder.Create(profile, fileName, profile.HeaderRow, cells.HeaderTexts(), builder);
        if (binder is null)
        {
            return;
        }

        foreach (var row in sheet.RowsUsed(XLCellsUsedOptions.Contents).Where(r => r.RowNumber() > profile.HeaderRow))
        {
            binder.Read(cells.Row(row));
        }

        binder.Complete();
        if (cells.CalculatedFormulas.Count > 0)
        {
            var examples = string.Join(", ", cells.CalculatedFormulas.Take(5));
            builder.AddProblem(Problem.Warning(
                TabularProblemCodes.FormulaCalculated,
                $"{cells.CalculatedFormulas.Count} formula cell(s) had no saved result and were calculated by the reader (e.g. {examples}). Open and save the file in Excel to read Excel's own results.",
                source: new SourceRef(fileName)));
        }
    }

    /// <summary>Converts a worksheet's cells to <see cref="TabularCell"/>s, resolving merged ranges and formulas.</summary>
    private sealed class SheetCells
    {
        private readonly IXLWorksheet _sheet;
        private readonly int _headerRow;
        private readonly int _columnCount;

        // Covered cell → its range's first cell, only in the range's first column (see the class remarks).
        private readonly Dictionary<(int Row, int Column), IXLCell> _mergeOrigins = [];
        private readonly Dictionary<string, TabularCell> _originCache = new(StringComparer.Ordinal);
        private readonly Dictionary<string, CellNumberFormat> _formats = new(StringComparer.Ordinal);

        public SheetCells(IXLWorksheet sheet, int headerRow, int lastRow)
        {
            _sheet = sheet;
            _headerRow = headerRow;
            _columnCount = sheet.LastColumnUsed(XLCellsUsedOptions.Contents)?.ColumnNumber() ?? 0;

            // Collected before anything is read: evaluating one formula makes ClosedXML calculate the others too.
            foreach (var cell in sheet.CellsUsed(XLCellsUsedOptions.Contents, c => c.HasFormula && c.NeedsRecalculation))
            {
                if (cell.Address.RowNumber >= headerRow)
                {
                    CalculatedFormulas.Add(cell.Address.ToString()!);
                }
            }

            foreach (var range in sheet.MergedRanges)
            {
                var origin = range.FirstCell();
                var (top, column) = (origin.Address.RowNumber, origin.Address.ColumnNumber);
                var bottom = Math.Min(range.RangeAddress.LastAddress.RowNumber, lastRow);
                if (top < headerRow && bottom >= headerRow)
                {
                    // A title merged down into the header row labels that column ("PRODUCT CODE" over two header rows).
                    _mergeOrigins[(headerRow, column)] = origin;
                }
                else if (top > headerRow)
                {
                    // Data merges repeat down their column. Merges that start in the header never spill into data rows.
                    for (var row = top + 1; row <= bottom; row++)
                    {
                        _mergeOrigins[(row, column)] = origin;
                    }
                }
            }
        }

        /// <summary>Formula cells (at or below the header row) that had no saved result.</summary>
        public List<string> CalculatedFormulas { get; } = [];

        public IReadOnlyList<string> HeaderTexts()
        {
            var cells = Cells(_sheet.Row(_headerRow), out _);
            return cells.Select(c => c.Text).ToList();
        }

        public TabularRow Row(IXLRow row)
        {
            var cells = Cells(row, out var raw);
            return new TabularRow(row.RowNumber(), cells, TabularBinder.JoinCells(raw));
        }

        private TabularCell[] Cells(IXLRow row, out string[] raw)
        {
            var cells = new TabularCell[_columnCount];
            raw = new string[_columnCount];
            Array.Fill(cells, TabularCell.Empty);
            Array.Fill(raw, string.Empty);

            foreach (var cell in row.CellsUsed(XLCellsUsedOptions.Contents))
            {
                var index = cell.Address.ColumnNumber - 1;
                if (index < _columnCount)
                {
                    cells[index] = Convert(cell);
                    raw[index] = cells[index].Text;
                }
            }

            // Covered cells are empty in the file; they read as their range's value, but the raw text stays verbatim.
            var rowNumber = row.RowNumber();
            for (var index = 0; index < _columnCount; index++)
            {
                if (cells[index].IsBlank && _mergeOrigins.TryGetValue((rowNumber, index + 1), out var origin))
                {
                    var key = origin.Address.ToString()!;
                    if (!_originCache.TryGetValue(key, out var value))
                    {
                        _originCache[key] = value = Convert(origin);
                    }

                    cells[index] = value;
                }
            }

            return cells;
        }

        private TabularCell Convert(IXLCell cell)
        {
            XLCellValue value;
            if (cell.HasFormula && cell.NeedsRecalculation)
            {
                try
                {
                    value = cell.Value;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // An unsupported function must not abort the import; the cell is reported like an Excel error.
                    return new TabularCell("#CALC!", IsError: true);
                }
            }
            else
            {
                value = cell.CachedValue;
            }

            return value.Type switch
            {
                XLDataType.Blank => TabularCell.Empty,
                XLDataType.Text => new TabularCell(value.GetText()),
                XLDataType.Error => new TabularCell(value.ToString(CultureInfo.InvariantCulture), IsError: true),
                XLDataType.Number => new TabularCell(cell.GetFormattedString(CultureInfo.InvariantCulture), ToDecimal(value.GetNumber()), Format: FormatOf(cell)),

                // ClosedXML types a number as a date or time from its format; it is never a price.
                XLDataType.DateTime or XLDataType.TimeSpan => new TabularCell(
                    cell.GetFormattedString(CultureInfo.InvariantCulture),
                    Format: FormatOf(cell) with { Kind = NumberFormatKind.DateTime, Decimals = null }),
                _ => new TabularCell(cell.GetFormattedString(CultureInfo.InvariantCulture)),
            };
        }

        /// <summary>The cell's number format; built-in formats have an id and no code. Parsed once per code.</summary>
        private CellNumberFormat FormatOf(IXLCell cell)
        {
            var format = cell.Style.NumberFormat;
            var code = format.Format;
            if (string.IsNullOrEmpty(code))
            {
                return format.NumberFormatId > 0 ? CellNumberFormat.FromBuiltIn(format.NumberFormatId) : CellNumberFormat.General;
            }

            if (!_formats.TryGetValue(code, out var parsed))
            {
                _formats[code] = parsed = CellNumberFormat.Parse(code);
            }

            return parsed;
        }

        /// <summary>
        /// Excel stores numbers as doubles. The decimal conversion keeps 15 significant digits, which is exactly what
        /// Excel displays, so 0.1 + 0.2 reads as 0.3 rather than 0.30000000000000004.
        /// </summary>
        private static decimal? ToDecimal(double number)
        {
            try
            {
                return (decimal)number;
            }
            catch (OverflowException)
            {
                return null;
            }
        }
    }
}
