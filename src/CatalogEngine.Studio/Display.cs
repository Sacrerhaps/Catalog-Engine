using System.Globalization;
using CatalogEngine.Diff;
using Microsoft.Extensions.Localization;

namespace CatalogEngine.Studio;

/// <summary>One review flag as shown to a person: a short label and why the change is held.</summary>
public sealed record FlagView(ChangeFlags Flag, string Css, string Label, string Reason);

/// <summary>Formatting shared by the pages, in the request's culture.</summary>
public static class Display
{
    private static readonly ChangeFlags[] Order =
    [
        ChangeFlags.KeyCollision, ChangeFlags.TargetLocked, ChangeFlags.Removed, ChangeFlags.PriceJump, ChangeFlags.SuspiciousZero,
        ChangeFlags.PriceMissing, ChangeFlags.CurrencyChanged, ChangeFlags.LikelyRename,
    ];

    /// <summary>Flags in the order a reviewer should read them, with a localized reason each.</summary>
    public static IReadOnlyList<FlagView> Flags(Change change, decimal threshold, IStringLocalizer t)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(t);
        return Order.Where(f => change.Flags.HasFlag(f)).Select(f => Flag(change, f, threshold, t)).ToList();
    }

    public static string FlagLabel(ChangeFlags flag, IStringLocalizer t)
    {
        ArgumentNullException.ThrowIfNull(t);
        return flag switch
        {
            ChangeFlags.PriceJump => t["Price jump"],
            ChangeFlags.PriceMissing => t["Missing price"],
            ChangeFlags.SuspiciousZero => t["Zero price"],
            ChangeFlags.KeyCollision => t["Key collision"],
            ChangeFlags.CurrencyChanged => t["Currency change"],
            ChangeFlags.Removed => t["Removal"],
            ChangeFlags.LikelyRename => t["Likely rename"],
            ChangeFlags.TargetLocked => t["Locked in store"],
            _ => flag.ToString(),
        };
    }

    public static IReadOnlyList<ChangeFlags> AllFlags => Order;

    /// <summary>A field value: prices as amounts in the current culture, other values verbatim, a dash for nothing.</summary>
    public static string Value(string field, string? value)
    {
        if (value is null)
        {
            return "–";
        }

        return ItemField.IsPrice(field, out _) && decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            ? Amount(amount)
            : value;
    }

    /// <summary>A whole amount without decimals ("22,001"), any other with at least two ("8,990.50", never "8,990.5").</summary>
    public static string Amount(decimal amount) =>
        amount.ToString(amount == decimal.Truncate(amount) ? "#,##0" : "#,##0.00########", CultureInfo.CurrentCulture);

    /// <summary>A signed percentage, with the percent sign where the culture puts it ("+4.84%", "+%4,84").</summary>
    public static string Percent(decimal? percent)
    {
        if (percent is not { } p)
        {
            return string.Empty;
        }

        var culture = CultureInfo.CurrentCulture;
        var sign = p > 0 ? "+" : p < 0 ? "-" : string.Empty;
        var number = Math.Abs(p).ToString("0.##", culture);
        return culture.TwoLetterISOLanguageName == "tr" ? sign + "%" + number : sign + number + "%";
    }

    /// <summary>"A 22,001 · B 23,500 TRY", or a dash for an item without prices.</summary>
    public static string Prices(CatalogItem? item)
    {
        if (item is null || item.Prices.Count == 0)
        {
            return "–";
        }

        return string.Join(" · ", item.Prices.Select(p => p.Key + " " + Amount(p.Value))) + " " + item.Currency;
    }

    public static string Time(DateTimeOffset utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);

    public static string Number(long value) => value.ToString("#,##0", CultureInfo.CurrentCulture);

    /// <summary>The field path as a reviewer reads it ("price:A" as "Price A").</summary>
    public static string Field(string field, IStringLocalizer t)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(t);
        if (ItemField.IsPrice(field, out var point))
        {
            return t["Price {0}", point];
        }

        if (ItemField.IsAttribute(field, out var name))
        {
            return name;
        }

        return field switch
        {
            ItemField.Item => t["Item"],
            ItemField.Code => t["Code"],
            ItemField.Series => t["Series"],
            ItemField.Name => t["Name"],
            ItemField.Type => t["Type"],
            ItemField.Currency => t["Currency"],
            _ => field,
        };
    }

    /// <summary>Where a value came from, as a person reads it: "page 1, row 9", "row 12", or the file's name.</summary>
    public static string Source(SourceRef? source, IStringLocalizer t)
    {
        ArgumentNullException.ThrowIfNull(t);
        return source switch
        {
            null => "–",
            { Page: { } page, Row: { } row } => t["page {0}, row {1}", page, row],
            { Row: { } row } => t["row {0}", row],
            _ => source.File,
        };
    }

    /// <summary>A profile's kind as a person names the file it reads ("tabular" as "Excel / CSV").</summary>
    public static string ProfileKind(string kind) => kind switch
    {
        "pdf" => "PDF",
        "tabular" => "Excel / CSV",
        _ => kind,
    };

    /// <summary>What the reader made of a PDF line ("item" as "Product row").</summary>
    public static string LineLabel(string? label, IStringLocalizer t)
    {
        ArgumentNullException.ThrowIfNull(t);
        return label switch
        {
            "item" => t["Product row"],
            "no-price" => t["Product row without a price"],
            "section" => t["Series heading"],
            "block" => t["Group heading"],
            "skipped" => t["Skipped by a rule of the template"],
            "rejected" => t["Could not be read"],
            "ignored" => t["Ignored"],
            "text" => t["Plain text"],
            null => "–",
            _ => label,
        };
    }

    public static string Severity(ProblemSeverity severity, IStringLocalizer t)
    {
        ArgumentNullException.ThrowIfNull(t);
        return severity switch
        {
            ProblemSeverity.Error => t["Error"],
            ProblemSeverity.Warning => t["Warning"],
            _ => t["Info"],
        };
    }

    private static FlagView Flag(Change change, ChangeFlags flag, decimal threshold, IStringLocalizer t)
    {
        var reason = flag switch
        {
            ChangeFlags.PriceJump => change.DeltaPercent is { } percent
                ? t["The price moves by {0}, more than the {1}% threshold.", Percent(percent), threshold.ToString("0.##", CultureInfo.CurrentCulture)]
                : t["The price moves by more than the {0}% threshold.", threshold.ToString("0.##", CultureInfo.CurrentCulture)],
            ChangeFlags.PriceMissing => change.Kind == ChangeKind.Added
                ? t["The new item has no price."]
                : t["A price disappears from the item."],
            ChangeFlags.SuspiciousZero => t["The price is zero, which is almost always a reading error."],
            ChangeFlags.KeyCollision => t["The code appears more than once, so this change cannot be applied. Fix the file or the profile."],
            ChangeFlags.CurrencyChanged => t["The item's currency changes; its currency and price changes are applied together or not at all."],
            ChangeFlags.Removed => t["The item is missing from the price list. A row the reader skipped looks the same, so check before removing. A Target API store deactivates removed items; it deletes nothing."],
            ChangeFlags.LikelyRename => t["Probably the same product with a reformatted code; review it together with its other half."],
            ChangeFlags.TargetLocked => change.IsItemLevel
                ? t["The store protects this item's listing; a person set it by hand."]
                : t["A person set this value by hand in the store; applying overwrites it."],
            _ => flag.ToString(),
        };
        var css = flag switch
        {
            ChangeFlags.KeyCollision => "flag-blocked",
            ChangeFlags.TargetLocked => "flag-locked",
            ChangeFlags.Removed or ChangeFlags.SuspiciousZero or ChangeFlags.PriceJump => "flag-warn",
            _ => "flag-info",
        };
        return new FlagView(flag, css, FlagLabel(flag, t), reason);
    }
}
