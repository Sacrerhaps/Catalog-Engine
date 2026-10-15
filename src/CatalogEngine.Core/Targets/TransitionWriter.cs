namespace CatalogEngine.Targets;

/// <summary>Compare-and-swap of journaled item states, shared by the reference targets.</summary>
internal static class TransitionWriter
{
    public static void Apply(Dictionary<string, CatalogItem> items, JournalEntry entry)
    {
        foreach (var transition in entry.Items)
        {
            var stored = items.GetValueOrDefault(transition.Key);
            if (!Equals(stored, transition.Before))
            {
                throw new TargetConcurrencyException(
                    $"'{transition.Key}' changed after it was read; nothing was written. Retry the operation.");
            }
        }

        foreach (var transition in entry.Items)
        {
            if (transition.After is null)
            {
                items.Remove(transition.Key);
            }
            else
            {
                items[transition.Key] = transition.After;
            }
        }
    }

    /// <summary>
    /// The catalog's source file list after <paramref name="entry"/>: the entry's recorded difference
    /// (<see cref="JournalEntry.CatalogSourceFilesBefore"/> to <see cref="JournalEntry.CatalogSourceFilesAfter"/>) applied
    /// to the stored list. Applying the difference rather than copying the "after" list keeps a file another writer
    /// added in the meantime. Entries without a recorded list add their <see cref="JournalEntry.SourceFiles"/>.
    /// </summary>
    public static IReadOnlyList<SourceFile> ApplySourceFiles(IReadOnlyList<SourceFile> stored, JournalEntry entry) =>
        entry.CatalogSourceFilesBefore is { } before && entry.CatalogSourceFilesAfter is { } after
            ? ApplySourceFileDelta(stored, removed: Except(before, after), added: Except(after, before))
            : MergeSourceFiles(stored, entry.SourceFiles);

    public static IReadOnlyList<SourceFile> MergeSourceFiles(IReadOnlyList<SourceFile> existing, IReadOnlyList<SourceFile> added) =>
        existing.Concat(added).DistinctBy(Identity).ToList();

    public static IReadOnlyList<SourceFile> ApplySourceFileDelta(IReadOnlyList<SourceFile> current, IReadOnlyList<SourceFile> removed, IReadOnlyList<SourceFile> added)
    {
        var gone = removed.Select(Identity).ToHashSet();
        return MergeSourceFiles(current.Where(f => !gone.Contains(Identity(f))).ToList(), added);
    }

    /// <summary>Files of <paramref name="files"/> that are not in <paramref name="other"/>, by name and hash.</summary>
    public static IReadOnlyList<SourceFile> Except(IReadOnlyList<SourceFile> files, IReadOnlyList<SourceFile> other)
    {
        var known = other.Select(Identity).ToHashSet();
        return files.Where(f => !known.Contains(Identity(f))).ToList();
    }

    private static (string Name, string Sha256) Identity(SourceFile file) => (file.Name, file.Sha256);
}
