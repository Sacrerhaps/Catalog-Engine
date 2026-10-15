using System.Text.Json;
using System.Text.Json.Serialization;

namespace CatalogEngine.Profiles;

/// <summary>A profile that cannot be used, with every reason at once.</summary>
public sealed class ProfileException : CatalogEngineException
{
    public ProfileException(string origin, IReadOnlyList<string> errors, Exception? inner = null)
        : base($"Profile {origin} is invalid:{Environment.NewLine}" + string.Join(Environment.NewLine, errors.Select(e => "  - " + e)), inner)
    {
        Origin = origin;
        Errors = errors;
    }

    public string Origin { get; }

    public IReadOnlyList<string> Errors { get; }
}

/// <summary>Loads and validates profile JSON.</summary>
/// <remarks>
/// Profiles are hand-written, so the loader is lenient about syntax (comments, trailing commas, property case)
/// and strict about meaning: an unknown property is an error, because a typo such as "headerRows" would otherwise
/// be ignored silently and the import would read the wrong rows.
/// </remarks>
public static class ProfileLoader
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    public static CatalogProfile Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new CatalogEngineException($"Profile not found: {path}");
        }

        return Parse(File.ReadAllText(path), Path.GetFileName(path));
    }

    /// <exception cref="ProfileException">Invalid JSON or invalid settings.</exception>
    public static CatalogProfile Parse(string json, string origin = "(inline)")
    {
        CatalogProfile? profile;
        try
        {
            profile = JsonSerializer.Deserialize<CatalogProfile>(json, Options);
        }
        catch (JsonException ex)
        {
            throw new ProfileException(origin, [Explain(ex)], ex);
        }
        catch (NotSupportedException ex)
        {
            throw new ProfileException(origin, ["\"kind\" is required: \"tabular\" or \"pdf\"."], ex);
        }

        if (profile is null)
        {
            throw new ProfileException(origin, ["the document is empty."]);
        }

        var errors = profile.Validate();
        if (errors.Count > 0)
        {
            throw new ProfileException(origin, errors);
        }

        return profile;
    }

    public static string Serialize(CatalogProfile profile) => JsonSerializer.Serialize(profile, Options);

    private static string Explain(JsonException ex)
    {
        var where = ex.Path is null ? string.Empty : $" at {ex.Path}";
        return ex.Message.Contains("discriminator", StringComparison.OrdinalIgnoreCase)
            ? $"\"kind\" must be \"tabular\" or \"pdf\"{where}."
            : $"{ex.Message}";
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            AllowOutOfOrderMetadataProperties = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,

            // "transforms": null must be an error, not a NullReferenceException in validation.
            RespectNullableAnnotations = true,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
