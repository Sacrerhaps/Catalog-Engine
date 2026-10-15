using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CatalogEngine.Diff;

public enum ChangeKind
{
    /// <summary>The key exists only in the new snapshot.</summary>
    Added,

    /// <summary>The key exists only in the old snapshot.</summary>
    Removed,

    /// <summary>The key exists in both; one field differs.</summary>
    Changed,
}

/// <summary>Review hints. They never change what a change does, except <see cref="KeyCollision"/>, which blocks it.</summary>
[Flags]
public enum ChangeFlags
{
    None = 0,

    /// <summary>A price moved by more than the configured threshold (percent, either direction).</summary>
    PriceJump = 1,

    /// <summary>A price point disappeared, or an added item has no price at all.</summary>
    PriceMissing = 2,

    /// <summary>A price is zero, which is almost always a reading error rather than a free product.</summary>
    SuspiciousZero = 4,

    /// <summary>The key is ambiguous (duplicated in a snapshot). The change cannot be applied until resolved.</summary>
    KeyCollision = 8,

    /// <summary>
    /// An added and a removed item whose keys differ only in separators ("NW01" and "NW 01"): probably one product
    /// whose code was reformatted. Keys stay strict, so applying both would replace the item; review them together.
    /// </summary>
    LikelyRename = 16,
}

/// <summary>
/// One reviewable unit of difference: a whole item added or removed, or one field of an existing item changed.
/// </summary>
/// <remarks>
/// <see cref="Id"/> is a hash of key, field, old value and new value. The same difference therefore has the same id
/// every time the diff is computed, which lets an admin UI keep a selection across re-runs and lets the applier
/// detect a change file that was edited after the diff.
/// </remarks>
public sealed record Change
{
    public required string Id { get; init; }

    public required ChangeKind Kind { get; init; }

    public required string Key { get; init; }

    /// <summary>An <see cref="ItemField"/> path; <c>item</c> for added/removed items and collisions.</summary>
    public required string Field { get; init; }

    /// <summary>Canonical old value for field changes; a description of the candidates for collisions.</summary>
    public string? Old { get; init; }

    /// <summary>Canonical new value for field changes; a description of the candidates for collisions.</summary>
    public string? New { get; init; }

    /// <summary>The complete item: the new one for <see cref="ChangeKind.Added"/>, the old one for removals.</summary>
    public CatalogItem? Item { get; init; }

    /// <summary>Where the new value comes from (for removals: where the removed item came from).</summary>
    public SourceRef? Source { get; init; }

    public ChangeFlags Flags { get; init; }

    public string? Note { get; init; }

    /// <summary>New minus old, for price changes where both values exist.</summary>
    public decimal? Delta => TryGetPrices(out var oldPrice, out var newPrice) ? newPrice - oldPrice : null;

    /// <summary>Relative price change in percent, rounded to two decimals; null when the old price is zero.</summary>
    public decimal? DeltaPercent =>
        TryGetPrices(out var oldPrice, out var newPrice) && oldPrice != 0
            ? Math.Round((newPrice - oldPrice) / oldPrice * 100m, 2, MidpointRounding.AwayFromZero)
            : null;

    [JsonIgnore]
    public bool IsBlocked => Flags.HasFlag(ChangeFlags.KeyCollision);

    [JsonIgnore]
    public bool IsItemLevel => Field == ItemField.Item;

    public static Change Added(CatalogItem item, ChangeFlags flags = ChangeFlags.None, string? note = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new Change
        {
            Id = ComputeId(item.Key, ItemField.Item, null, item.ContentFingerprint()),
            Kind = ChangeKind.Added,
            Key = item.Key,
            Field = ItemField.Item,
            Item = item,
            Source = item.Source,
            Flags = flags,
            Note = note,
        };
    }

    public static Change Removed(CatalogItem item, ChangeFlags flags = ChangeFlags.None, string? note = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new Change
        {
            Id = ComputeId(item.Key, ItemField.Item, item.ContentFingerprint(), null),
            Kind = ChangeKind.Removed,
            Key = item.Key,
            Field = ItemField.Item,
            Item = item,
            Source = item.Source,
            Flags = flags,
            Note = note,
        };
    }

    public static Change FieldChanged(
        string key,
        string field,
        string? oldValue,
        string? newValue,
        SourceRef? source,
        ChangeFlags flags = ChangeFlags.None,
        string? note = null)
    {
        if (!ItemField.IsValid(field) || field == ItemField.Item)
        {
            throw new ArgumentException($"'{field}' is not a field that can change.", nameof(field));
        }

        return new Change
        {
            Id = ComputeId(key, field, oldValue, newValue),
            Kind = ChangeKind.Changed,
            Key = key,
            Field = field,
            Old = oldValue,
            New = newValue,
            Source = source,
            Flags = flags,
            Note = note,
        };
    }

    internal static Change Collision(string key, ChangeKind kind, string? oldCandidates, string? newCandidates, string note) =>
        new()
        {
            Id = ComputeId(key, ItemField.Item, oldCandidates, newCandidates),
            Kind = kind,
            Key = key,
            Field = ItemField.Item,
            Old = oldCandidates,
            New = newCandidates,
            Flags = ChangeFlags.KeyCollision,
            Note = note,
        };

    /// <summary>Recomputes the id from the change's content; differs from <see cref="Id"/> if the change was edited.</summary>
    public string ComputeId() =>
        IsItemLevel && !IsBlocked
            ? ComputeId(
                Key,
                Field,
                Kind == ChangeKind.Removed ? Item?.ContentFingerprint() : null,
                Kind == ChangeKind.Added ? Item?.ContentFingerprint() : null)
            : ComputeId(Key, Field, Old, New);

    /// <summary>Stable id: first 16 hex characters of SHA-256 over an unambiguous encoding of the inputs.</summary>
    public static string ComputeId(string key, string field, string? oldToken, string? newToken)
    {
        // A JSON array keeps null distinct from "" and makes delimiter collisions impossible.
        var payload = JsonSerializer.SerializeToUtf8Bytes(new[] { key, field, oldToken, newToken });
        return Convert.ToHexStringLower(SHA256.HashData(payload))[..16];
    }

    private bool TryGetPrices(out decimal oldPrice, out decimal newPrice)
    {
        oldPrice = 0;
        newPrice = 0;
        return Kind == ChangeKind.Changed
            && ItemField.IsPrice(Field, out _)
            && decimal.TryParse(Old, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out oldPrice)
            && decimal.TryParse(New, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out newPrice);
    }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append(CultureInfo.InvariantCulture, $"Id = {Id}, Kind = {Kind}, Key = {Key}, Field = {Field}, Old = {Old}, New = {New}, Flags = {Flags}");
        return true;
    }
}
