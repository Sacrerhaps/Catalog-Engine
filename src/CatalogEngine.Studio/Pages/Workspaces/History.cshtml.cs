using System.Globalization;
using CatalogEngine.Studio.Infrastructure;
using CatalogEngine.Targets;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace CatalogEngine.Studio.Pages.Workspaces;

/// <summary>The workspace's journal, newest first, with rollback; and one entry in detail.</summary>
public sealed class HistoryModel(StudioStore store, ImportService imports, IStringLocalizer<SharedResource> t) : WorkspacePageModel(store, t)
{
    protected override string Section => "history";

    public IReadOnlyList<JournalEntry> Entries { get; private set; } = [];

    public IReadOnlyDictionary<string, JournalEntry> RolledBackBy { get; private set; } = new Dictionary<string, JournalEntry>();

    public IReadOnlyDictionary<string, long> ImportOf { get; private set; } = new Dictionary<string, long>();

    /// <summary>The entry shown in detail, when one is asked for.</summary>
    public JournalEntry? Shown { get; private set; }

    public string? Error { get; private set; }

    public IReadOnlyList<ApplyConflict> Conflicts { get; private set; } = [];

    public IActionResult OnGet(long wid, string? jid)
    {
        if (!TryLoad(wid))
        {
            return NotFound();
        }

        if (!Fill())
        {
            return Page();
        }

        if (jid is not null)
        {
            Shown = Entries.FirstOrDefault(e => e.Id == jid);
            if (Shown is null)
            {
                return NotFound();
            }
        }

        return Page();
    }

    public IActionResult OnPostRollback(long wid, string journalId)
    {
        if (!TryLoad(wid))
        {
            return NotFound();
        }

        try
        {
            var entry = imports.Rollback(Workspace, journalId, Actor);
            Flash(T["Rolled back {0}: {1} change(s) reverted. Journal entry {2}.", journalId, entry.Changes.Count, entry.Id]);
            return Redirect(string.Create(CultureInfo.InvariantCulture, $"/w/{wid}/history"));
        }
        catch (ApplyConflictException ex)
        {
            Conflicts = ex.Conflicts;
            Error = T["Nothing was rolled back: these values were changed after the entry was applied, and a rollback never overwrites later edits."];
        }
        catch (CatalogEngineException ex)
        {
            Error = T["Nothing was rolled back: {0}", ex.Message];
        }

        Fill();
        return Page();
    }

    private bool Fill()
    {
        try
        {
            Entries = imports.Journal(Workspace);
            RolledBackBy = JournalHistory.ActiveRollbacks(Entries.Reverse().ToList());
            ImportOf = Store.ImportsByJournalId(Workspace.Id);
            return true;
        }
        catch (CatalogEngineException ex)
        {
            Error = ex.Message;
            return false;
        }
    }
}
