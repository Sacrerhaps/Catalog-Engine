using CatalogEngine.Cli;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Cli;

/// <summary>Bad input and hostile file systems end in exit code 2 with a message, never in an unhandled exception.</summary>
public sealed class CliRobustnessTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = CliApp.Run(args, stdout, stderr, new ManualTime());
        return (code, stdout.ToString(), stderr.ToString());
    }

    private string Snapshot(string name)
    {
        var path = _temp.File(name);
        CatalogJson.WriteSnapshot(path, Catalog.Snapshot(Catalog.Item("NW 01", 310m)));
        return path;
    }

    [Theory]
    [InlineData("rollback", "", "--target", "TARGET")]
    [InlineData("rollback", " ", "--target", "TARGET")]
    [InlineData("init", "")]
    [InlineData("journal", "--target", "")]
    [InlineData("apply", "CHANGES", "--target", "TARGET", "--only", "")]  // would otherwise mean "no selection"
    [InlineData("apply", "CHANGES", "--target", "TARGET", "--actor", " ")]
    public void Empty_arguments_are_usage_errors(params string[] args)
    {
        var target = _temp.File("target");
        Assert.Equal(0, Run("init", target, "--from", Snapshot("seed.json")).Code);
        Assert.Equal(0, Run("diff", Path.Combine(target, "catalog.json"), Snapshot("new.json"), "--changes", _temp.File("changes.json"), "-o", _temp.File("r.md")).Code);
        var resolved = args.Select(a => a == "TARGET" ? target : a == "CHANGES" ? _temp.File("changes.json") : a).ToArray();

        var result = Run(resolved);

        Assert.Equal(CliApp.UsageError, result.Code);
        Assert.Contains("empty", result.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("This is a bug", result.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Writing_into_a_read_only_directory_exits_with_code_2()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Unix permissions; Windows ACLs would need a different setup.
        }

        var locked = _temp.File("locked");
        Directory.CreateDirectory(locked);
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var report = Run("diff", Snapshot("a.json"), Snapshot("b.json"), "-o", Path.Combine(locked, "report.md"));
            Assert.Equal(CliApp.Refused, report.Code);
            Assert.Contains("report.md", report.Err, StringComparison.Ordinal);

            var changes = Run("diff", Snapshot("a.json"), Snapshot("b.json"), "--changes", Path.Combine(locked, "changes.json"));
            Assert.Equal(CliApp.Refused, changes.Code);
            Assert.Contains("changes.json", changes.Err, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Theory]
    [InlineData("""{ "items": null }""")]
    [InlineData("""{ "items": [ null ] }""")]
    [InlineData("""{ "items": [], "sourceFiles": null }""")]
    [InlineData("""{ "items": [], "sourceFiles": [ null ] }""")]
    [InlineData("""{ "items": [], "problems": null }""")]
    [InlineData("""{ "items": [], "problems": [ null ] }""")]
    [InlineData("""{ "items": [ { "key": "NW 01", "code": "NW 01", "currency": "USD", "source": null } ] }""")]
    public void Snapshots_with_null_collections_or_entries_exit_with_code_2(string json)
    {
        var bad = _temp.File("bad.json");
        File.WriteAllText(bad, json);

        var result = Run("diff", Snapshot("a.json"), bad);

        Assert.Equal(CliApp.Refused, result.Code);
        Assert.StartsWith("error: bad.json", result.Err, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "old": { "itemCount": 0, "sourceFiles": [] }, "new": { "itemCount": 0, "sourceFiles": [] }, "changes": null }""")]
    [InlineData("""{ "old": { "itemCount": 0, "sourceFiles": [] }, "new": { "itemCount": 0, "sourceFiles": [] }, "changes": [ null ] }""")]
    [InlineData("""{ "old": { "itemCount": 0 }, "new": { "itemCount": 0, "sourceFiles": [ null ] }, "changes": [] }""")]
    public void Change_files_with_null_collections_exit_with_code_2(string json)
    {
        var targetDir = _temp.File("target");
        Assert.Equal(0, Run("init", targetDir).Code);
        var bad = _temp.File("changes.json");
        File.WriteAllText(bad, json);

        var result = Run("apply", bad, "--target", targetDir);

        Assert.Equal(CliApp.Refused, result.Code);
        Assert.StartsWith("error: changes.json", result.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Journals_with_null_entries_exit_with_code_2()
    {
        var targetDir = _temp.File("target");
        Assert.Equal(0, Run("init", targetDir).Code);
        File.WriteAllText(Path.Combine(targetDir, "journal.jsonl"), """{"id":"x","actor":"a","utc":"2026-01-01T00:00:00Z","operation":"apply","changes":[null],"items":[]}""" + "\n");

        var result = Run("journal", "--target", targetDir);

        Assert.Equal(CliApp.Refused, result.Code);
        Assert.Contains("journal.jsonl line 1", result.Err, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "kind": "tabular", "name": "n", "currency": "USD", "columns": { "code": "CODE", "prices": { "List": "PRICE" } }, "transforms": { "code": null } }""")]
    [InlineData("""{ "kind": "tabular", "name": "n", "currency": "USD", "columns": { "code": "CODE", "prices": { "List": "PRICE" } }, "transforms": { "code": [ null ] } }""")]
    [InlineData("""{ "kind": "tabular", "name": "n", "currency": "USD", "columns": { "code": "CODE", "prices": { "List": "PRICE" } }, "transforms": null }""")]
    [InlineData("""{ "kind": "tabular", "name": "n", "currency": "USD", "columns": { "code": "CODE", "prices": { "List": "PRICE" } }, "skip": [ null ] }""")]
    [InlineData("""{ "kind": "tabular", "name": "n", "currency": "USD", "columns": { "code": "CODE", "prices": { "List": "PRICE" } }, "defaults": { "series": null } }""")]
    public void Profiles_with_null_settings_exit_with_code_2(string json)
    {
        var csv = _temp.File("list.csv");
        File.WriteAllText(csv, "CODE,PRICE\nNW 01,310.00\n");
        var profile = _temp.File("profile.json");
        File.WriteAllText(profile, json);

        var result = Run("read", csv, "--profile", profile, "-o", _temp.File("s.json"));

        Assert.Equal(CliApp.Refused, result.Code);
        Assert.Contains("profile.json", result.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(_temp.File("s.json")));
    }
}
