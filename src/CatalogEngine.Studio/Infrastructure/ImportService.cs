using CatalogEngine.Diff;
using CatalogEngine.Profiles;
using CatalogEngine.Readers;
using CatalogEngine.Reading;
using CatalogEngine.Targets;

namespace CatalogEngine.Studio.Infrastructure;

/// <summary>
/// The import flow as Studio runs it, on top of the engine's own API: read a file with a profile, compare the read
/// with the store, apply a reviewed selection, roll a journal entry back.
/// </summary>
public sealed class ImportService(StudioStore store, WorkspaceTargets targets, TimeProvider time)
{
    /// <summary>Reads <paramref name="content"/> with <paramref name="profile"/> and keeps the result as a new import.</summary>
    /// <exception cref="CatalogEngineException">The profile is invalid or does not fit the file, or the file is unreadable.</exception>
    public ImportRecord Read(Workspace workspace, StoredProfile profile, string fileName, byte[] content, string actor)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(content);
        var name = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(name) || content.Length == 0)
        {
            throw new CatalogEngineException("The file is empty.");
        }

        var parsed = ProfileLoader.Parse(profile.Json, profile.Name);
        var reader = ReaderFactory.Create(parsed, name);
        var result = reader.Read(SourceDocument.FromBytes(content, name), parsed);
        var snapshot = result.Snapshot;

        var now = time.GetUtcNow();
        var file = store.SaveFile(workspace.Id, name, content, now);
        var record = new ImportRecord
        {
            Id = 0,
            WorkspaceId = workspace.Id,
            FileId = file.Id,
            FileName = file.Name,
            ProfileId = profile.Id,
            ProfileName = profile.Name,
            ProfileJson = profile.Json,
            SnapshotJson = CatalogJson.Serialize(snapshot, indented: false),
            ItemCount = snapshot.Items.Count,
            ErrorCount = snapshot.Problems.Count(p => p.Severity == ProblemSeverity.Error),
            BlockingErrorCount = snapshot.FindBlockingErrors().Count,
            WarningCount = snapshot.Problems.Count(p => p.Severity == ProblemSeverity.Warning),
            Status = ImportStatus.Read,
            CreatedUtc = now,
            CreatedBy = actor,
        };
        return record with { Id = store.AddImport(record) };
    }

    public static CatalogSnapshot Snapshot(ImportRecord import) => CatalogJson.Deserialize<CatalogSnapshot>(import.SnapshotJson, "import snapshot");

    public static ChangeSet? Changes(ImportRecord import) =>
        import.ChangeSetJson is null ? null : CatalogJson.Deserialize<ChangeSet>(import.ChangeSetJson, "import change set");

    /// <summary>Compares the import's read with the store's current catalog and keeps the change set for review.</summary>
    /// <exception cref="CatalogEngineException">The read has errors that stop a comparison, or the store cannot be read.</exception>
    public ChangeSet Compare(Workspace workspace, ImportRecord import)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(import);
        var snapshot = Snapshot(import);
        if (snapshot.FindBlockingErrors().Count > 0)
        {
            throw new CatalogEngineException("The read has errors: rows may be missing, and a missing row would look like a removed product. Fix the file or the profile and read it again.");
        }

        var current = targets.Open(workspace).GetSnapshot();
        var changes = CatalogDiffer.Compare(current, snapshot, new DiffOptions { PriceJumpThresholdPercent = workspace.PriceJumpPercent }, time);
        store.SaveComparison(import.Id, CatalogJson.Serialize(changes, indented: false), time.GetUtcNow());
        return changes;
    }

    /// <summary>Applies the selected changes of the import's review to the store and records the journal entry.</summary>
    /// <exception cref="ApplyConflictException">The store no longer holds the values the review was computed against.</exception>
    /// <exception cref="CatalogEngineException">The selection cannot be applied (blocked, part of a currency change, nothing selected...).</exception>
    public JournalEntry Apply(Workspace workspace, ImportRecord import, IReadOnlyCollection<string> changeIds, string actor)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(import);
        ArgumentNullException.ThrowIfNull(changeIds);
        var changes = Changes(import) ?? throw new CatalogEngineException("Compare the import with the store first.");
        if (changeIds.Count == 0)
        {
            throw new CatalogEngineException("Nothing to apply: no change is selected.");
        }

        var entry = new ChangeApplier(time).Apply(targets.Open(workspace), changes, changeIds, actor);
        store.RecordApply(import.Id, entry);
        return entry;
    }

    /// <summary>Applies the exact inverse of a journal entry.</summary>
    public JournalEntry Rollback(Workspace workspace, string journalId, string actor)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        return new ChangeApplier(time).Rollback(targets.Open(workspace), journalId, actor);
    }

    /// <summary>The workspace's journal, newest first.</summary>
    public IReadOnlyList<JournalEntry> Journal(Workspace workspace) => targets.Open(workspace).GetJournal().Reverse().ToList();
}
