# Catalog Engine design

This document explains why the engine is shaped the way it is. The README covers what it does and how to use it.

## The problem

A supplier price list is written for people. Codes are formatted inconsistently between editions, prices use
local separators ("22.001,50"), a PDF's text order follows its typesetting rather than its visual rows, and the
same code may be printed again in a caption next to a photo. Meanwhile the destination is a live store, where a
wrong price is a real cost and an unexplained change is a support ticket.

So the engine optimizes for three properties, in this order:

1. **Nothing wrong reaches the target silently.** Ambiguity is surfaced, never resolved by a guess.
2. **Every value can be explained.** Where it came from, who applied it, when, and what it replaced.
3. **Every import can be undone** without destroying edits made after it.

Speed and convenience come after those.

## Pipeline

```
source file ──(profile)──► reader ──► snapshot ──┐
                                                 ├─► differ ──► change set ──(review: ids)──► applier ──► target + journal
target ──────────────────────────────► snapshot ─┘                                              ▲
                                                                                                 └── rollback (inverse of a journal entry)
```

Each arrow produces an immutable value that can be serialized, inspected and tested on its own.

## Immutability

`CatalogItem`, `CatalogSnapshot`, `Change`, `ChangeSet` and `JournalEntry` are records with init-only
properties. Collections are exposed as read-only interfaces and backed by ordinally sorted immutable dictionaries.

- A snapshot is evidence of what a document said; if it could be mutated, the diff, the journal and rollback
  would all be computed against a moving target.
- Sorted storage makes serialization byte-stable, which keeps hashes (fingerprints, change ids) deterministic.
- Records get value equality. `CatalogItem` overrides it so that dictionaries compare by content and prices
  compare by value (`10.50` equals `10.5`); prices are also stored with trailing zeros removed.

Invariants live in the init accessors (normalized key, non-empty code and currency, non-negative prices), so an
invalid item cannot be constructed, including by the JSON deserializer.

## Provenance

Every item carries a `SourceRef` (file name, page, row, raw text) and every snapshot lists its source files with
their SHA-256. Changes carry the source of the new value, and the journal keeps full before/after items, so the
question "why is this price 1,390?" is answered by data rather than by memory. File names, never full paths, are
stored so snapshots can be shared without leaking a workstation's layout.

## Normalization

**Keys.** `CatalogKey.Normalize` upper-cases with the invariant culture, removes diacritics through canonical
decomposition (which also folds Turkish `Ş Ğ Ü Ö Ç İ`), maps dotless `ı` explicitly, and collapses runs of
spaces and hyphen-like characters into one space. Culture-sensitive upper-casing is avoided on purpose: on a
Turkish machine `"i".ToUpper()` is `"İ"`, which would make keys depend on where the import ran. Dots, slashes and
digits are kept, because they usually distinguish products.

The printed `Code` is stored verbatim next to the key. A pure formatting change ("NW-01" → "NW 01") is therefore
reported as a `code` field change rather than as a removal plus an addition.

**Money.** `Money` parses into `decimal` only. Separator rules: when both `.` and `,` occur, the last one is the
decimal separator; a single separator followed by exactly three digits is a thousands separator (price lists
almost never have three decimals; `0.125` is the exception and is handled); everything else is a decimal
separator. Profiles can pin `decimalComma` or `decimalPoint` when a list is ambiguous. Thousands groups are
validated (`22.0011,00` is rejected): a malformed group is the typical symptom of a mis-read PDF column, and
rejecting it turns a wrong price into a visible problem. Empty cells and dashes mean "no price", which is
different from zero.

## Duplicates are errors

When the same key occurs twice in one snapshot, the snapshot keeps both rows and the reader reports a
`duplicate-key` error with every location. The engine never picks one: "last row wins" is exactly how a wrong
price gets published. In the diff, a duplicated key becomes a single change flagged `KeyCollision`, which blocks
it from being applied. Emitting a blocked change, instead of nothing, matters: otherwise an existing product
whose row was duplicated in the new list would show up as *removed*.

## Change sets

A change is either a whole item (`added`, `removed`) or one field of an existing item (`changed`). Field
granularity lets a reviewer accept a new list price while rejecting a suspicious leather price on the same item.

Values travel as canonical strings (`price:List` = `"1390"`), so one code path hashes, compares and journals
every field type. Price changes additionally expose `delta` and `deltaPercent`.

**Deterministic ordering**: by key (ordinal), then by field rank (item, code, series, name, type, currency,
attributes, prices), then by field name. The same inputs always produce the same document.

**Stable ids**: a change id is the first 16 hex characters of SHA-256 over the JSON array
`[key, field, old, new]` (item fingerprints stand in for old/new on added and removed items; fingerprints exclude
provenance). Consequences:

- Re-running the diff after a re-read produces the same ids, so an admin UI can keep a selection.
- The id is a checksum of the change: the applier recomputes it and refuses a change file that was edited.
- 64 bits make accidental collisions within one change set practically impossible.

**Flags** are review hints, not policy: `PriceJump` (strictly above the threshold, either direction),
`PriceMissing`, `SuspiciousZero`, and the blocking `KeyCollision`. The library applies whatever ids it is given;
the CLI holds flagged changes back unless they are selected explicitly, because the CLI has no review screen.

## Apply and the journal

`ChangeApplier.Apply(target, changeSet, selectedIds, actor)`:

1. Resolves the selection (unknown or blocked ids are errors), recomputes every id, rejects malformed or
   duplicate field targets.
2. Reads the target and checks each change's precondition against the current state: an added key must be
   absent, a removed item must still exist with the same content, a changed field must still hold `old`.
3. Refuses on any conflict, listing all of them, unless `Force` is set. Force overrides *value* conflicts only;
   structural ones (adding an existing item, changing a missing one) cannot be forced, because the change set no
   longer describes the target.
4. Computes the resulting item states and hands the target the changes plus a `JournalEntry` with the full
   before/after item of every touched key, the actor, the time and the source files.

The target persists both in one unit of work and performs a compare-and-swap on the recorded "before" states,
which closes the window between the engine's read and the target's write (`TargetConcurrencyException`).

## Rollback

`Rollback(target, journalId, actor)` builds the inverse of each journaled change from the recorded item states,
not from the change file: if the apply was forced over a diverged value, the inverse restores the value that was
actually there. The inverse is checked like any apply: if a later edit touched one of those fields, rollback
refuses (unless forced) instead of overwriting the newer edit. A rollback is journaled itself (`reverts` points to
the original entry), an entry cannot be rolled back twice, and rolling back a rollback re-applies the import.

## The JSON file target

`JsonFileTarget` is a directory with `catalog.json` (a snapshot) and `journal.jsonl` (one entry per line). A lock
file serializes writers. The write order favours the audit trail: the new catalog goes to a temporary file, the
journal line is appended and flushed, then the temporary file atomically replaces `catalog.json`. A crash between
the last two steps leaves a journal entry whose effect is missing; rolling it back is refused by the optimistic
check, which is the safe outcome.

## Profiles

Profiles are data, so they are validated like input: every error is reported at once, unknown properties are
rejected (a typo must not silently change which rows are read), regular expressions are compiled up front and
run with a timeout. Text transforms are a closed list rather than an expression language; anything more complex
belongs in a reader, with tests.

## Out of scope for v1

- Fuzzy matching of renamed codes. A renamed product shows up as one removal and one addition, both reviewable.
- Currency conversion. A currency change is reported as a field change; deltas are computed per stored value.
- Multi-file snapshots and merging several price lists into one target catalog.
- Any UI. The change set and journal are designed to be rendered by the consuming application's admin panel.
