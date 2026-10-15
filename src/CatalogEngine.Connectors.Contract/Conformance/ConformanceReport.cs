using System.Globalization;
using System.Text;

namespace CatalogEngine.Connectors.Contract.Conformance;

public enum ConformanceOutcome
{
    Passed,
    Failed,

    /// <summary>Not run: an optional feature the store does not offer, or a check an earlier failure made meaningless.</summary>
    Skipped,
}

/// <summary>The result of one conformance check.</summary>
/// <param name="Name">Stable check name, e.g. <c>changes.atomic-conflict</c>.</param>
/// <param name="Outcome">Passed, failed or skipped.</param>
/// <param name="Detail">What was observed: the evidence for a pass, the reason for a failure or a skip.</param>
public sealed record ConformanceCheck(string Name, ConformanceOutcome Outcome, string Detail)
{
    public override string ToString() => $"{Outcome.ToString().ToUpperInvariant(),-7} {Name}: {Detail}";
}

/// <summary>Everything one conformance run found.</summary>
public sealed class ConformanceReport
{
    public ConformanceReport(Uri baseUri, IReadOnlyList<ConformanceCheck> checks)
    {
        BaseUri = baseUri ?? throw new ArgumentNullException(nameof(baseUri));
        Checks = checks ?? throw new ArgumentNullException(nameof(checks));
    }

    public Uri BaseUri { get; }

    public IReadOnlyList<ConformanceCheck> Checks { get; }

    /// <summary>True when no check failed (skipped checks do not fail a run).</summary>
    public bool Passed => Checks.All(c => c.Outcome != ConformanceOutcome.Failed);

    public IEnumerable<ConformanceCheck> Failures => Checks.Where(c => c.Outcome == ConformanceOutcome.Failed);

    /// <summary>The check named <paramref name="name"/>.</summary>
    /// <exception cref="KeyNotFoundException">No check has that name.</exception>
    public ConformanceCheck this[string name] =>
        Checks.FirstOrDefault(c => c.Name == name) ?? throw new KeyNotFoundException($"No conformance check is named '{name}'.");

    /// <exception cref="ConformanceException">A check failed.</exception>
    public void EnsureSuccess()
    {
        if (!Passed)
        {
            throw new ConformanceException(this);
        }
    }

    public override string ToString()
    {
        var builder = new StringBuilder();
        builder.Append("Catalog Target API v").Append(TargetApi.Version).Append(" conformance of ").Append(BaseUri).AppendLine();
        foreach (var check in Checks)
        {
            builder.AppendLine(check.ToString());
        }

        var count = (ConformanceOutcome outcome) => Checks.Count(c => c.Outcome == outcome);
        builder.Append(Passed ? "CONFORMS" : "DOES NOT CONFORM")
            .Append(CultureInfo.InvariantCulture, $": {count(ConformanceOutcome.Passed)} passed, {count(ConformanceOutcome.Failed)} failed, {count(ConformanceOutcome.Skipped)} skipped.");
        return builder.ToString();
    }
}

/// <summary>Thrown by <see cref="ConformanceReport.EnsureSuccess"/> when a target does not conform.</summary>
public sealed class ConformanceException : Exception
{
    public ConformanceException(ConformanceReport report)
        : base(BuildMessage(report))
    {
        Report = report;
    }

    public ConformanceReport Report { get; }

    private static string BuildMessage(ConformanceReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return $"{report.BaseUri} does not conform to the Catalog Target API v{TargetApi.Version}:{Environment.NewLine}"
            + string.Join(Environment.NewLine, report.Failures.Select(f => "  - " + f));
    }
}
