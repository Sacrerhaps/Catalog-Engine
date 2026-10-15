using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using CatalogEngine.Diff;

namespace CatalogEngine;

/// <summary>
/// The JSON contract for snapshots, change sets and journal entries: camelCase, enums as strings, nulls omitted,
/// non-ASCII text kept readable (supplier names and Turkish product names should not turn into \u escapes).
/// A null where the model has no null (a list, an item's source) is invalid JSON rather than a later crash.
/// </summary>
public static class CatalogJson
{
    public static JsonSerializerOptions Options { get; } = Create(indented: true);

    /// <summary>Single-line variant used for JSON Lines journals.</summary>
    public static JsonSerializerOptions CompactOptions { get; } = Create(indented: false);

    public static string Serialize<T>(T value, bool indented = true) =>
        JsonSerializer.Serialize(value, indented ? Options : CompactOptions);

    public static T Deserialize<T>(string json, string? origin = null)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options)
                ?? throw new CatalogEngineException($"{origin ?? typeof(T).Name}: the document is empty.");
        }
        catch (JsonException ex)
        {
            throw new CatalogEngineException($"{origin ?? typeof(T).Name}: invalid JSON ({ex.Message})", ex);
        }
        catch (ArgumentException ex)
        {
            // Model invariants (normalized keys, non-negative prices...) surface as ArgumentException from setters.
            throw new CatalogEngineException($"{origin ?? typeof(T).Name}: {ex.Message}", ex);
        }
    }

    public static CatalogSnapshot ReadSnapshot(string path)
    {
        var snapshot = Deserialize<CatalogSnapshot>(ReadFile(path), Path.GetFileName(path));
        EnsureSupported(snapshot.SchemaVersion, CatalogSnapshot.CurrentSchemaVersion, path);
        return snapshot;
    }

    public static void WriteSnapshot(string path, CatalogSnapshot snapshot) => WriteFile(path, Serialize(snapshot));

    public static ChangeSet ReadChangeSet(string path)
    {
        var changeSet = Deserialize<ChangeSet>(ReadFile(path), Path.GetFileName(path));
        EnsureSupported(changeSet.SchemaVersion, ChangeSet.CurrentSchemaVersion, path);
        return changeSet;
    }

    public static void WriteChangeSet(string path, ChangeSet changeSet) => WriteFile(path, Serialize(changeSet));

    internal static void EnsureSupported(int actual, int supported, string origin)
    {
        if (actual < 1 || actual > supported)
        {
            throw new CatalogEngineException(
                $"{Path.GetFileName(origin)}: schema version {actual} is not supported (this build reads up to {supported}).");
        }
    }

    private static string ReadFile(string path)
    {
        if (!File.Exists(path))
        {
            throw new CatalogEngineException($"File not found: {path}");
        }

        return File.ReadAllText(path);
    }

    private static void WriteFile(string path, string content)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, content);
    }

    private static JsonSerializerOptions Create(bool indented)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = indented,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
            NumberHandling = JsonNumberHandling.Strict,
            RespectNullableAnnotations = true,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
