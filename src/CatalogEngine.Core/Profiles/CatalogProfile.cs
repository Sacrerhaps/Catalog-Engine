using System.Globalization;
using System.Text.Json.Serialization;
using CatalogEngine.Diff;

namespace CatalogEngine.Profiles;

/// <summary>
/// Describes how to read one supplier's price list. Profiles are JSON documents authored once per layout and
/// versioned, so a new edition of the same price list needs no code change.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(TabularProfile), TabularProfile.KindName)]
[JsonDerivedType(typeof(PdfProfile), PdfProfile.KindName)]
public abstract record CatalogProfile
{
    public const int CurrentVersion = 1;

    /// <summary>Wildcard key in <see cref="Transforms"/> that applies to every text field.</summary>
    public const string AllFields = "*";

    /// <summary>Profile format version; readers refuse versions newer than <see cref="CurrentVersion"/>.</summary>
    public int Version { get; init; } = CurrentVersion;

    /// <summary>Identifies the profile in snapshots and reports.</summary>
    public required string Name { get; init; }

    public string? Description { get; init; }

    /// <summary>ISO 4217 code for prices that carry no currency marker of their own.</summary>
    public required string Currency { get; init; }

    public DecimalStyle DecimalStyle { get; init; } = DecimalStyle.Auto;

    /// <summary>
    /// Plain spaces group thousands in prices ("1 250,00"). Off by default: in extracted text a space usually separates
    /// two numbers ("310 320"). No-break spaces always group, and a space-grouped amount always needs a decimal part.
    /// </summary>
    public bool SpaceThousands { get; init; }

    /// <summary>Culture for case transforms (e.g. "tr-TR" so "i" upper-cases to "İ"); invariant when omitted.</summary>
    public string? Culture { get; init; }

    /// <summary>Regular expressions on the raw code; matching rows are skipped (subtotals, "TOTAL" lines...).</summary>
    public IReadOnlyList<string> Skip { get; init; } = [];

    /// <summary>Values stamped on every item, keyed by text field path ("series", "attr:Brand").</summary>
    public IReadOnlyDictionary<string, string> Defaults { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// Text transforms per field path ("code", "name", "attr:Color") or "*" for all, applied in order.
    /// Known transforms: trim, uppercase, lowercase, collapse-spaces.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Transforms { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>The discriminator value ("tabular" or "pdf").</summary>
    [JsonIgnore]
    public abstract string Kind { get; }

    /// <summary>Culture used by case transforms.</summary>
    public CultureInfo GetCulture() => Culture is null ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo(Culture, predefinedOnly: true);

    /// <summary>All validation errors; empty when the profile is usable.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        ValidateCommon(errors);
        ValidateKind(errors);
        return errors;
    }

    protected abstract void ValidateKind(List<string> errors);

    private void ValidateCommon(List<string> errors)
    {
        if (Version < 1 || Version > CurrentVersion)
        {
            errors.Add($"version {Version} is not supported (this build reads up to {CurrentVersion}).");
        }

        if (string.IsNullOrWhiteSpace(Name))
        {
            errors.Add("name is required.");
        }

        if (string.IsNullOrWhiteSpace(Currency) || Currency.Trim().Length != 3 || !Currency.Trim().All(char.IsAsciiLetter))
        {
            errors.Add($"currency '{Currency}' must be a three-letter ISO 4217 code.");
        }

        if (Culture is not null)
        {
            try
            {
                _ = CultureInfo.GetCultureInfo(Culture, predefinedOnly: true);
            }
            catch (CultureNotFoundException)
            {
                errors.Add($"culture '{Culture}' is unknown.");
            }
        }

        ProfileRegex.Validate(Skip, "skip", errors);

        foreach (var field in Defaults.Keys.Where(f => !ItemField.IsTextField(f)))
        {
            errors.Add($"defaults: '{field}' is not a text field (use series, name, type or attr:<name>).");
        }

        foreach (var field in Defaults.Where(d => d.Value is null).Select(d => d.Key))
        {
            errors.Add($"defaults: '{field}' is null; give it a text or leave it out.");
        }

        foreach (var (field, transforms) in Transforms)
        {
            if (field != AllFields && field != ItemField.Code && !ItemField.IsTextField(field))
            {
                errors.Add($"transforms: '{field}' is not a text field.");
            }

            // JSON null is not checked by the serializer inside maps and lists, so a hand-written null lands here.
            if (transforms is null)
            {
                errors.Add($"transforms: '{field}' is null; give it a list such as [\"trim\"] or leave it out.");
                continue;
            }

            foreach (var transform in transforms.Where(t => t is null || !TextTransforms.IsKnown(t)))
            {
                errors.Add($"transforms: '{transform ?? "null"}' is unknown (known: {string.Join(", ", TextTransforms.Known)}).");
            }
        }
    }
}
