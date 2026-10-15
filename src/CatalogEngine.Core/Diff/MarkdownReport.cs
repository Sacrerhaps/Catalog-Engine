using System.Globalization;
using System.Text;

namespace CatalogEngine.Diff;

/// <summary>Renders a change set as a Markdown review document.</summary>
public static class MarkdownReport
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static string Render(ChangeSet changeSet)
    {
        ArgumentNullException.ThrowIfNull(changeSet);
        var md = new StringBuilder();
        var summary = changeSet.Summary;

        md.AppendLine("# Catalog changes").AppendLine();
        md.AppendLine(Invariant, $"- Old: {Describe(changeSet.Old)}");
        md.AppendLine(Invariant, $"- New: {Describe(changeSet.New)}");
        md.AppendLine(Invariant, $"- Price jump threshold: {changeSet.PriceJumpThresholdPercent.ToString("0.##", Invariant)}%");
        md.AppendLine();
        md.AppendLine("| Added | Removed | Changed items | Field changes | Unchanged | Flagged | Blocked |");
        md.AppendLine("|---:|---:|---:|---:|---:|---:|---:|");
        md.AppendLine(Invariant, $"| {summary.Added} | {summary.Removed} | {summary.ChangedItems} | {summary.FieldChanges} | {summary.Unchanged} | {summary.Flagged} | {summary.Blocked} |");
        md.AppendLine();

        var readErrors = changeSet.Old.ReadErrors.Select(p => ("old", p)).Concat(changeSet.New.ReadErrors.Select(p => ("new", p))).ToList();
        if (readErrors.Count > 0)
        {
            md.AppendLine("## Read errors (diffed with errors allowed)").AppendLine();
            md.AppendLine("Rows the reader rejected are missing from their snapshot: they show up below as removed or unchanged. Applying this change set needs errors to be allowed again.");
            md.AppendLine();
            md.AppendLine("| Snapshot | Code | Message | Source |");
            md.AppendLine("|---|---|---|---|");
            foreach (var (side, problem) in readErrors)
            {
                md.AppendLine(Invariant, $"| {side} | {Cell(problem.Code)} | {Cell(problem.Message)} | {Cell(problem.Source?.ToString())} |");
            }

            md.AppendLine();
        }

        if (changeSet.IsEmpty)
        {
            md.AppendLine("No differences.");
            return md.ToString();
        }

        var blocked = changeSet.Changes.Where(c => c.IsBlocked).ToList();
        if (blocked.Count > 0)
        {
            md.AppendLine("## Blocked (cannot be applied)").AppendLine();
            md.AppendLine("| Id | Key | Old candidates | New candidates | Note |");
            md.AppendLine("|---|---|---|---|---|");
            foreach (var change in blocked)
            {
                md.AppendLine(Invariant, $"| `{change.Id}` | {Cell(change.Key)} | {Cell(change.Old)} | {Cell(change.New)} | {Cell(change.Note)} |");
            }

            md.AppendLine();
        }

        // A note column appears only in tables that have a note (a likely rename, a currency change), so ordinary
        // reports stay narrow.
        var added = changeSet.Added.Where(c => !c.IsBlocked).ToList();
        if (added.Count > 0)
        {
            var notes = added.Any(c => c.Note is not null);
            md.AppendLine("## Added").AppendLine();
            md.AppendLine("| Id | Key | Name | Prices | Flags | Source |" + (notes ? " Note |" : string.Empty));
            md.AppendLine("|---|---|---|---|---|---|" + (notes ? "---|" : string.Empty));
            foreach (var change in added)
            {
                var item = change.Item!;
                md.AppendLine(Invariant, $"| `{change.Id}` | {Cell(item.Key)} | {Cell(item.Name)} | {Cell(Prices(item))} | {Flags(change)} | {Cell(item.Source.ToString())} |{Note(change, notes)}");
            }

            md.AppendLine();
        }

        var removed = changeSet.Removed.Where(c => !c.IsBlocked).ToList();
        if (removed.Count > 0)
        {
            var notes = removed.Any(c => c.Note is not null);
            md.AppendLine("## Removed").AppendLine();
            md.AppendLine("| Id | Key | Name | Prices | Flags |" + (notes ? " Note |" : string.Empty));
            md.AppendLine("|---|---|---|---|---|" + (notes ? "---|" : string.Empty));
            foreach (var change in removed)
            {
                var item = change.Item!;
                md.AppendLine(Invariant, $"| `{change.Id}` | {Cell(item.Key)} | {Cell(item.Name)} | {Cell(Prices(item))} | {Flags(change)} |{Note(change, notes)}");
            }

            md.AppendLine();
        }

        var changed = changeSet.Changed.Where(c => !c.IsBlocked).GroupBy(c => c.Key, StringComparer.Ordinal).SelectMany(g => g).ToList();
        if (changed.Count > 0)
        {
            var notes = changed.Any(c => c.Note is not null);
            md.AppendLine("## Changed").AppendLine();
            md.AppendLine("| Id | Key | Field | Old | New | Δ | Δ% | Flags |" + (notes ? " Note |" : string.Empty));
            md.AppendLine("|---|---|---|---|---|---:|---:|---|" + (notes ? "---|" : string.Empty));
            foreach (var change in changed)
            {
                md.AppendLine(Invariant, $"| `{change.Id}` | {Cell(change.Key)} | {Cell(change.Field)} | {Cell(change.Old)} | {Cell(change.New)} | {Signed(change.Delta)} | {Percent(change.DeltaPercent)} | {Flags(change)} |{Note(change, notes)}");
            }

            md.AppendLine();
        }

        return md.ToString();
    }

    private static string Note(Change change, bool column) => column ? $" {Cell(change.Note)} |" : string.Empty;

    private static string Describe(SnapshotInfo info)
    {
        var files = info.SourceFiles.Count == 0 ? "no source files" : string.Join(", ", info.SourceFiles.Select(f => $"{f.Name} (sha256 {f.Sha256[..Math.Min(12, f.Sha256.Length)]})"));
        var profile = info.ProfileName ?? "no profile";
        return $"{info.ItemCount} items, {profile}, {files}, {info.CreatedUtc.ToString("u", Invariant)}";
    }

    private static string Prices(CatalogItem item) =>
        item.Prices.Count == 0
            ? "none"
            : string.Join(", ", item.Prices.Select(p => $"{p.Key} {Money.ToCanonicalString(p.Value)}")) + " " + item.Currency;

    private static string Flags(Change change) =>
        change.Flags == ChangeFlags.None ? string.Empty : $"**{change.Flags}**";

    private static string Signed(decimal? value) =>
        value is { } v ? (v > 0 ? "+" : string.Empty) + v.ToString("#,0.##", Invariant) : string.Empty;

    private static string Percent(decimal? value) => value is null ? string.Empty : Signed(value) + "%";

    /// <summary>Escapes text for a Markdown table cell.</summary>
    internal static string Cell(string? text) =>
        string.IsNullOrEmpty(text)
            ? "–"
            : text.Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("|", "\\|", StringComparison.Ordinal)
                .Replace("\r", " ", StringComparison.Ordinal)
                .Replace("\n", " ", StringComparison.Ordinal);
}
