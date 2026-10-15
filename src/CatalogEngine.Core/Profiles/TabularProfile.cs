using System.Text.Json;
using System.Text.Json.Serialization;

namespace CatalogEngine.Profiles;

/// <summary>Profile for spreadsheets (.xlsx) and delimited text (.csv): a header row and a column map.</summary>
public sealed record TabularProfile : CatalogProfile
{
    public const string KindName = "tabular";

    [JsonIgnore]
    public override string Kind => KindName;

    /// <summary>Worksheet by name or 1-based index; the first sheet when omitted. Ignored for CSV.</summary>
    public SheetSelector? Sheet { get; init; }

    /// <summary>1-based row holding the column titles; data starts on the next row.</summary>
    public int HeaderRow { get; init; } = 1;

    public required TabularColumns Columns { get; init; }

    /// <summary>CSV field delimiter (one character, "\t" for tabs); detected when omitted.</summary>
    public string? Delimiter { get; init; }

    /// <summary>CSV text encoding name; UTF-8 when omitted.</summary>
    public string? Encoding { get; init; }

    protected override void ValidateKind(List<string> errors)
    {
        if (HeaderRow < 1)
        {
            errors.Add("headerRow must be 1 or greater.");
        }

        if (Sheet is { Index: < 1 })
        {
            errors.Add("sheet index must be 1 or greater.");
        }

        if (Columns is null)
        {
            errors.Add("columns is required.");
            return;
        }

        if (string.IsNullOrWhiteSpace(Columns.Code))
        {
            errors.Add("columns.code is required.");
        }

        if (Columns.Prices.Count == 0)
        {
            errors.Add("columns.prices must map at least one price point to a column.");
        }

        foreach (var (name, header) in Columns.Prices.Concat(Columns.Attributes))
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(header))
            {
                errors.Add($"columns: '{name}' must map to a column header.");
            }
        }

        if (Delimiter is not null && Delimiter.Length != 1)
        {
            errors.Add($"delimiter '{Delimiter}' must be a single character.");
        }

        if (Encoding is not null)
        {
            try
            {
                _ = GetEncoding();
            }
            catch (ArgumentException)
            {
                errors.Add($"encoding '{Encoding}' is unknown.");
            }
        }
    }

    /// <summary>The CSV encoding, including legacy code pages such as windows-1254 (Turkish).</summary>
    public System.Text.Encoding GetEncoding()
    {
        if (Encoding is null)
        {
            return new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }

        // Older supplier exports are often in Windows code pages, which .NET only knows after this registration.
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        return System.Text.Encoding.GetEncoding(Encoding);
    }
}

/// <summary>Maps item fields to column headers (matched case-insensitively after trimming).</summary>
public sealed record TabularColumns
{
    public required string Code { get; init; }

    public string? Name { get; init; }

    public string? Series { get; init; }

    public string? Type { get; init; }

    /// <summary>Price point name → column header, e.g. { "List": "PRICE (USD)" }.</summary>
    public IReadOnlyDictionary<string, string> Prices { get; init; } = new Dictionary<string, string>();

    /// <summary>Attribute name → column header, e.g. { "Color": "COLOR" }.</summary>
    public IReadOnlyDictionary<string, string> Attributes { get; init; } = new Dictionary<string, string>();
}

/// <summary>A worksheet chosen by name or by 1-based index. In JSON: <c>"Prices"</c> or <c>2</c>.</summary>
[JsonConverter(typeof(SheetSelectorJsonConverter))]
public readonly record struct SheetSelector
{
    private SheetSelector(string? name, int? index)
    {
        Name = name;
        Index = index;
    }

    public string? Name { get; }

    public int? Index { get; }

    public static SheetSelector ByName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new SheetSelector(name, null);
    }

    public static SheetSelector ByIndex(int index) => new(null, index);

    public override string ToString() => Name ?? $"#{Index}";
}

internal sealed class SheetSelectorJsonConverter : JsonConverter<SheetSelector>
{
    public override SheetSelector Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.String when !string.IsNullOrWhiteSpace(reader.GetString()) => SheetSelector.ByName(reader.GetString()!),
            JsonTokenType.Number when reader.TryGetInt32(out var index) => SheetSelector.ByIndex(index),
            _ => throw new JsonException("sheet must be a sheet name or a 1-based sheet index."),
        };

    public override void Write(Utf8JsonWriter writer, SheetSelector value, JsonSerializerOptions options)
    {
        if (value.Name is { } name)
        {
            writer.WriteStringValue(name);
        }
        else
        {
            writer.WriteNumberValue(value.Index ?? 1);
        }
    }
}
