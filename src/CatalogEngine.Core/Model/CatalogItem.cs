using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CatalogEngine;

/// <summary>
/// One product (or product variant) as published by a supplier, normalized and with provenance.
/// </summary>
/// <remarks>
/// Immutable on purpose: a snapshot is evidence of what a price list said at a point in time, and the diff, the
/// journal and rollback all rely on old values never changing underneath them. Attributes and prices are stored in
/// ordinally sorted dictionaries so serialization and hashing are deterministic.
/// </remarks>
public sealed record CatalogItem
{
    private readonly string _key = "";
    private readonly string _code = "";
    private readonly string _currency = "";
    private readonly string? _series;
    private readonly string? _name;
    private readonly string? _type;
    private readonly ImmutableSortedDictionary<string, string> _attributes = ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);
    private readonly ImmutableSortedDictionary<string, decimal> _prices = ImmutableSortedDictionary.Create<string, decimal>(StringComparer.Ordinal);

    /// <summary>Identity across price lists; must be in <see cref="CatalogKey"/> normalized form.</summary>
    public required string Key
    {
        get => _key;
        init => _key = CatalogKey.IsNormalized(value)
            ? value
            : throw new ArgumentException($"Key '{value}' is not normalized; use CatalogKey.Normalize.", nameof(Key));
    }

    /// <summary>The code as printed by the supplier (trimmed, otherwise verbatim).</summary>
    public required string Code
    {
        get => _code;
        init => _code = string.IsNullOrWhiteSpace(value)
            ? throw new ArgumentException("Code must not be empty.", nameof(Code))
            : value.Trim();
    }

    public string? Series { get => _series; init => _series = Clean(value); }

    public string? Name { get => _name; init => _name = Clean(value); }

    public string? Type { get => _type; init => _type = Clean(value); }

    /// <summary>Free-form properties (color, material, dimensions...). Empty values are dropped.</summary>
    public IReadOnlyDictionary<string, string> Attributes
    {
        get => _attributes;
        init => _attributes = NormalizeAttributes(value);
    }

    /// <summary>Named price points ("List", "A", "Leather"...). Values are canonical decimals, never negative.</summary>
    public IReadOnlyDictionary<string, decimal> Prices
    {
        get => _prices;
        init => _prices = NormalizePrices(value);
    }

    /// <summary>ISO 4217 code (upper case) all <see cref="Prices"/> are expressed in.</summary>
    public required string Currency
    {
        get => _currency;
        init => _currency = string.IsNullOrWhiteSpace(value)
            ? throw new ArgumentException("Currency must not be empty.", nameof(Currency))
            : value.Trim().ToUpperInvariant();
    }

    public required SourceRef Source { get; init; }

    /// <summary>Creates an item whose key is derived from <paramref name="code"/>.</summary>
    public static CatalogItem Create(
        string code,
        string currency,
        SourceRef source,
        IReadOnlyDictionary<string, decimal>? prices = null,
        string? name = null,
        string? series = null,
        string? type = null,
        IReadOnlyDictionary<string, string>? attributes = null) =>
        new()
        {
            Key = CatalogKey.Normalize(code),
            Code = code,
            Currency = currency,
            Source = source,
            Prices = prices ?? ImmutableSortedDictionary<string, decimal>.Empty,
            Name = name,
            Series = series,
            Type = type,
            Attributes = attributes ?? ImmutableSortedDictionary<string, string>.Empty,
        };

    /// <summary>True when both items describe the same product data, ignoring provenance.</summary>
    public bool ContentEquals(CatalogItem? other) =>
        other is not null && Equals(this with { Source = other.Source }, other);

    /// <summary>
    /// SHA-256 of the item's content (provenance excluded), so the same product read from a different page or a
    /// renamed file keeps the same fingerprint.
    /// </summary>
    public string ContentFingerprint()
    {
        var content = new
        {
            key = Key,
            code = Code,
            series = Series,
            name = Name,
            type = Type,
            currency = Currency,
            attributes = Attributes,
            prices = Prices.ToDictionary(p => p.Key, p => Money.ToCanonicalString(p.Value), StringComparer.Ordinal),
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(content);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    public bool Equals(CatalogItem? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return other is not null
            && _key == other._key
            && _code == other._code
            && _currency == other._currency
            && Series == other.Series
            && Name == other.Name
            && Type == other.Type
            && Source == other.Source
            && _attributes.SequenceEqual(other._attributes)
            && _prices.SequenceEqual(other._prices);
    }

    public override int GetHashCode() => HashCode.Combine(_key, _code, _currency, Name, _prices.Count, _attributes.Count);

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append(CultureInfo.InvariantCulture, $"Key = {Key}, Code = {Code}, Name = {Name}, Currency = {Currency}, Prices = [");
        builder.AppendJoin(", ", Prices.Select(p => $"{p.Key}: {Money.ToCanonicalString(p.Value)}"));
        builder.Append("], Source = ").Append(Source);
        return true;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static ImmutableSortedDictionary<string, string> NormalizeAttributes(IReadOnlyDictionary<string, string>? value)
    {
        var builder = ImmutableSortedDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (var (name, text) in value ?? ImmutableSortedDictionary<string, string>.Empty)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("Attribute names must not be empty.", nameof(Attributes));
            }

            if (!string.IsNullOrWhiteSpace(text))
            {
                builder[name.Trim()] = text.Trim();
            }
        }

        return builder.ToImmutable();
    }

    private static ImmutableSortedDictionary<string, decimal> NormalizePrices(IReadOnlyDictionary<string, decimal>? value)
    {
        var builder = ImmutableSortedDictionary.CreateBuilder<string, decimal>(StringComparer.Ordinal);
        foreach (var (point, amount) in value ?? ImmutableSortedDictionary<string, decimal>.Empty)
        {
            if (string.IsNullOrWhiteSpace(point))
            {
                throw new ArgumentException("Price point names must not be empty.", nameof(Prices));
            }

            if (amount < 0)
            {
                throw new ArgumentException($"Price '{point}' must not be negative ({amount}).", nameof(Prices));
            }

            builder[point.Trim()] = Money.Canonicalize(amount);
        }

        return builder.ToImmutable();
    }
}
