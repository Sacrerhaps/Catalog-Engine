namespace CatalogEngine.Connectors.Contract;

/// <summary>Names fixed by the Catalog Target API v1 (docs/target-api-v1.md): paths, headers, field paths and codes.</summary>
public static class TargetApi
{
    /// <summary>The contract version this library implements.</summary>
    public const string Version = "1";

    /// <summary>Path of the snapshot endpoint, relative to the store's base URL.</summary>
    public const string SnapshotPath = "snapshot";

    /// <summary>Path of the change endpoint, relative to the store's base URL.</summary>
    public const string ChangesPath = "changes";

    /// <summary>Path of the optional health endpoint, relative to the store's base URL.</summary>
    public const string HealthPath = "health";

    /// <summary>Response header a store SHOULD set (to <c>true</c>) when it answers a replayed change set.</summary>
    public const string ReplayedHeader = "Idempotent-Replayed";

    /// <summary>Media type of error responses (RFC 9457).</summary>
    public const string ProblemMediaType = "application/problem+json";

    /// <summary>Most changes a store must accept in one change set; it may refuse more with 413.</summary>
    public const int MinimumAcceptedChanges = 1000;

    /// <summary>Field paths (section 3.3).</summary>
    public static class Fields
    {
        /// <summary>The whole item; only for creating one.</summary>
        public const string Item = "item";
        public const string Code = "code";
        public const string Series = "series";
        public const string Name = "name";
        public const string Type = "type";
        public const string Currency = "currency";

        /// <summary>Whether the item is listed; values <c>"true"</c> and <c>"false"</c>.</summary>
        public const string Active = "active";

        public const string AttributePrefix = "attr:";
        public const string PricePrefix = "price:";

        public static string Attribute(string name) => AttributePrefix + name;

        public static string Price(string point) => PricePrefix + point;
    }

    /// <summary>Lock entries beyond plain field paths (section 6).</summary>
    public static class Locks
    {
        /// <summary>Every field and the item's listing.</summary>
        public const string Item = Fields.Item;

        /// <summary>Whether the item is listed.</summary>
        public const string Active = Fields.Active;

        /// <summary>Every price point, including points the item does not have yet.</summary>
        public const string AllPrices = Fields.PricePrefix + "*";

        /// <summary>Every attribute, including attributes the item does not have yet.</summary>
        public const string AllAttributes = Fields.AttributePrefix + "*";
    }

    /// <summary>The <c>code</c> of a problem response (section 8).</summary>
    public static class ProblemCodes
    {
        public const string InvalidRequest = "invalid_request";
        public const string Unauthorized = "unauthorized";
        public const string Forbidden = "forbidden";
        public const string NotFound = "not_found";
        public const string Conflict = "conflict";
        public const string TooLarge = "too_large";
        public const string UnsupportedValue = "unsupported_value";
        public const string ChangeSetIdReused = "change_set_id_reused";
    }

    /// <summary>Why a change's precondition failed (section 5.2).</summary>
    public static class ConflictReasons
    {
        /// <summary>A created key already exists (active or inactive).</summary>
        public const string Exists = "exists";

        /// <summary>The changed key does not exist.</summary>
        public const string NotFound = "not_found";

        /// <summary>The field does not hold the change's <c>old</c> value.</summary>
        public const string ValueMismatch = "value_mismatch";
    }
}
