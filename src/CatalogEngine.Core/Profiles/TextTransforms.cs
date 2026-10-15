using System.Globalization;
using System.Text.RegularExpressions;

namespace CatalogEngine.Profiles;

/// <summary>The small, closed set of text clean-ups a profile may request.</summary>
public static partial class TextTransforms
{
    public const string Trim = "trim";
    public const string Uppercase = "uppercase";
    public const string Lowercase = "lowercase";
    public const string CollapseSpaces = "collapse-spaces";

    public static IReadOnlyList<string> Known { get; } = [Trim, Uppercase, Lowercase, CollapseSpaces];

    public static bool IsKnown(string? name) => name is not null && Known.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Applies <paramref name="transforms"/> in order. Case transforms use <paramref name="culture"/>.</summary>
    public static string? Apply(string? value, IEnumerable<string> transforms, CultureInfo? culture = null)
    {
        ArgumentNullException.ThrowIfNull(transforms);
        if (value is null)
        {
            return null;
        }

        culture ??= CultureInfo.InvariantCulture;
        foreach (var transform in transforms)
        {
            value = transform.ToLowerInvariant() switch
            {
                Trim => value.Trim(),
                Uppercase => value.ToUpper(culture),
                Lowercase => value.ToLower(culture),
                CollapseSpaces => Whitespace().Replace(value, " "),
                _ => throw new ArgumentException($"Unknown transform '{transform}'.", nameof(transforms)),
            };
        }

        return value;
    }

    /// <summary>Applies the profile's "*" transforms, then those configured for <paramref name="field"/>.</summary>
    public static string? Apply(CatalogProfile profile, string field, string? value)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var transforms = profile.Transforms.GetValueOrDefault(CatalogProfile.AllFields, [])
            .Concat(profile.Transforms.GetValueOrDefault(field, []));
        return Apply(value, transforms, profile.GetCulture());
    }

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();
}
