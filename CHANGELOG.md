# Changelog

All notable changes to Catalog Engine. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and versions follow [Semantic Versioning](https://semver.org/) (before 1.0, a minor version may break the API).

## 0.2.0 - 2026-10-19

### Added

- **Studio** (`CatalogEngine.Studio`): the engine's own local web app (Razor Pages, SQLite, English and Turkish).
  Workspaces (one store each: a Catalog Target API store with an API key encrypted at rest, or a JSON file target
  for trials), supplier profiles (upload, validate, view and edit, PDF inspection with every line labelled on the
  rendered page), import (read summary with the reader's problems; a read with errors cannot be compared), review
  (changed, new, removed and flagged tabs, filters, held and blocked changes, PDF source preview with the row
  highlighted), apply (nothing is written when the store changed since the comparison) and history with rollback.
  Listens on `127.0.0.1` and refuses any other address without basic auth. A Northwind demo workspace is seeded on
  first start.
- **`CatalogEngine.Connectors.Rest`**: `RestTarget`, an `ITarget` over the Catalog Target API; the store's receipt
  is kept in the journal entry (`JournalEntry.TargetReceiptId`).
- `PdfInspector.InspectPage` returns the labelled lines of one page, for a visual inspection or a source preview.

### Changed

- **Duplicate keys in a target.** `ChangeApplier` refused every apply and rollback when the target held a key more
  than once. A store reached over the API can hold two items that fold into one catalog key (`NW 01` and `NW-01`),
  and one such pair locked the whole store. Now only a change to a duplicated key is refused (the diff already blocks
  it as `KeyCollision`); every other change goes through. `InMemoryTarget` and `JsonFileTarget` keep one item per
  key and still refuse to write while they hold a duplicate.
- **`RestTarget` holds a value the store locked after the comparison**: an apply whose change was reviewed without
  the `TargetLocked` flag is refused when the store's current locks cover it. Rollbacks are not held.

- **Catalog Target API v1** (`docs/target-api-v1.md`, `docs/target-api-v1.openapi.json`): the neutral contract
  between the engine and a store. `GET snapshot` (items with key, code, series, name, type, attributes, prices as
  decimal strings, currency, active, locks; plus an etag), `POST changes` (a change set applied all or nothing, each
  change checked against the old value it expects; `409` lists every conflict; replaying a change set id returns the
  original receipt), optional `GET health`, Bearer API keys. Removal is deactivation; nothing is deleted.
- **`CatalogEngine.Connectors.Contract`**: wire types, value rules (`TargetValues`), a typed client
  (`TargetApiClient`), an in-memory `ReferenceTarget` that follows the document, and `TargetConformance`, a kit that
  checks any store over HTTP (authentication, snapshot shape, creation, field changes, numeric price comparison,
  atomic conflicts, validation, idempotency, deactivation, health, locks). It does not reference the engine.
- **`TargetLocked` flag.** `CatalogSnapshot.Locks` holds the values a target protects (field paths, `price:*`,
  `attr:*`, `active`, `item`); the differ flags every change they cover, the CLI holds it until selected, and the
  change set records the locks it was judged by (`old.locks`) so the applier verifies the flag like any other.

## 0.1.1 - 2026-10-15

Safety fixes from a review of 0.1.0. Each one closes a way in which a wrong price, a lost row or an unreviewed
change could reach a live catalog without anyone being told.

### Fixed

- **F1, currency changes.** A currency change and every price change of the same item are flagged
  `CurrencyChanged`, held by the CLI and applied together or not at all. No delta, percentage or `PriceJump` is
  computed across currencies (22,001 TRY to 650 USD is not a 97% drop).
- **F2, rows that were not read.** Removals are flagged `Removed` and held by the CLI. A snapshot keeps the problems
  of its read, and `diff`, `apply` and `init` refuse read errors (other than duplicate keys, which the differ blocks)
  unless `--allow-errors` / `AllowSnapshotErrors` is given; the report then lists them. The PDF reader reads a row
  with a code but no prices as an item without prices plus a `no-prices` warning, a price without a code is an error,
  every row problem carries the row's key, and a read in which no row has a price is a `layout-mismatch` error.
- **F3, two rows on one PDF line.** A line holding more than one row is a `multiple-rows-in-line` error for every
  row on it, and nothing on it is read. A second row is found when the row pattern matches again (also in words
  beyond the anchored table), when a code-shaped word sits in a text field or in text no field reads, or when the
  text up to a word of the name is already a complete row with several prices (which catches a right-hand row with
  another code format or no code). New `row.allowCodesInText` accepts codes in names without letting two rows
  through. Prices printed without a gap are a `glued-prices` error (with decimals, as whole amounts with thousands
  groups, and with currency signs before or after), and text lines that start with a code are `possible-row`
  warnings.
- **F4, CSV row width.** A row with more or fewer fields than the header is a `field-count` error and is not read.
- **F5, Excel number formats.** The currency a price cell's format names (symbol, ISO code, `[$€-407]`, or a word
  such as `"EURO"`, `"Avro"`, `"Dolar"`, `"Türk Lirası"`) must match the profile's; a word shared by several
  currencies ("Dollar") accepts any of them. Two currencies, an unknown symbol, a minor unit (`"kuruş"`), percent and
  date formats are errors; built-in currency formats are a `currency-unchecked` warning. Prices are rounded to the
  decimals shown (or the currency's minor unit in General format), reported as `price-rounded`.
- **F6, edited change files.** `ChangeApplier.Verify` re-derives every change's flags from its content and the
  file's threshold, and the applier and the CLI refuse a change file whose flags were removed or edited.
- **F7, keys.** Keys fold full-width and other compatibility forms and drop invisible characters (zero-width space,
  soft hyphen, byte order mark). Codes that differ only in separators (`NW01` / `NW-01`) stay different keys and are
  paired as `LikelyRename`, held by the CLI with a note naming the other half.
- **F8, money.** A plain space groups thousands only with the profile setting `spaceThousands`, and a space-grouped
  amount needs a decimal part, so "310 320" is never one number. `1.25,-` is rejected, and so is a currency marker
  between two numbers (`$310$320`, `310TL320`).
- **F9, PDF profile validation.** Numbered groups in `row.prices` / `row.attributes`, anchors that nothing reads and
  unused named groups are rejected when the profile is loaded.
- **F10, CLI robustness.** Permission errors and unexpected exceptions end with a message and exit code 2, null lists
  and entries in JSON input fail with a clear message, and empty arguments (`--only ""`, which used to mean "no
  selection") are usage errors.
- **F11, rollback state.** The journal records the catalog's source file list before and after each operation;
  rollback restores it, keeps a file while another applied step from it is in effect, and rolling back a rollback
  puts the original entry back in effect.
- **F12, packages.** Release builds set `ContinuousIntegrationBuild`, so the packed DLLs carry `/_/...` paths instead
  of the packing machine's directories.

### Also changed

- The CLI's hint for a held change names the whole unit to approve (a currency change, both halves of a rename).
- The Markdown report shows flags for removals and a note column wherever a change has a note.
- A price move too large for a decimal percentage (0.0001 to 1e25) is flagged `PriceJump` instead of throwing.

### Upgrade notes

- Change files written by 0.1.0 must be diffed again: their flags are verified and removals now carry `Removed`.
- Flag values: `CurrencyChanged` = 16, `Removed` = 32, `LikelyRename` = 64.
- Snapshots whose keys contain characters the new key folding changes (a soft hyphen or zero-width space inside a
  code) no longer load; read the source again, or re-key the stored catalog.
- CSV files with short rows (old Excel exports drop trailing delimiters) are now rejected row by row; re-export them
  with every delimiter.
- Profiles whose prices use plain spaces as thousands separators need `"spaceThousands": true`.

## 0.1.0 - 2026-10-15

Initial release.

### Added

- `CatalogEngine.Core`: catalog model with provenance, key and money normalization, `CatalogDiffer` with stable
  change ids and review flags, `ChangeApplier` with optimistic concurrency, a journal and exact rollback,
  `JsonFileTarget` and `InMemoryTarget`, JSON profiles and the reader abstraction.
- `CatalogEngine.Readers`: profile-driven readers for Excel (ClosedXML), CSV (CsvHelper) and PDF (PdfPig), plus
  `inspect-pdf` for writing PDF profiles.
- `catalog-engine` CLI: `read`, `diff`, `apply`, `rollback`, `init`, `journal`, `inspect-pdf`.
- Fabricated *Northwind Seating* samples and a recorded end-to-end demo (`docs/DEMO.md`).
