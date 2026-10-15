using System.Globalization;

namespace CatalogEngine.Diff;

/// <summary>
/// The review flags a change must carry, derived from its content, the change set's price jump threshold and the
/// target's locks the change set records (<see cref="SnapshotInfo.Locks"/>). The differ flags changes with these rules and the applier derives the flags again, so a change file whose flags were
/// removed or edited is refused instead of trusted. Flags are deliberately not part of the change id: the id names
/// the difference, and must not change when the same difference is reviewed under another threshold.
/// </summary>
internal static class ChangeFlagRules
{
    public static ChangeFlags ForAddedItem(CatalogItem item)
    {
        var flags = ChangeFlags.None;
        if (item.Prices.Count == 0)
        {
            flags |= ChangeFlags.PriceMissing;
        }

        if (item.Prices.Values.Any(p => p == 0))
        {
            flags |= ChangeFlags.SuspiciousZero;
        }

        return flags;
    }

    /// <param name="oldPrice">Price before the change, null when the point is new.</param>
    /// <param name="newPrice">Price after the change, null when the point disappears.</param>
    /// <param name="threshold">Percent; moves strictly above it are flagged.</param>
    /// <param name="currencyChanged">
    /// The item's currency changes too. The amounts are then in different currencies: no percentage is computed, and
    /// the change is marked as part of the currency unit instead.
    /// </param>
    public static ChangeFlags ForPriceChange(decimal? oldPrice, decimal? newPrice, decimal threshold, bool currencyChanged)
    {
        var flags = currencyChanged ? ChangeFlags.CurrencyChanged : ChangeFlags.None;
        if (newPrice is null)
        {
            return oldPrice is null ? flags : flags | ChangeFlags.PriceMissing;
        }

        if (newPrice == 0)
        {
            flags |= ChangeFlags.SuspiciousZero;
        }

        // A move too large to express as a percentage is above any threshold.
        if (!currencyChanged && oldPrice is { } previous && previous != 0
            && (Change.PercentChange(previous, newPrice.Value) is not { } percent || Math.Abs(percent) > threshold))
        {
            flags |= ChangeFlags.PriceJump;
        }

        return flags;
    }

    /// <summary>Keys whose currency changes in <paramref name="changes"/>.</summary>
    public static HashSet<string> KeysWithCurrencyChange(IEnumerable<Change> changes) =>
        changes
            .Where(c => c.Kind == ChangeKind.Changed && !c.IsCollisionShaped && c.Field == ItemField.Currency)
            .Select(c => c.Key)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>A key with its spaces removed; keys that only differ in separators compare equal this way.</summary>
    public static string WithoutSeparators(string key) => key.Replace(" ", string.Empty, StringComparison.Ordinal);

    /// <summary>
    /// Keys of added and removed items that differ only in separators from an item on the other side ("NW01" added,
    /// "NW 01" removed), as the differ pairs them; such changes carry <see cref="ChangeFlags.LikelyRename"/>.
    /// </summary>
    public static HashSet<string> KeysWithLikelyRename(IEnumerable<Change> changes)
    {
        var sides = changes
            .Where(c => c.Kind is ChangeKind.Added or ChangeKind.Removed && !c.IsCollisionShaped)
            .ToLookup(c => WithoutSeparators(c.Key), StringComparer.Ordinal);
        return sides
            .Where(g => g.Any(c => c.Kind == ChangeKind.Added) && g.Any(c => c.Kind == ChangeKind.Removed))
            .SelectMany(g => g.Select(c => c.Key))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// The flags <paramref name="change"/> must carry, or null when its content cannot be interpreted (a price that is
    /// not a canonical amount), which the caller reports as a malformed change. <c>locks</c> are the target's locks the
    /// change set was diffed against (<see cref="SnapshotInfo.Locks"/>).
    /// </summary>
    public static ChangeFlags? Expected(
        Change change,
        decimal threshold,
        IReadOnlySet<string> keysWithCurrencyChange,
        IReadOnlySet<string> keysWithLikelyRename,
        IReadOnlyDictionary<string, IReadOnlyList<string>> locks)
    {
        if (change.IsCollisionShaped)
        {
            return ChangeFlags.KeyCollision;
        }

        var expected = ExpectedFromContent(change, threshold, keysWithCurrencyChange, keysWithLikelyRename);
        return expected is { } flags && TargetLocks.Covers(locks, change) ? flags | ChangeFlags.TargetLocked : expected;
    }

    private static ChangeFlags? ExpectedFromContent(
        Change change,
        decimal threshold,
        IReadOnlySet<string> keysWithCurrencyChange,
        IReadOnlySet<string> keysWithLikelyRename)
    {
        var rename = keysWithLikelyRename.Contains(change.Key) ? ChangeFlags.LikelyRename : ChangeFlags.None;
        switch (change.Kind)
        {
            case ChangeKind.Added:
                return ForAddedItem(change.Item!) | rename;
            case ChangeKind.Removed:
                return ChangeFlags.Removed | rename;
            case ChangeKind.Changed when change.Field == ItemField.Currency:
                return ChangeFlags.CurrencyChanged;
            case ChangeKind.Changed when ItemField.IsPrice(change.Field, out _):
                if (!TryParsePrice(change.Old, out var oldPrice) || !TryParsePrice(change.New, out var newPrice))
                {
                    return null;
                }

                return ForPriceChange(oldPrice, newPrice, threshold, keysWithCurrencyChange.Contains(change.Key));
            case ChangeKind.Changed:
                return ChangeFlags.None;
            default:
                return null;
        }
    }

    /// <summary>Parses a canonical price value (<see cref="Money.ToCanonicalString"/>); null text means "no price".</summary>
    public static bool TryParsePrice(string? text, out decimal? price)
    {
        price = null;
        if (text is null)
        {
            return true;
        }

        if (decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
        {
            price = value;
            return true;
        }

        return false;
    }
}
