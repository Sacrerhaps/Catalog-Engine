using System.Globalization;

namespace CatalogEngine.Diff;

/// <summary>
/// Field paths used by changes, journals and profiles: <c>item</c>, <c>code</c>, <c>series</c>, <c>name</c>,
/// <c>type</c>, <c>currency</c>, <c>attr:&lt;name&gt;</c> and <c>price:&lt;point&gt;</c>.
/// </summary>
/// <remarks>
/// Values are exchanged as canonical strings (prices via <see cref="Money.ToCanonicalString"/>) so a field change
/// can be hashed, journaled and compared without caring about the field's type.
/// </remarks>
public static class ItemField
{
    /// <summary>The whole item; used by added and removed changes.</summary>
    public const string Item = "item";
    public const string Code = "code";
    public const string Series = "series";
    public const string Name = "name";
    public const string Type = "type";
    public const string Currency = "currency";
    public const string AttributePrefix = "attr:";
    public const string PricePrefix = "price:";

    public static string Price(string point)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(point);
        return PricePrefix + point.Trim();
    }

    public static string Attribute(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return AttributePrefix + name.Trim();
    }

    public static bool IsPrice(string field, out string point) => TryStrip(field, PricePrefix, out point);

    public static bool IsAttribute(string field, out string name) => TryStrip(field, AttributePrefix, out name);

    /// <summary>True for any field a change may target.</summary>
    public static bool IsValid(string? field) =>
        field is Item or Code or Series or Name or Type or Currency
        || (field is not null && (IsPrice(field, out _) || IsAttribute(field, out _)));

    /// <summary>True for free-text fields that a profile may fill from a header line.</summary>
    public static bool IsTextField(string? field) =>
        field is Series or Name or Type || (field is not null && IsAttribute(field, out _));

    /// <summary>Reads a field as canonical text; null when the item has no value for it.</summary>
    public static string? Read(CatalogItem item, string field)
    {
        ArgumentNullException.ThrowIfNull(item);
        return field switch
        {
            Code => item.Code,
            Series => item.Series,
            Name => item.Name,
            Type => item.Type,
            Currency => item.Currency,
            _ when IsPrice(field, out var point) => item.Prices.TryGetValue(point, out var amount) ? Money.ToCanonicalString(amount) : null,
            _ when IsAttribute(field, out var name) => item.Attributes.GetValueOrDefault(name),
            _ => throw new ArgumentException($"'{field}' is not a readable item field.", nameof(field)),
        };
    }

    /// <summary>Returns a copy of <paramref name="item"/> with one field set; null removes optional values.</summary>
    public static CatalogItem Write(CatalogItem item, string field, string? value)
    {
        ArgumentNullException.ThrowIfNull(item);
        switch (field)
        {
            case Code:
                return item with { Code = value ?? throw new ArgumentException("Code cannot be removed.", nameof(value)) };
            case Series:
                return item with { Series = value };
            case Name:
                return item with { Name = value };
            case Type:
                return item with { Type = value };
            case Currency:
                return item with { Currency = value ?? throw new ArgumentException("Currency cannot be removed.", nameof(value)) };
        }

        if (IsPrice(field, out var point))
        {
            var prices = new Dictionary<string, decimal>(item.Prices, StringComparer.Ordinal);
            if (value is null)
            {
                prices.Remove(point);
            }
            else
            {
                prices[point] = decimal.Parse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
            }

            return item with { Prices = prices };
        }

        if (IsAttribute(field, out var name))
        {
            var attributes = new Dictionary<string, string>(item.Attributes, StringComparer.Ordinal);
            if (value is null)
            {
                attributes.Remove(name);
            }
            else
            {
                attributes[name] = value;
            }

            return item with { Attributes = attributes };
        }

        throw new ArgumentException($"'{field}' is not a writable item field.", nameof(field));
    }

    /// <summary>Presentation order: whole item, identity, descriptive text, attributes, prices.</summary>
    internal static int Rank(string field) => field switch
    {
        Item => 0,
        Code => 1,
        Series => 2,
        Name => 3,
        Type => 4,
        Currency => 5,
        _ when field.StartsWith(AttributePrefix, StringComparison.Ordinal) => 6,
        _ when field.StartsWith(PricePrefix, StringComparison.Ordinal) => 7,
        _ => 8,
    };

    private static bool TryStrip(string field, string prefix, out string name)
    {
        if (field.StartsWith(prefix, StringComparison.Ordinal) && field.Length > prefix.Length)
        {
            name = field[prefix.Length..];
            return true;
        }

        name = string.Empty;
        return false;
    }
}
