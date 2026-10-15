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

    public static IReadOnlyList<SourceFile> MergeSourceFiles(IReadOnlyList<SourceFile> existing, IReadOnlyList<SourceFile> added) =>
        existing.Concat(added).DistinctBy(f => (f.Name, f.Sha256)).ToList();
}
