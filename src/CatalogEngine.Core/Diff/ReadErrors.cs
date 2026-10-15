using System.Globalization;
using System.Text;

namespace CatalogEngine.Diff;

/// <summary>Refusal of snapshots whose read reported errors, shared by the differ and the applier.</summary>
internal static class ReadErrors
{
    private const int Shown = 20;

    /// <exception cref="CatalogEngineException">Either list is not empty.</exception>
    public static void ThrowIfAny(string operation, IReadOnlyList<Problem> oldErrors, IReadOnlyList<Problem> newErrors)
    {
        if (oldErrors.Count == 0 && newErrors.Count == 0)
        {
            return;
        }

        var sides = new List<string>();
        if (oldErrors.Count > 0)
        {
            sides.Add($"the old snapshot has {oldErrors.Count}");
        }

        if (newErrors.Count > 0)
        {
            sides.Add($"the new snapshot has {newErrors.Count}");
        }

        var message = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"Refusing to {operation}: {string.Join(" and ", sides)} read error(s). ")
            .Append("A row the reader rejected is missing from its snapshot, so the diff would show it as removed or unchanged. ")
            .Append("Fix the source or the profile and read it again, or override explicitly (AllowSnapshotErrors; --allow-errors in the CLI).");

        var all = oldErrors.Select(p => ("old", p)).Concat(newErrors.Select(p => ("new", p))).ToList();
        foreach (var (side, problem) in all.Take(Shown))
        {
            message.AppendLine().Append(CultureInfo.InvariantCulture, $"  - {side}: {problem}");
        }

        if (all.Count > Shown)
        {
            message.AppendLine().Append(CultureInfo.InvariantCulture, $"  - ... and {all.Count - Shown} more");
        }

        throw new CatalogEngineException(message.ToString());
    }
}
