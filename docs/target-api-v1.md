# Catalog Target API v1

Status: **stable draft** (2026-10-15). Machine-readable form: [`target-api-v1.openapi.json`](target-api-v1.openapi.json).
Conformance kit: `CatalogEngine.Connectors.Contract` (see [Checking an implementation](#11-checking-an-implementation)).

The Catalog Target API is the only connection between a catalog client (such as Catalog Engine) and a store that
holds a product catalog. The store implements three HTTP endpoints with its own code; the client reads the catalog,
decides what to change, and sends the changes. Neither side contains the other's code or packages, and nothing in
this document is specific to one store or one client.

The key words MUST, MUST NOT, SHOULD, SHOULD NOT and MAY are used as described in RFC 2119.

## 1. Overview

| Endpoint | Purpose | Required |
|---|---|---|
| `GET {base}/snapshot` | The whole catalog as the store holds it now, plus a version token (`etag`). | yes |
| `POST {base}/changes` | Apply a change set: all of it or nothing, each change checked against the value it expects to replace. | yes |
| `GET {base}/health` | Liveness and key check. | no |

`{base}` is chosen by the store, for example `https://store.example/api/catalog/v1`. It MUST be served over HTTPS,
except on a local development host (`localhost`, `127.0.0.1`, `[::1]`). Paths are relative to `{base}` exactly as
written (`{base}/snapshot`, no trailing slash).

Three rules shape the whole contract:

1. **Optimistic, all or nothing.** Every change states the value it expects to replace. If any expectation fails,
   nothing is written and the store answers `409` with every failing change.
2. **Nothing is deleted.** Removing an item means deactivating it (`active` from `true` to `false`). The item stays
   in the store and in the snapshot, and can be activated again.
3. **Retries are safe.** A change set has a client-chosen id. Sending an applied change set again returns the
   original receipt and applies nothing.

## 2. Authentication

Every request, including `health`, carries an API key:

```
Authorization: Bearer <api key>
```

- A missing, malformed or unknown key is answered with `401`, a `WWW-Authenticate: Bearer` header and a problem
  body with code `unauthorized` (section 8). Nothing is read or written.
- A known key that may not perform the request (for example a read-only key posting changes) is answered with
  `403`, code `forbidden`.
- The store issues the keys, SHOULD store only a hash of each key, and SHOULD let an administrator revoke a key.
  Keys MUST NOT be accepted in the URL or in the request body.

## 3. Data format

Requests and responses are JSON (`application/json; charset=utf-8`); error responses are
`application/problem+json` (RFC 9457). Property names are camelCase and case-sensitive. A property that is absent
means the same as `null`. Both sides MUST ignore properties they do not know, so later minor revisions can add
optional properties without breaking v1.

### 3.1 Item

```json
{
  "key": "NW 01",
  "code": "NW-01",
  "series": "Aria",
  "name": "Aria chair",
  "type": "Chair",
  "attributes": { "Color": "Black", "Material": "Oak" },
  "prices": { "List": "310.00", "Leather": "390" },
  "currency": "USD",
  "active": true,
  "locks": ["price:List"]
}
```

| Property | Type | Rules |
|---|---|---|
| `key` | string, required | The item's identity in the store. 1 to 200 characters, no control characters (U+0000 to U+001F, U+007F), no leading or trailing white space. Compared ordinally (exact, case-sensitive). Unique among **all** items, active or not. Never changes. When the client creates an item, the store keeps the key exactly as sent. Items the store created itself SHOULD use their product code as key. |
| `code` | string, required | The product code as printed by the supplier. Same character rules as `key`. |
| `series`, `name`, `type` | string or null | Free text; when present, non-empty and without leading or trailing white space. `type` is the product type (the store may map it to a category). |
| `attributes` | object, string to string | Named properties. Names and values non-empty, without leading or trailing white space. An attribute without a value is absent. `{}` when there are none. |
| `prices` | object, string to money | Named price points ("List", "Leather", ...). Names follow the attribute name rules; values are money strings (section 3.2). `{}` when the item has no price. |
| `currency` | string, required | ISO 4217 code, three upper-case letters. Every price of the item is in this currency. |
| `active` | boolean, required | `false` for an item that was removed (deactivated). Inactive items are listed too. |
| `locks` | array of strings | Values the store protects (section 6). `[]` when there are none. |

The names `*` and the empty string are not valid attribute or price point names.

### 3.2 Money

Money is a decimal **string**, never a JSON number, so no value goes through binary floating point:

- Grammar: `^[0-9]{1,18}(\.[0-9]{1,10})?$`. A dot is the only decimal separator; no sign, no thousands separators,
  no exponent, no currency symbol. Negative prices do not exist.
- Values are compared **numerically**: `"310"`, `"310.0"` and `"310.00"` are equal. A store MAY report its own scale
  (`"310.00"`), and the client MAY send another one (`"310"`).
- A store that cannot hold a value exactly (more decimals than it keeps, an amount too large) MUST refuse the change
  set with `422 unsupported_value` and MUST NOT round.

### 3.3 Field paths

A change names one field of one item with a path:

| Path | Value | May be null |
|---|---|---|
| `code` | string (section 3.1 rules) | no |
| `series`, `name`, `type` | string | yes (removes the value) |
| `currency` | ISO 4217 code | no |
| `active` | `"true"` or `"false"` (strings) | no |
| `attr:<name>` | string | yes (removes the attribute) |
| `price:<point>` | money string | yes (removes the price point) |
| `item` | the whole item; only for creating an item (section 5.2) | n/a |

`<name>` and `<point>` are the attribute or price point name exactly as in `attributes` / `prices`, e.g.
`attr:Color`, `price:List`. Paths are case-sensitive.

The **current value** of a field is read from the item as a string: `active` as `"true"` / `"false"`, prices as the
money string, everything else as is; a missing value is `null`. Two values are **equal** when both are null, or
both are money strings of the same amount (price paths), or both are the same string ordinally (all other paths).

## 4. `GET {base}/snapshot`

Returns the whole catalog. v1 has no paging; stores SHOULD support `gzip` response compression.

**200 OK**

```json
{
  "etag": "1842",
  "generatedUtc": "2026-10-15T09:30:00Z",
  "items": [ { "key": "NW 01", "code": "NW-01", "currency": "USD", "active": true, "prices": {}, "attributes": {}, "locks": [] } ]
}
```

- `items` lists every item, active and inactive. Order is not significant; stores SHOULD sort by `key` (ordinal).
- `etag` (required) is an opaque version token of the whole catalog. It MUST change whenever any listed data of
  any item changes (fields, `active`, `locks`, items added) and MUST NOT change when nothing changed. Clients compare
  it to tell whether the catalog moved since they read it; they never parse it.
- The store SHOULD also send the token as an `ETag` header (quoted, `"1842"`). It MAY answer
  `If-None-Match: "1842"` with `304 Not Modified`.
- `generatedUtc` is optional (RFC 3339, UTC).

## 5. `POST {base}/changes`

### 5.1 Request

```json
{
  "changeSetId": "20261015T093000123Z-4f1a2b",
  "actor": "catalog-engine:alice",
  "changes": [
    { "id": "3f2a9c1d0b7e6a54", "key": "NW 01", "field": "price:List", "old": "310", "new": "320" },
    { "id": "9c1d77ab01f2e3d4", "key": "NW 01", "field": "attr:Color", "old": "Black", "new": null },
    { "id": "77ab3f2a9c1d0b7e", "key": "NW 02", "field": "active", "old": "true", "new": "false" },
    {
      "id": "0b7e6a543f2a9c1d",
      "key": "NW 03",
      "field": "item",
      "item": { "code": "NW-03", "name": "Aria stool", "currency": "USD", "prices": { "List": "120" } }
    }
  ]
}
```

| Property | Rules |
|---|---|
| `changeSetId` | Required. 1 to 128 characters from `A-Z a-z 0-9 . _ : -`. Chosen by the client, unique per change set it means to apply (section 7). |
| `actor` | Required. 1 to 200 characters, without leading or trailing white space. Who asked for the change (a person or a process); the store records it. |
| `changes` | Required. At least 1 change. A store MUST accept at least 1,000 changes in one set and MAY refuse more with `413 too_large`. |
| `changes[].id` | Required. Same character rules as `changeSetId`; unique within the set. Opaque to the store, which only echoes it. |
| `changes[].key` | Required. The item's key (section 3.1 rules). |
| `changes[].field` | Required. A field path (section 3.3). |
| `changes[].old` | The value the client expects the field to hold now (string or null). Must be null or absent for `item`. |
| `changes[].new` | The value to write (string or null). Must be null or absent for `item`. |
| `changes[].item` | Only for `field: "item"`, and required there: the new item's content, i.e. the item properties of section 3.1 without `key`, `active` and `locks` (`code` and `currency` required). |

A request is **invalid** (`400 invalid_request`, nothing applied) when any of these hold:

- it is not JSON, or a required property is missing or has the wrong type;
- an id, key, actor, field path or value breaks the rules above (for example `"price:List": "1,5"`, `"-1"`, an
  unknown path such as `colour`, a null `new` for `code`, `currency` or `active`, an `active` value other than
  `"true"` / `"false"`, a currency that is not three upper-case letters);
- two changes have the same id, or the same `key` and `field`;
- a key is created (`item`) and has another change in the same set;
- a change's `old` equals its `new` (section 3.3 equality): it would change nothing.

### 5.2 Evaluation

The store evaluates a request in this order:

1. **Authentication** (section 2).
2. **Idempotency** (section 7): if `changeSetId` belongs to an applied change set, answer from that and stop.
3. **Validation**: an invalid request is answered with `400` and every problem found.
4. **Preconditions**, each change against the catalog **as it was before this change set** (not after earlier changes
   of the same set):

   | Change | Holds when | Otherwise, conflict reason |
   |---|---|---|
   | `field: "item"` (create) | no item with this key exists, active or inactive | `exists` |
   | any other field | an item with this key exists (active or inactive) | `not_found` |
   | any other field | the field's current value equals `old` (section 3.3) | `value_mismatch` |

   If any precondition fails, the store applies **nothing** and answers `409` listing **every** failing change.
5. **Apply**: all changes, in request order, in one transaction. A field is set to `new` (`null` removes it); a
   created item is active and has no locks; `active: "false"` deactivates and deletes nothing. Changes to inactive
   items are allowed (for example a price corrected while the item is off sale).

Steps 4 and 5 MUST be atomic with respect to every other write to the catalog (one database transaction with the
rows locked, or an equivalent), so a value cannot change between the check and the write. A store that cannot store
a valid value (an unknown currency, too many decimals, an attribute or price point it has no place for) answers
`422 unsupported_value` and applies nothing.

### 5.3 Responses

**200 OK**: the receipt.

```json
{
  "changeSetId": "20261015T093000123Z-4f1a2b",
  "receiptId": "J-000318",
  "appliedIds": ["3f2a9c1d0b7e6a54", "9c1d77ab01f2e3d4", "77ab3f2a9c1d0b7e", "0b7e6a543f2a9c1d"],
  "etag": "1843",
  "appliedUtc": "2026-10-15T09:30:01Z"
}
```

- `receiptId`: the id of the store's journal entry for this change set (opaque, non-empty).
- `appliedIds`: the ids of all changes, in request order (a change set is applied whole).
- `etag`: the catalog's version token right after this change set was applied.
- `appliedUtc`: when it was applied (RFC 3339, UTC).

**409 Conflict**: nothing was applied.

```json
{
  "type": "urn:catalog-target-api:conflict",
  "title": "The catalog does not hold the values the change set expects.",
  "status": 409,
  "code": "conflict",
  "etag": "1843",
  "conflicts": [
    { "changeId": "3f2a9c1d0b7e6a54", "key": "NW 01", "field": "price:List", "reason": "value_mismatch", "expected": "310", "actual": "315.00" },
    { "changeId": "0b7e6a543f2a9c1d", "key": "NW 03", "field": "item", "reason": "exists" }
  ]
}
```

- `conflicts` lists every change whose precondition failed, and only those. `expected` is the change's `old`;
  `actual` is the field's current value (both omitted for `exists` and `not_found`).
- `etag` is the catalog's current version token. The client reads the snapshot again, recomputes its changes and
  sends a new change set (with a new `changeSetId`).

Other responses: `400`, `401`, `403`, `413`, `422` (section 8). On a `5xx` or a broken connection the client does not
know whether the set was applied; it sends the same request again (same `changeSetId`), which section 7 makes safe.

## 6. Locks

`locks` lists values a person set by hand in the store, which an import must not overwrite without a second look.
Each entry is one of:

| Entry | Protects |
|---|---|
| a field path (`name`, `price:List`, `attr:Color`, ...) | that field |
| `price:*` | every price point, including points the item does not have yet |
| `attr:*` | every attribute, including attributes the item does not have yet |
| `active` | whether the item is listed: deactivating it or activating it again |
| `item` | everything above |

Locks are a **review signal, not a write barrier**. A client MUST hold every change a lock covers until a person
approves it; Catalog Engine flags such changes `TargetLocked` and holds them like price jumps. A change that is sent
has been approved, so the store applies it like any other change: it MUST NOT refuse a change because of a lock.
Whether the lock stays after such a change is the store's decision (typically it stays). Entries a client does not
understand are ignored by it.

## 7. Idempotency

- The store remembers every **applied** change set: its `changeSetId`, its `changes`, and its receipt. It MUST keep
  them at least 30 days, and SHOULD keep them as long as its journal.
- A request whose `changeSetId` is remembered and whose `changes` are the same (same count and order; for each
  change the same `id`, `key`, `field`, `old`, `new` and `item`, prices compared numerically) is answered with
  `200` and the **original receipt**, unchanged (its `etag` is the token right after the original apply). Nothing is
  applied again. The store SHOULD add the header `Idempotent-Replayed: true`. `actor` is not compared.
- A request whose `changeSetId` is remembered but whose `changes` differ is answered with
  `422 change_set_id_reused`, and nothing is applied.
- Change sets refused with `400`, `409`, `413` or `422` are not remembered: after fixing the request the client may
  send it with the same id.
- Two concurrent requests with the same `changeSetId` MUST NOT both apply; the later one gets the replay answer.

## 8. Errors

Every error response is `application/problem+json` with at least `title`, `status` and `code`:

| Status | `code` | Meaning | Extra properties |
|---|---|---|---|
| 400 | `invalid_request` | The request breaks section 5.1. | `errors`: `[{ "changeId"?, "message" }]` |
| 401 | `unauthorized` | Missing or unknown API key. | |
| 403 | `forbidden` | The key may not perform this request. | |
| 404 | `not_found` | Unknown path (for example `health` when it is not implemented). | |
| 409 | `conflict` | A precondition failed (section 5.2). | `conflicts`, `etag` |
| 413 | `too_large` | More changes than the store accepts in one set. | |
| 422 | `unsupported_value` | Valid, but the store cannot hold a value exactly. | `errors` |
| 422 | `change_set_id_reused` | The `changeSetId` belongs to a different applied change set. | |

`type` and `detail` are optional; clients branch on `status` and `code` only.

## 9. `GET {base}/health` (optional)

**200 OK** with `{ "status": "ok", "apiVersion": "1", "name": "Example store" }` (`name` optional). It requires
the API key like every other endpoint, so a client can use it to test a connection and a key without reading the
whole catalog. A store that does not implement it answers `404`; clients then fall back to `GET snapshot`.

## 10. Undo and history

v1 has no undo endpoint. A client undoes an applied change set by sending its inverse as a **new** change set: the
same fields with `old` and `new` swapped, checked like any other change. Because nothing is deleted, the inverse of
creating an item is deactivating it (`active` from `"true"` to `"false"`), and the inverse of a deactivation is an
activation. The store's journal (`receiptId`) SHOULD record, per change set, the actor, the time, the change set id
and every change with its old and new value, so its own staff can see what an import did without the client.

## 11. Checking an implementation

`CatalogEngine.Connectors.Contract` (in the Catalog Engine repository) contains the wire types, an in-memory
reference target that follows this document, and a conformance kit. The kit talks to a running store over HTTP only;
the store needs no code or package from Catalog Engine:

```csharp
using var http = new HttpClient();
var report = await TargetConformance.RunAsync(http, new Uri("https://localhost:5001/api/catalog/v1"), apiKey,
    new ConformanceOptions { Currency = "TRY" });
Console.WriteLine(report);   // one line per check: passed, failed or skipped, with the reason
report.EnsureSuccess();
```

Run it against a **test** instance. It creates two items with keys starting with `CONFORMANCE` and a random run id,
changes them, and leaves them deactivated (nothing can be deleted through this API). It checks authentication,
the snapshot's shape, creation, field changes and removals, numeric price comparison, `409` atomicity with every
conflict listed, the `exists` and `not_found` reasons, request validation, idempotent replay and id reuse,
deactivation instead of deletion, and `health` when present. Lock reporting is checked when the runner passes a
`LockField` callback that locks a field in the store by other means (locks cannot be set through this API).

## 12. How Catalog Engine uses the API (informative)

- The engine's view of a store is built from the snapshot's active items. `locks` become the snapshot's `Locks`, so
  the differ flags every change they cover `TargetLocked` and the CLI holds it until a person selects it.
- An engine change on `code`, `series`, `name`, `type`, `currency`, `attr:<name>` or `price:<point>` is sent with the
  same path and its canonical old and new value. A removal is sent as `active` from `"true"` to `"false"`. An addition
  is sent as `item`, or, when the store still holds the key inactive, as `active` from `"false"` to `"true"` plus the
  field changes that bring the item up to date.
- The engine's change ids are sent as `changes[].id`; the engine's journal keeps the receipt id.

## 13. Versioning

This document is version 1. Additions that old clients and stores can ignore (new optional properties, new error
codes in existing status classes) keep version 1. Anything else (a new required property, a changed meaning) is a
new version with its own `{base}`; a store MAY serve several versions side by side.
