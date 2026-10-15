namespace CatalogEngine.Targets;

/// <summary>A selected change whose precondition does not hold against the target's current state.</summary>
/// <param name="ChangeId">The change that cannot be applied as computed.</param>
/// <param name="Key">Item key.</param>
/// <param name="Field">Item field path.</param>
/// <param name="Expected">What the change expected to find.</param>
/// <param name="Actual">What the target holds now.</param>
/// <param name="CanForce">Whether <see cref="ApplyOptions.Force"/> may override it.</param>
/// <param name="Reason">Human-readable explanation.</param>
public sealed record ApplyConflict(string ChangeId, string Key, string Field, string? Expected, string? Actual, bool CanForce, string Reason)
{
    public override string ToString() =>
        $"{Key} {Field}: {Reason} (expected {Expected ?? "nothing"}, found {Actual ?? "nothing"}){(CanForce ? string.Empty : " [cannot be forced]")}";
}

/// <summary>Thrown when the target diverged from what a change (or rollback) expects.</summary>
public sealed class ApplyConflictException : CatalogEngineException
{
    public ApplyConflictException(IReadOnlyList<ApplyConflict> conflicts, string operation)
        : base(BuildMessage(conflicts, operation))
    {
        Conflicts = conflicts;
    }

    public IReadOnlyList<ApplyConflict> Conflicts { get; }

    private static string BuildMessage(IReadOnlyList<ApplyConflict> conflicts, string operation)
    {
        var forceable = conflicts.All(c => c.CanForce);
        var hint = forceable
            ? "Re-run the diff against the current target, or use force to override."
            : "Some conflicts cannot be forced; re-run the diff against the current target.";
        return $"Refusing to {operation}: the target has diverged on {conflicts.Count} field(s). {hint}{Environment.NewLine}"
            + string.Join(Environment.NewLine, conflicts.Select(c => "  - " + c));
    }
}

/// <summary>The target changed between the engine's read and its write (lost-update protection).</summary>
public sealed class TargetConcurrencyException : CatalogEngineException
{
    public TargetConcurrencyException(string message)
        : base(message)
    {
    }
}
