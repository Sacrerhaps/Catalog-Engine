using System.Globalization;
using CatalogEngine.Diff;
using CatalogEngine.Profiles;
using CatalogEngine.Readers;
using CatalogEngine.Readers.Pdf;
using CatalogEngine.Reading;
using CatalogEngine.Targets;

namespace CatalogEngine.Cli;

/// <summary>Command-line front end. Every command is a thin layer over the library API.</summary>
internal static class CliApp
{
    public const int Success = 0;
    public const int UsageError = 1;
    public const int Refused = 2;

    private const string Usage = """
        catalog-engine <command> [arguments]

        Commands:
          read <file> --profile <profile.json> -o <snapshot.json>
              Read a supplier price list (.xlsx, .xlsm, .csv, .tsv, .txt with a tabular profile; .pdf with a pdf
              profile) into a snapshot. The snapshot is written even when the source has errors; the exit code is 2.
          diff <old.json> <new.json> [--price-jump <percent>] [-o <report.md>] [--changes <changes.json>] [--allow-errors]
              Compare two snapshots (a target's catalog.json is a snapshot too). Prints the report when -o is omitted.
              Refuses a snapshot whose read had errors (rows may be missing) unless --allow-errors is given.
          apply <changes.json> --target <dir> [--only <id,id,...> | --include-flagged] [--actor <name>] [--force] [--allow-errors]
              Apply the listed ids, or every unflagged change, and write a journal entry. Flagged changes
              (price jumps, zero or missing prices, removals, currency changes, values the target locked) are only
              applied when listed or with --include-flagged. A currency change and its item's price changes are applied together or not at all.
          rollback <journalId> --target <dir> [--actor <name>] [--force]
              Apply the exact inverse of a journal entry.
          init <dir> [--from <snapshot.json>]
              Create a JSON file target (catalog.json + journal.jsonl), empty or seeded from a snapshot.
          journal --target <dir>
              List the target's journal entries.
          inspect-pdf <file> [--pages <5-7>] [--profile <profile.json>] [--tolerance <points>]
              Print the rebuilt lines with page, baseline y, font size and word x positions, to help author a
              PDF profile. With --profile, its layout settings are used and every line is labelled with what the
              profile makes of it (section, block, item with its fields, no-price, ...).

        Exit codes: 0 success, 1 usage error, 2 refused or failed.
        """;

    private static readonly IReadOnlySet<string> NoFlags = new HashSet<string>();

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        time ??= TimeProvider.System;

        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
        {
            stdout.WriteLine(Usage);
            return args.Length == 0 ? UsageError : Success;
        }

        var rest = args[1..];
        try
        {
            return args[0] switch
            {
                "read" => Read(rest, stdout, stderr),
                "diff" => Diff(rest, stdout, time),
                "apply" => Apply(rest, stdout, time),
                "rollback" => Rollback(rest, stdout, time),
                "init" => Init(rest, stdout, time),
                "journal" => Journal(rest, stdout),
                "inspect-pdf" => InspectPdf(rest, stdout),
                _ => throw new UsageException($"Unknown command '{args[0]}'."),
            };
        }
        catch (UsageException ex)
        {
            stderr.WriteLine($"error: {ex.Message}");
            stderr.WriteLine();
            stderr.WriteLine(Usage);
            return UsageError;
        }
        catch (CatalogEngineException ex)
        {
            stderr.WriteLine($"error: {ex.Message}");
            return Refused;
        }
        catch (IOException ex)
        {
            stderr.WriteLine($"error: {ex.Message}");
            return Refused;
        }
        catch (UnauthorizedAccessException ex)
        {
            stderr.WriteLine($"error: permission denied: {ex.Message}");
            return Refused;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Last resort: a command line tool reports and exits with "failed"; it must not abort with a stack trace.
            stderr.WriteLine($"error: unexpected {ex.GetType().Name}: {ex.Message} This is a bug; please report it with the input that caused it.");
            return Refused;
        }
    }

    private static int Read(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var parsed = ParsedArguments.Parse(args, Options(("--profile", "-p"), ("--out", "-o")), NoFlags);
        parsed.ExpectPositionals(1, "read <file> --profile <profile.json> -o <snapshot.json>");
        var file = parsed.Positionals[0];
        var profilePath = parsed.RequiredValue("--profile");
        var output = parsed.RequiredValue("--out");
        var profile = ProfileLoader.Load(profilePath);

        var reader = ReaderFactory.Create(profile, file);
        var result = reader.Read(SourceDocument.Open(file), profile);
        foreach (var problem in result.Problems)
        {
            stderr.WriteLine(problem);
        }

        CatalogJson.WriteSnapshot(output, result.Snapshot);
        stdout.WriteLine($"Read {result.Snapshot.Items.Count} item(s) from {Path.GetFileName(file)} into {output}.");
        if (result.HasErrors)
        {
            stderr.WriteLine($"{result.Errors.Count()} error(s): fix the source or the profile before diffing.");
            return Refused;
        }

        return Success;
    }

    private static int Diff(string[] args, TextWriter stdout, TimeProvider time)
    {
        var parsed = ParsedArguments.Parse(args, Options(("--price-jump", null), ("--out", "-o"), ("--changes", null)), new HashSet<string> { "--allow-errors" });
        parsed.ExpectPositionals(2, "diff <old.json> <new.json> [--price-jump <percent>] [-o <report.md>] [--changes <changes.json>] [--allow-errors]");

        var options = DiffOptions.Default with { AllowSnapshotErrors = parsed.Flag("--allow-errors") };
        if (parsed.Value("--price-jump") is { } jump)
        {
            if (!decimal.TryParse(jump, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var threshold))
            {
                throw new UsageException($"--price-jump '{jump}' is not a number.");
            }

            options = options with { PriceJumpThresholdPercent = threshold };
        }

        var oldSnapshot = CatalogJson.ReadSnapshot(parsed.Positionals[0]);
        var newSnapshot = CatalogJson.ReadSnapshot(parsed.Positionals[1]);
        var changeSet = CatalogDiffer.Compare(oldSnapshot, newSnapshot, options, time);
        var report = MarkdownReport.Render(changeSet);

        if (parsed.Value("--changes") is { } changesPath)
        {
            CatalogJson.WriteChangeSet(changesPath, changeSet);
        }

        if (parsed.Value("--out") is { } reportPath)
        {
            File.WriteAllText(reportPath, report);
            var s = changeSet.Summary;
            stdout.WriteLine($"{s.Added} added, {s.Removed} removed, {s.ChangedItems} changed ({s.FieldChanges} field changes), {s.Unchanged} unchanged, {s.Flagged} flagged, {s.Blocked} blocked.");
        }
        else
        {
            stdout.Write(report);
        }

        return Success;
    }

    private static int Apply(string[] args, TextWriter stdout, TimeProvider time)
    {
        var parsed = ParsedArguments.Parse(
            args,
            Options(("--target", "-t"), ("--only", null), ("--actor", null)),
            new HashSet<string> { "--force", "--include-flagged", "--allow-errors" });
        parsed.ExpectPositionals(1, "apply <changes.json> --target <dir> [--only <id,id,...> | --include-flagged] [--actor <name>] [--force] [--allow-errors]");
        var target = new JsonFileTarget(parsed.RequiredValue("--target"));
        var only = parsed.Values("--only")
            .SelectMany(v => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToList();
        if (only.Count > 0 && parsed.Flag("--include-flagged"))
        {
            throw new UsageException("--only and --include-flagged cannot be combined.");
        }

        var changeSet = CatalogJson.ReadChangeSet(parsed.Positionals[0]);

        // What is held back below is decided by the flags, so they must be the ones the content calls for, not
        // whatever the file says (flags are not part of the change id).
        ChangeApplier.Verify(changeSet);

        // Without an explicit selection, flagged changes (price jumps, zero or missing prices, values the target
        // locked...) are held back: a suspicious price must be looked at by a person before it reaches a live store.
        var held = new List<Change>();
        var selected = only;
        if (only.Count == 0)
        {
            var applicable = changeSet.Changes.Where(c => !c.IsBlocked).ToList();
            held = parsed.Flag("--include-flagged") ? [] : applicable.Where(c => c.Flags != ChangeFlags.None).ToList();
            selected = applicable.Except(held).Select(c => c.Id).ToList();
        }

        if (selected.Count == 0)
        {
            stdout.WriteLine(changeSet.IsEmpty ? "Nothing to apply: the change set is empty." : "Nothing to apply without review.");
            ReportSkipped(stdout, changeSet, held, only.Count > 0);
            return changeSet.IsEmpty ? Success : Refused;
        }

        var entry = new ChangeApplier(time).Apply(
            target,
            changeSet,
            selected,
            Actor(parsed),
            new ApplyOptions { Force = parsed.Flag("--force"), AllowSnapshotErrors = parsed.Flag("--allow-errors") });

        stdout.WriteLine($"Applied {entry.Changes.Count} change(s) to {entry.Items.Count} item(s). Journal entry: {entry.Id}{(entry.Forced ? " (forced)" : string.Empty)}");
        ReportSkipped(stdout, changeSet, held, only.Count > 0);
        return Success;
    }

    /// <summary>
    /// The changes to approve together with <paramref name="change"/>: the whole currency change of an item (the
    /// applier refuses part of it), or both halves of a likely rename. Otherwise the change alone.
    /// </summary>
    private static List<Change> ReviewUnit(ChangeSet changeSet, Change change)
    {
        static string WithoutSpaces(string key) => key.Replace(" ", string.Empty, StringComparison.Ordinal);

        if (change.Flags.HasFlag(ChangeFlags.CurrencyChanged))
        {
            return changeSet.Changes
                .Where(c => !c.IsBlocked && c.Kind == ChangeKind.Changed && c.Key == change.Key && c.Flags.HasFlag(ChangeFlags.CurrencyChanged))
                .ToList();
        }

        if (change.Flags.HasFlag(ChangeFlags.LikelyRename))
        {
            return changeSet.Changes
                .Where(c => !c.IsBlocked && c.Flags.HasFlag(ChangeFlags.LikelyRename) && WithoutSpaces(c.Key) == WithoutSpaces(change.Key))
                .ToList();
        }

        return [change];
    }

    private static void ReportSkipped(TextWriter stdout, ChangeSet changeSet, IReadOnlyList<Change> held, bool explicitSelection)
    {
        if (explicitSelection)
        {
            return;
        }

        foreach (var change in held)
        {
            var unit = ReviewUnit(changeSet, change);
            var hint = unit.Count == 1
                ? $"Apply it with --only {change.Id} or --include-flagged."
                : change.Flags.HasFlag(ChangeFlags.CurrencyChanged)
                    ? $"A currency change is applied as a whole: --only {string.Join(',', unit.Select(c => c.Id))}, or --include-flagged."
                    : $"Review it with the other half of the rename; apply both with --only {string.Join(',', unit.Select(c => c.Id))}, or --include-flagged.";
            stdout.WriteLine($"Held for review ({change.Flags}): {change.Id} {change.Key} {change.Field}. {hint}");
        }

        foreach (var blocked in changeSet.Changes.Where(c => c.IsBlocked))
        {
            stdout.WriteLine($"Skipped blocked change {blocked.Id} ({blocked.Key}): {blocked.Note}");
        }
    }

    private static int Rollback(string[] args, TextWriter stdout, TimeProvider time)
    {
        var parsed = ParsedArguments.Parse(args, Options(("--target", "-t"), ("--actor", null)), new HashSet<string> { "--force" });
        parsed.ExpectPositionals(1, "rollback <journalId> --target <dir> [--actor <name>] [--force]");
        var target = new JsonFileTarget(parsed.RequiredValue("--target"));
        var entry = new ChangeApplier(time).Rollback(target, parsed.Positionals[0], Actor(parsed), new ApplyOptions { Force = parsed.Flag("--force") });
        stdout.WriteLine($"Rolled back {entry.Reverts}: reverted {entry.Changes.Count} change(s). Journal entry: {entry.Id}{(entry.Forced ? " (forced)" : string.Empty)}");
        return Success;
    }

    private static int Init(string[] args, TextWriter stdout, TimeProvider time)
    {
        var parsed = ParsedArguments.Parse(args, Options(("--from", null)), NoFlags);
        parsed.ExpectPositionals(1, "init <dir> [--from <snapshot.json>]");
        var seed = parsed.Value("--from") is { } from ? CatalogJson.ReadSnapshot(from) : null;
        var target = JsonFileTarget.Initialize(parsed.Positionals[0], seed, time);
        stdout.WriteLine($"Initialized {target.CatalogPath} with {target.GetSnapshot().Items.Count} item(s).");
        return Success;
    }

    private static int Journal(string[] args, TextWriter stdout)
    {
        var parsed = ParsedArguments.Parse(args, Options(("--target", "-t")), NoFlags);
        parsed.ExpectPositionals(0, "journal --target <dir>");
        var journal = new JsonFileTarget(parsed.RequiredValue("--target")).GetJournal();
        if (journal.Count == 0)
        {
            stdout.WriteLine("The journal is empty.");
            return Success;
        }

        var rolledBack = JournalHistory.ActiveRollbacks(journal);
        foreach (var entry in journal)
        {
            var note = (entry.Reverts is { } of ? $" reverts {of}" : string.Empty)
                + (rolledBack.TryGetValue(entry.Id, out var by) ? $" (rolled back by {by.Id})" : string.Empty);
            stdout.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{entry.Id}  {entry.Utc:u}  {entry.Operation.ToString().ToLowerInvariant(),-8}  {entry.Changes.Count,4} change(s)  {entry.Actor}{note}{(entry.Forced ? " [forced]" : string.Empty)}"));
        }

        return Success;
    }

    private static int InspectPdf(string[] args, TextWriter stdout)
    {
        var parsed = ParsedArguments.Parse(args, Options(("--pages", null), ("--profile", "-p"), ("--tolerance", null)), NoFlags);
        parsed.ExpectPositionals(1, "inspect-pdf <file> [--pages <5-7>] [--profile <profile.json>] [--tolerance <points>]");

        double? tolerance = null;
        if (parsed.Value("--tolerance") is { } toleranceText)
        {
            tolerance = double.TryParse(toleranceText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var points) && points > 0
                ? points
                : throw new UsageException($"--tolerance '{toleranceText}' is not a positive number of points.");
        }

        PdfProfile? profile = null;
        if (parsed.Value("--profile") is { } profilePath)
        {
            profile = ProfileLoader.Load(profilePath) as PdfProfile
                ?? throw new UsageException($"--profile '{profilePath}' is not a pdf profile.");
        }

        // Without --pages, a profile's own page list is what the author wants to see.
        var pages = parsed.Value("--pages") is { } text
            ? PageRange.TryParse(text, out var range) ? range : throw new UsageException($"--pages '{text}' is not a page list such as 5-7.")
            : profile?.GetPageRange() ?? PageRange.All;

        var options = new PdfInspectOptions { Profile = profile, LineMergeTolerance = tolerance };
        ReaderFactory.InspectPdf(SourceDocument.Open(parsed.Positionals[0]), pages, stdout, options);
        return Success;
    }

    private static string Actor(ParsedArguments parsed) =>
        parsed.Value("--actor") is { Length: > 0 } actor ? actor : Environment.UserName;

    private static Dictionary<string, string> Options(params (string Name, string? Alias)[] options)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, alias) in options)
        {
            map[name] = name;
            if (alias is not null)
            {
                map[alias] = name;
            }
        }

        return map;
    }
}
