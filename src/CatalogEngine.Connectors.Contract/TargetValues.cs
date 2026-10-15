using System.Globalization;
using System.Text.RegularExpressions;

namespace CatalogEngine.Connectors.Contract;

/// <summary>
/// The value rules of the contract (sections 3 and 5.1): what a valid key, money string or field path is, how a
/// field's current value is read, and when two values are equal. Both a store and a client can use these instead of
/// re-implementing the rules.
/// </summary>
public static partial class TargetValues
{
    public const int MaxKeyLength = 200;
    public const int MaxActorLength = 200;

    /// <summary><c>^[0-9]{1,18}(\.[0-9]{1,10})?$</c>: a non-negative decimal with a dot, no sign, grouping or exponent.</summary>
    public static bool IsMoney(string? text) => text is not null && MoneyPattern().IsMatch(text);

    /// <summary>Parses a money string (section 3.2); false when it breaks the grammar.</summary>
    public static bool TryParseMoney(string? text, out decimal amount)
    {
        amount = 0;
        return IsMoney(text) && decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);
    }

    /// <summary>A change set or change id: 1 to 128 characters from <c>A-Z a-z 0-9 . _ : -</c>.</summary>
    public static bool IsValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    /// <summary>A key or code: 1 to 200 characters, no control characters, no leading or trailing white space.</summary>
    public static bool IsValidKey(string? key) =>
        key is { Length: > 0 and <= MaxKeyLength }
        && !char.IsWhiteSpace(key[0])
        && !char.IsWhiteSpace(key[^1])
        && !key.Any(c => c < ' ' || c == '\u007F');

    /// <summary>Free text: non-empty, without leading or trailing white space.</summary>
    public static bool IsValidText(string? text) =>
        !string.IsNullOrEmpty(text) && !char.IsWhiteSpace(text[0]) && !char.IsWhiteSpace(text[^1]);

    /// <summary>An attribute or price point name: free text, and not <c>*</c> (reserved for locks).</summary>
    public static bool IsValidName(string? name) => IsValidText(name) && name != "*";

    /// <summary>An ISO 4217 code: three upper-case ASCII letters.</summary>
    public static bool IsValidCurrency(string? currency) => currency is not null && CurrencyPattern().IsMatch(currency);

    /// <summary>A field path of section 3.3, including <c>item</c>.</summary>
    public static bool IsValidField(string? field) =>
        field is TargetApi.Fields.Item or TargetApi.Fields.Code or TargetApi.Fields.Series or TargetApi.Fields.Name
            or TargetApi.Fields.Type or TargetApi.Fields.Currency or TargetApi.Fields.Active
        || (TryStrip(field, TargetApi.Fields.AttributePrefix, out var attribute) && IsValidName(attribute))
        || (TryStrip(field, TargetApi.Fields.PricePrefix, out var point) && IsValidName(point));

    /// <summary>True for a price path (<c>price:&lt;point&gt;</c>).</summary>
    public static bool IsPrice(string field, out string point) => TryStrip(field, TargetApi.Fields.PricePrefix, out point);

    /// <summary>True for an attribute path (<c>attr:&lt;name&gt;</c>).</summary>
    public static bool IsAttribute(string field, out string name) => TryStrip(field, TargetApi.Fields.AttributePrefix, out name);

    /// <summary>Whether a change may set <paramref name="field"/> to null (remove the value).</summary>
    public static bool IsNullable(string field) =>
        field is TargetApi.Fields.Series or TargetApi.Fields.Name or TargetApi.Fields.Type
        || IsPrice(field, out _) || IsAttribute(field, out _);

    /// <summary>Whether <paramref name="value"/> is a valid value of <paramref name="field"/> (null included).</summary>
    public static bool IsValidValue(string field, string? value)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (value is null)
        {
            return IsNullable(field);
        }

        return field switch
        {
            TargetApi.Fields.Code => IsValidKey(value),
            TargetApi.Fields.Currency => IsValidCurrency(value),
            TargetApi.Fields.Active => value is "true" or "false",
            _ when IsPrice(field, out _) => IsMoney(value),
            _ => IsValidText(value),
        };
    }

    /// <summary>
    /// Equality of two values of <paramref name="field"/> (section 3.3): both null, the same amount for prices
    /// (<c>"310"</c> equals <c>"310.00"</c>), otherwise the same string ordinally.
    /// </summary>
    public static bool ValuesEqual(string field, string? a, string? b)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        if (IsPrice(field, out _) && TryParseMoney(a, out var x) && TryParseMoney(b, out var y))
        {
            return x == y;
        }

        return string.Equals(a, b, StringComparison.Ordinal);
    }

    /// <summary>The current value of <paramref name="field"/> as the contract reads it; null when there is none.</summary>
    /// <exception cref="ArgumentException"><paramref name="field"/> is <c>item</c> or not a field path.</exception>
    public static string? Read(TargetItem item, string field)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(field);
        return field switch
        {
            TargetApi.Fields.Code => item.Code,
            TargetApi.Fields.Series => item.Series,
            TargetApi.Fields.Name => item.Name,
            TargetApi.Fields.Type => item.Type,
            TargetApi.Fields.Currency => item.Currency,
            TargetApi.Fields.Active => item.Active ? "true" : "false",
            _ when IsPrice(field, out var point) && IsValidName(point) => item.Prices.GetValueOrDefault(point),
            _ when IsAttribute(field, out var name) && IsValidName(name) => item.Attributes.GetValueOrDefault(name),
            _ => throw new ArgumentException($"'{field}' is not a readable field.", nameof(field)),
        };
    }

    /// <summary>Everything in <paramref name="snapshot"/> that breaks sections 3 and 4; empty when it is valid.</summary>
    public static IReadOnlyList<string> Validate(TargetSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var problems = new List<string>();
        if (string.IsNullOrEmpty(snapshot.Etag))
        {
            problems.Add("etag is empty.");
        }

        if (snapshot.Items is null)
        {
            problems.Add("items is missing.");
            return problems;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < snapshot.Items.Count; i++)
        {
            var item = snapshot.Items[i];
            if (item is null)
            {
                problems.Add($"items[{i}] is null.");
                continue;
            }

            var where = $"items[{i}] ('{item.Key}')";
            if (!IsValidKey(item.Key))
            {
                problems.Add($"{where}: key is not a valid key.");
            }
            else if (!keys.Add(item.Key))
            {
                problems.Add($"{where}: key occurs more than once.");
            }

            ValidateContent(where, item.Code, item.Series, item.Name, item.Type, item.Attributes, item.Prices, item.Currency, problems);
            if (item.Locks is null)
            {
                problems.Add($"{where}: locks is null; use [] for none.");
            }
            else if (item.Locks.Any(l => string.IsNullOrWhiteSpace(l)))
            {
                problems.Add($"{where}: locks has an empty entry.");
            }
        }

        return problems;
    }

    /// <summary>Everything in <paramref name="changeSet"/> that makes it invalid (section 5.1); empty when it is valid.</summary>
    public static IReadOnlyList<TargetRequestError> Validate(TargetChangeSet changeSet)
    {
        ArgumentNullException.ThrowIfNull(changeSet);
        var errors = new List<TargetRequestError>();
        if (!IsValidId(changeSet.ChangeSetId))
        {
            errors.Add(new TargetRequestError { Message = "changeSetId must be 1 to 128 characters from A-Z a-z 0-9 . _ : -." });
        }

        if (!IsValidText(changeSet.Actor) || changeSet.Actor.Length > MaxActorLength)
        {
            errors.Add(new TargetRequestError { Message = "actor must be 1 to 200 characters without leading or trailing white space." });
        }

        if (changeSet.Changes is null || changeSet.Changes.Count == 0)
        {
            errors.Add(new TargetRequestError { Message = "changes must hold at least one change." });
            return errors;
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var targets = new HashSet<(string Key, string Field)>();
        var created = new HashSet<string>(StringComparer.Ordinal);
        var changed = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < changeSet.Changes.Count; i++)
        {
            var change = changeSet.Changes[i];
            if (change is null)
            {
                errors.Add(new TargetRequestError { Message = $"changes[{i}] is null." });
                continue;
            }

            void Fail(string message) => errors.Add(new TargetRequestError { ChangeId = change.Id, Message = $"changes[{i}]: {message}" });

            if (!IsValidId(change.Id))
            {
                Fail("id must be 1 to 128 characters from A-Z a-z 0-9 . _ : -.");
            }
            else if (!ids.Add(change.Id))
            {
                Fail($"id '{change.Id}' is used by another change of the set.");
            }

            if (!IsValidKey(change.Key))
            {
                Fail("key is not a valid key.");
                continue;
            }

            if (!IsValidField(change.Field))
            {
                Fail($"'{change.Field}' is not a field path.");
                continue;
            }

            if (!targets.Add((change.Key, change.Field)))
            {
                Fail($"another change of the set targets {change.Key} {change.Field}.");
            }

            if (change.Field == TargetApi.Fields.Item)
            {
                created.Add(change.Key);
                if (change.Old is not null || change.New is not null)
                {
                    Fail("old and new must be null when creating an item.");
                }

                if (change.Item is null)
                {
                    Fail("item is required when creating an item.");
                }
                else
                {
                    var problems = new List<string>();
                    ValidateContent("item", change.Item.Code, change.Item.Series, change.Item.Name, change.Item.Type, change.Item.Attributes, change.Item.Prices, change.Item.Currency, problems);
                    problems.ForEach(Fail);
                }

                continue;
            }

            changed.Add(change.Key);
            if (change.Item is not null)
            {
                Fail("item is only allowed when creating an item.");
            }

            if (!IsValidValue(change.Field, change.Old))
            {
                Fail($"old '{change.Old ?? "null"}' is not a valid value of {change.Field}.");
            }

            if (!IsValidValue(change.Field, change.New))
            {
                Fail($"new '{change.New ?? "null"}' is not a valid value of {change.Field}.");
            }
            else if (ValuesEqual(change.Field, change.Old, change.New))
            {
                Fail("old equals new; the change would change nothing.");
            }
        }

        foreach (var key in created.Intersect(changed, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            errors.Add(new TargetRequestError { Message = $"{key} is created and changed in the same set; send the final content in the creation." });
        }

        return errors;
    }

    /// <summary>
    /// Whether two change lists are the same request for idempotency (section 7): same count and order, and for each
    /// change the same id, key, field, old, new and item, prices compared as amounts.
    /// </summary>
    public static bool SameChanges(IReadOnlyList<TargetChange> a, IReadOnlyList<TargetChange> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Count != b.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Count; i++)
        {
            var (x, y) = (a[i], b[i]);
            if (!string.Equals(x.Id, y.Id, StringComparison.Ordinal)
                || !string.Equals(x.Key, y.Key, StringComparison.Ordinal)
                || !string.Equals(x.Field, y.Field, StringComparison.Ordinal)
                || !ValuesEqual(x.Field, x.Old, y.Old)
                || !ValuesEqual(x.Field, x.New, y.New)
                || !SameContent(x.Item, y.Item))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameContent(NewTargetItem? a, NewTargetItem? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        return a.Code == b.Code && a.Series == b.Series && a.Name == b.Name && a.Type == b.Type && a.Currency == b.Currency
            && a.Attributes.Count == b.Attributes.Count
            && a.Attributes.All(p => b.Attributes.TryGetValue(p.Key, out var v) && v == p.Value)
            && a.Prices.Count == b.Prices.Count
            && a.Prices.All(p => b.Prices.TryGetValue(p.Key, out var v) && ValuesEqual(TargetApi.Fields.Price(p.Key), p.Value, v));
    }

    private static void ValidateContent(
        string where,
        string? code,
        string? series,
        string? name,
        string? type,
        IReadOnlyDictionary<string, string>? attributes,
        IReadOnlyDictionary<string, string>? prices,
        string? currency,
        List<string> problems)
    {
        if (!IsValidKey(code))
        {
            problems.Add($"{where}: code is not a valid code.");
        }

        foreach (var (label, text) in new[] { ("series", series), ("name", name), ("type", type) })
        {
            if (text is not null && !IsValidText(text))
            {
                problems.Add($"{where}: {label} must be null or non-empty without leading or trailing white space.");
            }
        }

        if (!IsValidCurrency(currency))
        {
            problems.Add($"{where}: currency '{currency}' is not three upper-case letters.");
        }

        if (attributes is null)
        {
            problems.Add($"{where}: attributes is null; use {{}} for none.");
        }
        else
        {
            foreach (var (attribute, value) in attributes)
            {
                if (!IsValidName(attribute) || !IsValidText(value))
                {
                    problems.Add($"{where}: attribute '{attribute}' = '{value}' is not a valid name and value.");
                }
            }
        }

        if (prices is null)
        {
            problems.Add($"{where}: prices is null; use {{}} for none.");
        }
        else
        {
            foreach (var (point, value) in prices)
            {
                if (!IsValidName(point) || !IsMoney(value))
                {
                    problems.Add($"{where}: price '{point}' = '{value}' is not a valid point and money string.");
                }
            }
        }
    }

    private static bool TryStrip(string? field, string prefix, out string name)
    {
        if (field is not null && field.StartsWith(prefix, StringComparison.Ordinal) && field.Length > prefix.Length)
        {
            name = field[prefix.Length..];
            return true;
        }

        name = string.Empty;
        return false;
    }

    [GeneratedRegex(@"^[0-9]{1,18}(\.[0-9]{1,10})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex MoneyPattern();

    [GeneratedRegex(@"^[A-Za-z0-9._:\-]{1,128}\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^[A-Z]{3}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CurrencyPattern();
}
