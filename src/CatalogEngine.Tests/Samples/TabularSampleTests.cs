using CatalogEngine.Cli;
using CatalogEngine.Diff;
using CatalogEngine.Profiles;
using CatalogEngine.Readers;
using CatalogEngine.Reading;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Samples;

/// <summary>Keeps the bundled Excel and CSV samples, their profiles and the README honest.</summary>
public sealed class TabularSampleTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string Sample(params string[] parts) => RepoPaths.Combine(["samples", .. parts]);

    private static ReadResult ReadSample(string file, string profileFile)
    {
        var profile = ProfileLoader.Load(Sample("profiles", profileFile));
        return ReaderFactory.Create(profile, file).Read(Sample(file), profile);
    }

    [Theory]
    [InlineData("northwind-2026.xlsx", "northwind-xlsx.json")]
    [InlineData("northwind-2026.csv", "northwind-csv.json")]
    public void Sample_price_lists_read_into_the_sample_snapshot(string file, string profile)
    {
        var expected = CatalogJson.ReadSnapshot(Sample("northwind-2026.snapshot.json")).Items;

        var result = ReadSample(file, profile);

        Assert.Equal(expected.Count, result.Snapshot.Items.Count);
        Assert.All(
            expected.Zip(result.Snapshot.Items),
            pair => Assert.True(pair.First.ContentEquals(pair.Second), $"expected {pair.First}{Environment.NewLine}actual   {pair.Second}"));
        Assert.All(result.Snapshot.Items, i => Assert.Equal(file, i.Source.File));

        // The sample deliberately repeats NW 50; everything else is either read or skipped by a profile rule.
        var error = Assert.Single(result.Errors);
        Assert.Equal((ProblemCodes.DuplicateKey, "NW 50"), (error.Code, error.Key));
        Assert.Equal(ProblemCodes.Skipped, Assert.Single(result.Problems, p => p != error).Code);
    }

    [Fact]
    public void The_sample_workbook_matches_its_builder()
    {
        var path = Sample("northwind-2026.xlsx");
        if (Environment.GetEnvironmentVariable("CATALOG_ENGINE_WRITE_SAMPLES") == "1")
        {
            File.WriteAllBytes(path, NorthwindSampleWorkbook.Build());
        }

        var profile = ProfileLoader.Load(Sample("profiles", "northwind-xlsx.json"));
        var built = ReaderFactory.Create(profile, path).Read(SourceDocument.FromBytes(NorthwindSampleWorkbook.Build(), "northwind-2026.xlsx"), profile);
        var committed = ReaderFactory.Create(profile, path).Read(path, profile);

        Assert.Equal(built.Snapshot.Items, committed.Snapshot.Items);
        Assert.Equal(built.Problems.Select(p => p.ToString()), committed.Problems.Select(p => p.ToString()));
    }

    [Fact]
    public void The_readme_read_then_diff_flow_runs()
    {
        var snapshot = _temp.File("2026.json");
        using var stderr = new StringWriter();
        var read = CliApp.Run(["read", Sample("northwind-2026.xlsx"), "--profile", Sample("profiles", "northwind-xlsx.json"), "-o", snapshot], TextWriter.Null, stderr);

        // Exit code 2 because of the duplicated NW 50, but the snapshot is written so the problem can be reviewed.
        Assert.Equal(CliApp.Refused, read);
        Assert.Contains("ERROR duplicate-key", stderr.ToString(), StringComparison.Ordinal);

        var changes = CatalogDiffer.Compare(CatalogJson.ReadSnapshot(Sample("northwind-2025.snapshot.json")), CatalogJson.ReadSnapshot(snapshot));
        Assert.Equal(new ChangeSummary(Added: 1, Removed: 1, ChangedItems: 4, FieldChanges: 6, Unchanged: 1, Flagged: 5, Blocked: 1), changes.Summary);
    }
}
