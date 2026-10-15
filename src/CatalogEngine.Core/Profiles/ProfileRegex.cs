using System.Text.RegularExpressions;

namespace CatalogEngine.Profiles;

/// <summary>Creates regular expressions from profile text with consistent options.</summary>
public static class ProfileRegex
{
    /// <summary>
    /// Profiles are data, not code: a timeout keeps a careless pattern from hanging an import on a long line.
    /// </summary>
    public static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    /// <summary>Culture-invariant regex with <see cref="MatchTimeout"/>. Use inline flags such as (?i) for options.</summary>
    public static Regex Create(string pattern) => new(pattern, RegexOptions.CultureInvariant, MatchTimeout);

    internal static Regex? TryCreate(string? pattern, string where, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            errors.Add($"{where} is required.");
            return null;
        }

        try
        {
            return Create(pattern);
        }
        catch (ArgumentException ex)
        {
            errors.Add($"{where}: invalid regular expression ({ex.Message}).");
            return null;
        }
    }

    internal static void Validate(IEnumerable<string> patterns, string where, List<string> errors)
    {
        foreach (var pattern in patterns)
        {
            TryCreate(pattern, where, errors);
        }
    }
}
