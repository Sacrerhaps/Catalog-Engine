using System.Globalization;
using CatalogEngine.Profiles;
using CatalogEngine.Reading;
using CsvHelper;
using CsvHelper.Configuration;
using CsvParser = CsvHelper.CsvParser;

namespace CatalogEngine.Readers.Tabular;

/// <summary>Reads delimited text (.csv, .tsv, .txt) with CsvHelper, driven by a <see cref="TabularProfile"/>.</summary>
/// <remarks>
/// <list type="bullet">
/// <item>Encoding: a byte order mark wins, then <see cref="TabularProfile.Encoding"/>, then UTF-8 if the bytes are
/// valid UTF-8, else windows-1254 (reported as <see cref="TabularProblemCodes.EncodingFallback"/>).</item>
/// <item>Delimiter: <see cref="TabularProfile.Delimiter"/>, else whichever of <see cref="DetectableDelimiters"/>
/// splits the header row into the most of the profile's column names. Counting separator characters would be
/// fooled by "1.450,00" prices and commas inside descriptions; the expected headers are a much stronger signal.</item>
/// <item>Row numbers count every line, blank ones included, so they match the row numbers Excel shows for the
/// same file; a quoted field spanning several lines is one row.</item>
/// </list>
/// </remarks>
public sealed class CsvReader : ICatalogReader
{
    private readonly TimeProvider _time;

    public CsvReader(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <summary>Delimiters tried when the profile does not name one; earlier ones win a tie.</summary>
    public static IReadOnlyList<char> DetectableDelimiters { get; } = [';', ',', '\t'];

    public ReadResult Read(SourceDocument document, CatalogProfile profile)
    {
        ArgumentNullException.ThrowIfNull(document);
        var tabular = TabularBinder.RequireProfile(profile, document.FileName);
        var file = document.FileName;
        var builder = new CatalogSnapshotBuilder(tabular.Name, _time).AddSourceFile(document.Describe());

        var decoded = TextDecoder.Decode(ReadAllBytes(document), tabular.Encoding is null ? null : tabular.GetEncoding(), file);
        if (decoded.FellBack)
        {
            builder.AddProblem(Problem.Info(
                TabularProblemCodes.EncodingFallback,
                $"{file} has no byte order mark and is not valid UTF-8; it was decoded as {decoded.Encoding.WebName}. Set \"encoding\" in the profile if letters look wrong.",
                source: new SourceRef(file)));
        }

        var delimiter = tabular.Delimiter is { } configured ? configured[0] : DetectDelimiter(decoded.Text, tabular);

        CsvParser? parser = null;
        var config = Configuration(delimiter, args => builder.AddProblem(MalformedField(args, parser?.Row ?? 0, file)));

        using (parser = new CsvParser(new StringReader(decoded.Text), config))
        {
            var binder = ReadRows(parser, tabular, file, builder);
            if (binder is null && tabular.Delimiter is null)
            {
                builder.AddProblem(Problem.Info(
                    ProblemCodes.LayoutMismatch,
                    $"The delimiter was detected as {Describe(delimiter)}; set \"delimiter\" in the profile if that is wrong.",
                    source: new SourceRef(file, Row: tabular.HeaderRow)));
            }

            binder?.Complete();
        }

        return builder.Build();
    }

    /// <summary>The delimiter that splits the header row into the most expected column names (see the class remarks).</summary>
    internal static char DetectDelimiter(string text, TabularProfile profile)
    {
        var expected = TabularBinder.RequestedColumns(profile.Columns)
            .Select(c => HeaderText.Normalize(c.Header))
            .ToHashSet(StringComparer.Ordinal);

        var best = DetectableDelimiters[0];
        var bestScore = (Matched: -1, Fields: -1);
        foreach (var candidate in DetectableDelimiters)
        {
            var header = ReadRecord(text, candidate, profile.HeaderRow);
            var score = (Matched: header.Select(HeaderText.Normalize).Where(expected.Contains).Distinct().Count(), Fields: header.Length);
            if (score.Matched > bestScore.Matched || (score.Matched == bestScore.Matched && score.Fields > bestScore.Fields))
            {
                (best, bestScore) = (candidate, score);
            }
        }

        return best;
    }

    /// <summary>
    /// A stray quote inside a field (12" wide) is harmless and only worth a warning. A quote that is never closed is
    /// not: the parser swallows every following line into one field, so those products silently vanish.
    /// </summary>
    private static Problem MalformedField(BadDataFoundArgs args, int row, string file)
    {
        const int MaxShown = 80;
        var field = args.Field.ReplaceLineEndings(" ");
        var shown = field.Length > MaxShown ? field[..MaxShown] + "..." : field;
        var source = new SourceRef(file, Row: row, RawText: args.RawRecord.TrimEnd('\r', '\n'));
        return args.Field.Contains('\n', StringComparison.Ordinal) || args.Field.Contains('\r', StringComparison.Ordinal)
            ? Problem.Error(TabularProblemCodes.MalformedField, $"Row {row}: a quote opened in '{shown}' is never closed, so the lines after it were read as part of one field. Fix the quoting in the file.", source: source)
            : Problem.Warning(TabularProblemCodes.MalformedField, $"Row {row}: '{shown}' breaks the CSV quoting rules (a stray quote?); check the values read for this row.", source: source);
    }

    private static TabularBinder? ReadRows(CsvParser parser, TabularProfile profile, string file, CatalogSnapshotBuilder builder)
    {
        TabularBinder? binder = null;
        var lastRow = 0;
        while (parser.Read())
        {
            lastRow = parser.Row;
            var fields = parser.Record ?? [];
            if (lastRow < profile.HeaderRow)
            {
                continue;
            }

            if (lastRow == profile.HeaderRow)
            {
                binder = TabularBinder.Create(profile, file, lastRow, fields, builder);
                if (binder is null)
                {
                    return null;
                }

                continue;
            }

            var cells = Array.ConvertAll(fields, f => new TabularCell(f));
            binder!.Read(new TabularRow(lastRow, cells, parser.RawRecord.TrimEnd('\r', '\n')));
        }

        if (lastRow < profile.HeaderRow)
        {
            builder.AddProblem(Problem.Error(
                ProblemCodes.LayoutMismatch,
                $"Header row {profile.HeaderRow} is below the last row ({lastRow}) of {file}.",
                source: new SourceRef(file, Row: profile.HeaderRow)));
        }

        return binder;
    }

    private static string[] ReadRecord(string text, char delimiter, int row)
    {
        using var parser = new CsvParser(new StringReader(text), Configuration(delimiter, badDataFound: null));
        while (parser.Read())
        {
            if (parser.Row == row)
            {
                return parser.Record ?? [];
            }
        }

        return [];
    }

    private static CsvConfiguration Configuration(char delimiter, BadDataFound? badDataFound) => new(CultureInfo.InvariantCulture)
    {
        Delimiter = new string(delimiter, 1),
        HasHeaderRecord = false,
        IgnoreBlankLines = false,
        DetectDelimiter = false,
        MissingFieldFound = null,
        BadDataFound = badDataFound,
    };

    private static byte[] ReadAllBytes(SourceDocument document)
    {
        using var stream = document.OpenRead();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static string Describe(char delimiter) => delimiter switch
    {
        '\t' => "a tab",
        ' ' => "a space",
        _ => $"'{delimiter}'",
    };
}
