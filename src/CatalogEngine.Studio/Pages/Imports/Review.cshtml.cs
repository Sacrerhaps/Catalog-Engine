using System.Globalization;
using CatalogEngine.Diff;
using CatalogEngine.Studio.Infrastructure;
using CatalogEngine.Targets;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace CatalogEngine.Studio.Pages.Imports;

/// <summary>One change as the review shows it.</summary>
/// <param name="Change">The engine's change.</param>
/// <param name="Tab">changed, new or removed.</param>
/// <param name="Flags">Its review flags with reasons; any flag holds the change until a person selects it.</param>
/// <param name="Applied">Already applied from this import.</param>
/// <param name="Preselected">Selected when the page opens: unflagged, not blocked, not applied. Held changes never are.</param>
/// <param name="Source">Where the new value (or the removed item) came from.</param>
/// <param name="HasPreview">Whether the source can be shown on its page of the imported PDF.</param>
public sealed record ReviewRow(Change Change, string Tab, IReadOnlyList<FlagView> Flags, bool Applied, bool Preselected, SourceRef? Source, bool HasPreview)
{
    public bool Blocked => Change.IsBlocked;

    public bool Held => Flags.Count > 0;
}

/// <summary>
/// The review: every difference between the store and the read, in tabs (changed, new, removed, flagged), with
/// filters and bulk selection. Unflagged changes start selected; flagged ones are held and never start selected.
/// </summary>
public sealed class ReviewModel(StudioStore store, ImportService imports, IStringLocalizer<SharedResource> t) : WorkspacePageModel(store, t)
{
    protected override string Section => "imports";

    public ImportRecord Import { get; private set; } = null!;

    public ChangeSet Changes { get; private set; } = null!;

    public IReadOnlyList<ReviewRow> Rows { get; private set; } = [];

    public IReadOnlyList<ApplyConflict> Conflicts { get; private set; } = [];

    public string? Error { get; private set; }

    public IReadOnlySet<string> Selected { get; private set; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Which comparison the page shows; an apply posted from an older one is refused.</summary>
    public string ComparedStamp => Import.ComparedUtc?.UtcTicks.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    public int Count(string tab) => tab == "flagged" ? Rows.Count(r => r.Held) : Rows.Count(r => r.Tab == tab);

    public IActionResult OnGet(long wid, long iid)
    {
        if (!Load(wid, iid))
        {
            return NotFound();
        }

        return Import.ChangeSetJson is null
            ? Redirect(string.Create(CultureInfo.InvariantCulture, $"/w/{wid}/imports/{iid}"))
            : Page();
    }

    public IActionResult OnPostApply(long wid, long iid, string[]? ids, string? compared)
    {
        if (!Load(wid, iid) || Import.ChangeSetJson is null)
        {
            return NotFound();
        }

        // Compared again (in another tab) since this page was opened: the flags and holds the person saw may be gone.
        if (!string.Equals(compared, ComparedStamp, StringComparison.Ordinal))
        {
            Error = T["Nothing was applied: the comparison was refreshed since this page was opened. Review the current differences and apply again."];
            return Page();
        }

        var selected = (ids ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
        try
        {
            var entry = imports.Apply(Workspace, Import, selected, Actor);
            Flash(T["Applied {0} change(s) to {1} item(s). Journal entry {2}.", entry.Changes.Count, entry.Items.Count, entry.Id]);
            return Redirect(string.Create(CultureInfo.InvariantCulture, $"/w/{wid}/history"));
        }
        catch (ApplyConflictException ex)
        {
            Conflicts = ex.Conflicts;
            Error = T["Nothing was applied: the store changed since the comparison. Compare again to review the current differences."];
        }
        catch (CatalogEngineException ex)
        {
            Error = T["Nothing was applied: {0}", ex.Message];
        }

        Selected = selected.ToHashSet(StringComparer.Ordinal);
        return Page();
    }

    public IActionResult OnPostCompare(long wid, long iid)
    {
        if (!Load(wid, iid))
        {
            return NotFound();
        }

        try
        {
            imports.Compare(Workspace, Import);
            Flash(T["Compared with the store again."]);
        }
        catch (CatalogEngineException ex)
        {
            FlashError(ex.Message);
        }

        return Redirect(string.Create(CultureInfo.InvariantCulture, $"/w/{wid}/imports/{iid}/review"));
    }

    private bool Load(long wid, long iid)
    {
        if (!TryLoad(wid) || Store.FindImport(wid, iid) is not { } import)
        {
            return false;
        }

        Import = import;
        if (ImportService.Changes(import) is not { } changes)
        {
            return true;
        }

        Changes = changes;
        var applied = AppliedChangeIds(iid);
        var isPdf = import.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
        Rows = changes.Changes.Select(change =>
        {
            var flags = Display.Flags(change, changes.PriceJumpThresholdPercent, T);
            var source = change.Kind switch
            {
                ChangeKind.Added => change.Item?.Source ?? change.Source,
                _ => change.Source,
            };
            var fromImport = source is not null && string.Equals(source.File, import.FileName, StringComparison.Ordinal);
            var done = applied.Contains(change.Id);
            return new ReviewRow(
                change,
                change.Kind switch { ChangeKind.Added => "new", ChangeKind.Removed => "removed", _ => "changed" },
                flags,
                done,
                Preselected: !done && !change.IsBlocked && flags.Count == 0,
                source,
                HasPreview: fromImport && (isPdf ? source!.Page is not null && source.Row is not null : source!.Row is not null));
        }).ToList();
        Selected = Rows.Where(r => r.Preselected).Select(r => r.Change.Id).ToHashSet(StringComparer.Ordinal);
        return true;
    }

    /// <summary>
    /// The changes of this import that are in effect: applied, and not undone by a rollback that is itself in
    /// effect. A rolled-back change can be selected and applied again.
    /// </summary>
    private HashSet<string> AppliedChangeIds(long importId)
    {
        var applies = Store.ListApplies(importId);
        if (applies.Count == 0)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        IReadOnlyDictionary<string, JournalEntry> rolledBack;
        try
        {
            rolledBack = JournalHistory.ActiveRollbacks(imports.Journal(Workspace).Reverse().ToList());
        }
        catch (CatalogEngineException)
        {
            rolledBack = new Dictionary<string, JournalEntry>(); // the journal cannot be read: keep every apply as done
        }

        return applies.Where(a => !rolledBack.ContainsKey(a.JournalId)).SelectMany(a => a.ChangeIds).ToHashSet(StringComparer.Ordinal);
    }
}
