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

**Keys.** `CatalogKey.Normalize` upper-cases with the invariant culture, removes diacritics through compatibility
decomposition (NFKD, which also folds Turkish `Ş Ğ Ü Ö Ç İ` and full-width forms such as `ＮＷ-０１`), drops format
characters nobody sees (zero-width space and joiners, soft hyphen, byte order mark, bidirectional controls), maps
dotless `ı` explicitly, and collapses runs of spaces and hyphen-like characters into one space. Culture-sensitive
upper-casing is avoided on purpose: on a Turkish machine `"i".ToUpper()` is `"İ"`, which would make keys depend on
where the import ran. Dots, slashes and digits are kept, because they usually distinguish products. Text that
`string.Normalize` refuses (a lone surrogate, U+FFFE) becomes U+FFFD in the key instead of aborting the read.

The printed `Code` is stored verbatim next to the key. A pure formatting change ("NW-01" → "NW 01") is therefore
reported as a `code` field change rather than as a removal plus an addition.

Separators stay significant: `NW01` and `NW 01` are different keys, because folding them could merge two real
products. When one appears only in the old snapshot and the other only in the new one, the differ flags both the
removal and the addition `LikelyRename` (a review hint, held by the CLI) instead of guessing. Folding has a cost in
the other direction too: `ŞK-10` and `SK-10` share the key `SK 10`, and two such rows in one list are reported as
a duplicate key and blocked like any other collision.

**Money.** `Money` parses into `decimal` only. Separator rules: when both `.` and `,` occur, the last one is the
decimal separator; a single separator followed by exactly three digits is a thousands separator (price lists
almost never have three decimals; `0.125` is the exception and is handled); everything else is a decimal
separator. Profiles can pin `decimalComma` or `decimalPoint` when a list is ambiguous. Thousands groups are
validated (`22.0011,00` is rejected): a malformed group is the typical symptom of a mis-read PDF column, and
rejecting it turns a wrong price into a visible problem. Empty cells and dashes mean "no price", which is
different from zero.

Spaces need more care, because "310 320" is far more often two prices that ran together than one price. A space
groups thousands only when it is a no-break space (U+00A0, U+202F, which number formatting inserts on purpose) or
the profile sets `spaceThousands`, and then only in valid three-digit groups of an amount with a decimal part
(`1 250,00`, `1 250,-`). Without a decimal part, space-separated digits are rejected even with the opt-in. The
whole-amount form `1.250,-` is checked the same way: the dash must follow the decimal separator and what precedes it
must be a valid whole amount, so `1.25,-` is rejected rather than read as 1.25. A currency marker ends an amount
for the same reason: `$310$320` or `310TL320` is two prices, not 310,320, and is rejected.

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
`PriceMissing`, `SuspiciousZero`, `Removed`, `CurrencyChanged`, `LikelyRename` (an added and a removed key that
differ only in separators), and the blocking `KeyCollision`. The library applies whatever ids it is given; the CLI
holds flagged changes back unless they are selected explicitly, because the CLI has no review screen.

- **Removals are flagged.** A reader that skips a row (a blank code cell, a "price on request" line, a price it
  rejected) produces exactly the same diff as a discontinued product. Deleting live products is the most expensive
  mistake an import can make, so it always needs a person.
- **A currency change is one unit.** When an item's currency changes, the currency change and every price change of
  that item carry `CurrencyChanged`, and the applier refuses a selection that contains only some of them: either
  half alone leaves amounts labelled with the wrong currency (22,001 "USD"). No delta, percentage or `PriceJump` is
  computed across currencies; 22,001 TRY to 650 USD is not a 97% drop.
- **Flags are derived, never trusted.** Flags depend only on a change's content, the other changes of the change set
  (the same item's changes for `CurrencyChanged`, the other side's keys for `LikelyRename`) and the change set's
  threshold. They are deliberately not part of the id (the id names a difference; reviewing it under another
  threshold must not rename it). Instead, `ChangeApplier.Verify` derives them again before anything is selected and
  refuses a file whose flags differ, so stripping `"flags"` from a change file cannot release a held change. The
  threshold stays an explicit, visible review setting. `source` and `note` are informational and not covered
  either; the applier copies `source` into the target as provenance.

## Apply and the journal

`ChangeApplier.Apply(target, changeSet, selectedIds, actor)`:

1. Verifies the whole change set (every id and every flag recomputed from content), refuses a change set computed
   from a snapshot with read errors unless allowed explicitly, resolves the selection (unknown or blocked ids are
   errors), refuses part of a currency change, and rejects malformed or duplicate field targets.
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
the original entry), an entry cannot be rolled back twice while that rollback is in effect, and rolling back a
rollback re-applies the import and puts the original entry back in effect (`JournalHistory` works out which entries
are currently undone). Every entry also records the catalog's source file list before and after the operation;
targets apply the difference, so a rollback removes the source files its import added, and a file another writer
added in the meantime is kept. A change set applied in steps (the unflagged changes first, a held one later) adds
its file with the first step only, so a rollback judges the file by use: it stays while another apply from it is in
effect and goes with the last one; files the catalog started with are never removed.

## The JSON file target

`JsonFileTarget` is a directory with `catalog.json` (a snapshot) and `journal.jsonl` (one entry per line). A lock
file serializes writers. The write order favours the audit trail: the new catalog goes to a temporary file, the
journal line is appended and flushed, then the temporary file atomically replaces `catalog.json`. A crash between
the last two steps leaves a journal entry whose effect is missing; rolling it back is refused by the optimistic
check, which is the safe outcome.

## Profiles

Profiles are data, so they are validated like input: every error is reported at once, unknown properties are
rejected (a typo must not silently change which rows are read), regular expressions are compiled up front and
run with a timeout. The same goes for names inside a property: a PDF column anchor or a named group that nothing
reads, or a mapping to a numbered group (which is never read), is an error rather than a field that stays empty. Text transforms are a closed list rather than an expression language; anything more complex
belongs in a reader, with tests.

## Reading spreadsheets and CSV

**Readers produce cells, one binder applies the profile.** `ExcelReader` (ClosedXML) and `CsvReader` (CsvHelper)
only turn a file into rows of cells; `TabularBinder` maps columns, parses prices and reports problems. A supplier's
workbook and its CSV export therefore follow the same rules, and a test reads both into the same items.

**A column map is all or nothing.** Every column the profile names must appear exactly once in the header row,
compared with the same folding rules as keys. A missing or ambiguous column stops the read with the headers that
were found: a partial map would produce items that look complete but silently lack a field.

**Store what the supplier stored, read it as the supplier saw it.** Prices come from the cell's stored number (the
saved formula result), never its formatted text, while codes and text fields keep their displayed text, so a code
formatted `00000` keeps its leading zeros. A merged range belongs to its first column and repeats down it: a series
merged over five rows labels all five, and a title merged across the sheet does not leak into price columns.

The stored number is not the whole story, though: the number format holds the currency and the precision the
supplier saw. So the format is parsed too. A currency it names (`[$€-407]`, `"₺"`, `[$USD]`, or a word in its
literal text: `"EURO"`, `"Avro"`, `"Dolar"`, `"Türk Lirası"`) must match the profile's, exactly as a marker in CSV
text must. Words are folded like keys, so case, diacritics and the Turkish dotless i do not matter, and a word that
several currencies share ("Dollar") is checked against all of them rather than guessed. A format naming two
currencies, an unknown symbol or a minor unit ("kuruş", which would make 125000 mean 1,250 lira) is an error, and a
built-in currency format (whose symbol depends on the computer opening the file) is a warning. Percent and
date formats are never prices. The stored value is rounded to the decimals the format shows, so a formula shown as
`792.03` is not published as `792.033644859813`; General cells round to the currency's minor unit. Each read
reports its roundings once, as a warning when the price on screen differs from the price read (a format that hides
cents, or General showing extra decimals).

**Detection by meaning, not by counting.** Without a profile `delimiter`, the CSV reader picks the separator that
splits the header row into the most of the profile's column names; counting separators would be fooled by
`1.450,00` prices and commas in descriptions. Encoding follows a fixed order (byte order mark, profile, valid
UTF-8, then windows-1254) and the fallback is reported. Row numbers count blank lines so they match what Excel shows.
A row whose field count differs from the header's is an error and is not read: an unquoted `1,250.00` in a
comma-separated file shifts every later column by one, and the shifted row would otherwise look complete.

**An empty read is an error.** As with PDFs, a sheet that yields no items would diff as "every product removed".

## Reading PDFs

**Positions, not text order.** A PDF content stream is a list of drawing operations, and producers draw tables in
whatever order suits them: column by column, block by block, captions last. Extracted text in stream order is
therefore not a sequence of rows. The reader takes PdfPig's words with their coordinates and rebuilds visual lines:
words join a line when their baseline is within `lineMergeTolerance` of the line's *mean* baseline, then sort by x.
Comparing with the mean rather than the previous word matters: with neighbour-to-neighbour comparison, a slowly
drifting run of baselines would chain several rows into one. Words printed twice at the same spot (fake bold) are
kept once, or a heading would read "ARIA ARIA".

The geometry (`PdfLineBuilder`) is pure and independent of PdfPig, so it is tested with hand-made words, and
`PdfLayoutDocument` is the only class that touches the PDF library.

**One fixed classification order** (ignore, section, block, row) keeps profiles predictable: a line is never two
things, and an author can tell from the profile alone what wins.

**Headers are state, rows are values.** Section and block text is carried forward across page breaks, because real
sections run over several pages without repeating their heading. A section clears the block below it. When the
same field is filled from several places, the most specific wins: the row's own group, then the block, then the
section, then the profile's `defaults`.

**A row without a price is still an item.** A "price on request" row that is left out of the snapshot looks to the
diff exactly like a discontinued product: it would show up as a removal, which is held for review but tells the
reviewer the wrong story. So a matched row whose price cells are all empty becomes an item without prices plus a
`no-prices` warning, as in the tabular readers, and the diff flags the missing prices for review. Captions under product photos repeat codes too,
which is why profiles make the price cells required: a caption then does not match the row pattern. It is not
silently text either: a line that starts with a code but is not a row is a `possible-row` warning, until the
author adds it to `ignore`. A list in which no row has a price at all is an error, because it usually means price
anchors that no longer line up, and diffed it would remove every price.

**Positions beat patterns.** Regular expressions cannot tell which column an empty cell belongs to: a lazy pattern
moves the next number into it, and the result looks plausible. Column anchors assign words by their horizontal
centre and replace the regex group of the same name, including clearing it when the cell is empty. The pattern then
only has to recognise a row. Pages with two tables side by side are handled the same way one level up: `regions`
read each band separately, so each table keeps its own headers. Splitting one line into several matches was
rejected because headers would still mix between the tables.

**One line, one row.** When a page needs regions but the profile has none, a line holds a row of each table, and a
lazy description group happily swallows the right-hand row: the left product gets the right one's name and prices,
and the right one disappears. The reader therefore checks every matched row for a second one: `row.pattern`
matching again after the first match (or, with anchors, in words beyond the anchored table), or a code-shaped word
outside the code group (in text no field reads, or in any captured text field). "Code-shaped" is defined by the
profile itself, as the body of its `code` group, rather than by a built-in guess: the author controls it, and a
group too loose to tell codes from words fails loudly on the first row instead of quietly on the hundredth. Such a
line is an error for every row on it, and none of it is read.

Codes alone miss a right-hand row whose code has another shape (`NW-51` next to `NW 01`) or that has none ("Armrest
kit"), and those cases publish wrong prices rather than lose a row. So the reader also asks whether the text up to a
word of the name is already a complete row: the profile's own pattern, matched against that prefix, finding at least
two price cells inside what the full match calls the name. A name rarely holds as many price-shaped numbers as a row
has prices, and when it does the remedy is a more specific price group. One price cell is not enough evidence: "Desk
1600 mm 1.250" and "Aria 1.250 Armrest kit 120" have the same shape, so one-price layouts rely on the code checks and
on `regions`.

Some catalogues do mention codes in names, or use numeric codes next to dimensions. `row.allowCodesInText` accepts a
code-shaped word inside a text field, but only where the text before it is not a complete row, so the switch does not
let a side-by-side line through when the left row is complete. Text that no field reads is checked either way: a
pattern ending in `.*` with column anchors otherwise consumes the right-hand table without reading or reporting it.

**Partial rows are not published.** A row with an unreadable price, a currency marker that contradicts the profile,
or a price point read twice with different amounts produces an error and no item. Keeping the row with fewer
prices would turn a reading problem into a "price removed" change. Price cells printed so close together that the
PDF library returns one word ("1.250,001.300,00") are an error too, whether or not the line matched the pattern: a
strict pattern would otherwise turn the row into plain text, and a loose one would shift its columns. A word only
counts as glued when every part is a well-formed amount of one kind with the same separators (all with two decimals,
or all whole amounts with thousands groups, each optionally marked with a currency before or after it), so a
malformed single amount is still reported as `invalid-price`. Every such error carries the row's key, so the product
it concerns is known. A read that yields no items at all is an error too: an empty snapshot would diff as "every
product removed".

**Read errors travel with the snapshot.** A snapshot stores the problems of its read, and the differ and the applier
refuse one with errors (other than duplicate keys, which stay in the items and are blocked by the differ) unless
the caller allows it explicitly: the rejected row is absent, and without its error the diff would call it removed.

**What the author sees is what the reader does.** `inspect-pdf --profile` and the reader run the same
`PdfLineInterpreter`, so the labels and fields in the inspection are exactly what `read` stores.

**Streaming.** Pages are parsed one at a time through `PdfLayoutDocument.ReadPage`; nothing of a page outlives the
call. The file's bytes are held once by `SourceDocument`, which hashes them for provenance. Parsing errors inside a
page are reported with the page number, and malformed files become a `CatalogEngineException` instead of whatever
the parser threw.

**Testing without fonts in the repository.** PdfPig's standard 14 fonts cannot encode Ş, Ğ, İ, ı or ₺, and
committing a real font would bring a third-party license into the repository. The tests generate a minimal
TrueType font in memory (every glyph a box) and embed it with PdfPig's document builder; PdfPig writes a ToUnicode
map, so extraction returns exactly the Unicode that was written. The sample PDF is produced by a small generator
whose layout code is compiled into the tests; since PdfPig stamps a random document id, the test compares the
rebuilt lines of the committed file with freshly generated ones instead of bytes.

## Out of scope for v1

- Fuzzy matching of renamed codes. A renamed product shows up as one removal and one addition, both reviewable;
  only the separator-only case (`NW01` → `NW-01`) is paired, as `LikelyRename`.
- Currency conversion. A currency change is reported as a flagged unit with the item's price changes; no deltas
  are computed across currencies.
- Multi-file snapshots and merging several price lists into one target catalog.
- OCR. Scanned PDFs without a text layer have to be converted before they can be read.
- Any UI. The change set and journal are designed to be rendered by the consuming application's admin panel.
