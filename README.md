# Catalog Engine

Turn supplier price lists (PDF, Excel, CSV) into a normalized catalog, see exactly what changed compared with
the live catalog, apply only the changes a person approved, and roll any import back.

Catalog Engine is a .NET 10 library plus a small CLI. It has no UI of its own: the consuming site's admin panel
is the UI, and the engine gives it everything it needs (a reviewable change set with stable ids, a journal, and
a rollback that refuses to clobber later edits).

> Status: v0.1. The core (model, normalization, diff, apply, journal, rollback, JSON file target, CLI) and the
> Excel and CSV readers are done. The PDF reader is being implemented; `read` on PDF files and `inspect-pdf`
> currently report "not implemented" (exit code 3).

## Why

A supplier sends a new price list a few times a year, as a typeset PDF or a spreadsheet nobody designed for
machines. Getting it into a live store usually means retyping or a one-off script, and both fail the same way:
a mis-read column or a duplicated row silently publishes a wrong price, and nobody can say afterwards which file
the price came from or how to undo the import.

The engine treats an import as a reviewable, reversible transaction:

- **Every value has provenance**: file, page, row and the raw text it was parsed from.
- **Nothing is merged or guessed silently**: a code that appears twice is an error, not "last row wins".
- **The diff is the unit of review**: each difference has a stable id, review flags (price jump, zero price,
  missing price, key collision) and can be approved individually.
- **Apply is optimistic and journaled**: a change only lands if the target still holds the value it was computed
  against; the journal stores the full before/after state of every touched item.
- **Rollback is exact**: it applies the inverse of a journal entry and refuses if those fields were edited since.

## Architecture

```mermaid
flowchart LR
    subgraph Sources
        PDF[PDF price list]
        XLSX[Excel workbook]
        CSV[CSV export]
    end
    Profile[[JSON profile]]
    subgraph Readers["CatalogEngine.Readers"]
        R[ReaderFactory → ICatalogReader]
    end
    subgraph Core["CatalogEngine.Core"]
        S[(CatalogSnapshot<br/>items + provenance + problems)]
        D[CatalogDiffer]
        C[(ChangeSet<br/>stable ids + flags)]
        A[ChangeApplier<br/>apply / rollback]
    end
    T[(ITarget<br/>JsonFileTarget, your DB)]
    J[(Journal)]
    UI[Admin UI or CLI review]

    PDF --> R
    XLSX --> R
    CSV --> R
    Profile --> R
    R --> S
    S --> D
    T -- current catalog --> D
    D --> C
    C --> UI
    UI -- selected ids --> A
    A -- changes + journal entry --> T
    T --- J
```

| Project | Contents |
|---|---|
| `CatalogEngine.Core` | Model (`CatalogItem`, `CatalogSnapshot`, `SourceRef`), key and money normalization, `CatalogDiffer`, `ChangeSet`, `ChangeApplier`, `ITarget` + `JsonFileTarget` + `InMemoryTarget`, profile types and loader, reader abstraction. No dependencies. |
| `CatalogEngine.Readers` | Profile-driven readers: Excel (ClosedXML), CSV (CsvHelper), PDF (PdfPig). |
| `CatalogEngine.Cli` | `catalog-engine` command-line tool. |
| `CatalogEngine.Tests` | xUnit tests, all on fabricated data. |

## Quick start

Requires the .NET 10 SDK. The solution lives in `src/`.

```bash
cd src
dotnet build
dotnet test
cd ..
```

The `samples/` folder contains two pre-built snapshots of a fictional supplier, *Northwind Seating*, as a reader
would emit them for the 2025 and 2026 editions of its price list.

```bash
alias catalog-engine='dotnet run --project src/CatalogEngine.Cli --'

# 1. A target: a folder with catalog.json + journal.jsonl, seeded with last year's catalog.
catalog-engine init demo/shop --from samples/northwind-2025.snapshot.json

# 2. What would the 2026 price list change? (report.md for people, changes.json for machines)
catalog-engine diff demo/shop/catalog.json samples/northwind-2026.snapshot.json -o demo/report.md --changes demo/changes.json

# 3. Apply every unflagged change. Flagged ones (price jump, zero or missing price) are held for review,
#    blocked ones (duplicate keys) are never applied.
catalog-engine apply demo/changes.json --target demo/shop --actor alice

# 4. Approve a flagged change explicitly by id (ids are printed in the report and by apply).
catalog-engine apply demo/changes.json --target demo/shop --only <change-id>

# 5. Inspect and undo.
catalog-engine journal --target demo/shop
catalog-engine rollback <journal-id> --target demo/shop --actor alice
```

Once the readers land, step 0 is reading the supplier file:

```bash
catalog-engine read samples/northwind-2026.csv --profile samples/profiles/northwind-csv.json -o demo/2026.json
catalog-engine inspect-pdf price-list.pdf --pages 5-7   # positioned lines, to help write a PDF profile
```

Exit codes: `0` success, `1` usage error, `2` refused or failed (conflicts, read errors), `3` not implemented yet.

### What the diff reports

| Kind | Field | Meaning |
|---|---|---|
| `added` | `item` | Key only in the new snapshot; `item` holds the full new item. |
| `removed` | `item` | Key only in the old snapshot; `item` holds the removed item. |
| `changed` | `code`, `series`, `name`, `type`, `currency`, `attr:<name>`, `price:<point>` | One field of an existing item; `old` and `new` are canonical text, `delta` and `deltaPercent` are set for prices. |

| Flag | Raised when | Effect |
|---|---|---|
| `PriceJump` | A price moves by more than `--price-jump` percent (default 15) in either direction. | Review hint; held by the CLI unless selected. |
| `PriceMissing` | A price point disappears, or an added item has no price. | Review hint; held by the CLI unless selected. |
| `SuspiciousZero` | A new price is 0. | Review hint; held by the CLI unless selected. |
| `KeyCollision` | A key occurs more than once in either snapshot. | **Blocks** the change; fix the source or profile and diff again. |

## Using the library

```csharp
var profile  = ProfileLoader.Load("profiles/northwind.json");
var reader   = ReaderFactory.Create(profile, "northwind-2026.xlsx");
var read     = reader.Read("northwind-2026.xlsx", profile);          // ReadResult(Snapshot, Problems)
if (read.HasErrors) { /* show read.Problems, stop */ }

ITarget target = new MyShopTarget(dbContext);                        // or new JsonFileTarget("catalog/")
var changes    = CatalogDiffer.Compare(target.GetSnapshot(), read.Snapshot);

// ...an admin reviews `changes` and picks ids...
var applier = new ChangeApplier();
var entry   = applier.Apply(target, changes, selectedIds, actor: "alice");
applier.Rollback(target, entry.Id, actor: "alice");                   // later, if needed
```

A target implements three members:

```csharp
public interface ITarget
{
    CatalogSnapshot GetSnapshot();
    void Apply(IReadOnlyList<Change> changes, JournalEntry entry);   // persist both in one transaction
    IReadOnlyList<JournalEntry> GetJournal();
}
```

`Apply` should verify, inside its transaction, that each `entry.Items[i].Before` still matches the stored item
and throw `TargetConcurrencyException` otherwise; it may write either the field-level `changes` or the complete
`ItemTransition.After` states. `JsonFileTarget` is the reference implementation.

## Reading Excel/CSV

The tabular readers turn a workbook (`.xlsx`, `.xlsm`, read with ClosedXML) or delimited text (`.csv`, `.tsv`,
`.txt`, read with CsvHelper) into a snapshot. Both formats share one binder, so the same rules apply to a supplier's
workbook and to its CSV export. `samples/` holds the fictional Northwind Seating 2026 list in both formats, with a
profile each:

```bash
catalog-engine read samples/northwind-2026.xlsx --profile samples/profiles/northwind-xlsx.json -o demo/2026.json
catalog-engine read samples/northwind-2026.csv  --profile samples/profiles/northwind-csv.json  -o demo/2026-csv.json
catalog-engine diff samples/northwind-2025.snapshot.json demo/2026.json
```

Both reads exit with code 2: the list repeats `NW 50` on purpose, and a duplicate key is an error. The snapshot is
still written, and the diff turns the duplicate into a blocked change. Both reads produce the same items as
`samples/northwind-2026.snapshot.json` (a test keeps it that way).

The workbook shows the layouts the reader is built for: two title rows, a two-row header (`PRODUCT CODE` merged down
over rows 3 and 4, `PRICE (USD)` merged across `LIST / FABRIC / LEATHER`), series names merged over their rows, a
formula price and a footnote. Its profile:

```jsonc
{
  "kind": "tabular", "name": "northwind-seating-xlsx", "currency": "USD",
  "sheet": "Price List",
  "headerRow": 4,                    // the lower header row; titles merged down from row 3 still label it
  "columns": {
    "code": "PRODUCT CODE", "series": "SERIES", "name": "DESCRIPTION", "type": "TYPE",
    "prices": { "List": "LIST", "Fabric": "FABRIC", "Leather": "LEATHER" },
    "attributes": { "Color": "COLOR" }
  },
  "skip": [ "^\\*" ],                // the footnote under the table
  "transforms": { "*": [ "trim", "collapse-spaces" ] }
}
```

**Finding the columns**

- The sheet is chosen by name (exact first, then ignoring case, spacing and Turkish letters) or by 1-based position;
  the first sheet when omitted.
- Headers are compared after folding case, whitespace (line breaks included) and accents, with the same rules as
  keys: `ÜRÜN KODU`, `Ürün  Kodu` and `URUN KODU` are the same header, on any machine culture.
- Every column the profile names must appear exactly once in the header row. A missing or ambiguous column is a
  `layout-mismatch` error listing the headers that were found, and nothing is read: a partial column map would
  produce items that look complete but silently lack a field.

**Reading rows**

- Rows below the header are read until the last used row. Rows whose mapped cells are all empty (blank lines,
  notes in other columns, decoration) are ignored, and so are rows without a code and without a price (section
  titles). A row with a price but no code is a `missing-code` warning.
- `skip` rules match the code cell's text (trimmed, before transforms); matching rows are reported as `skipped`.
- Transforms apply to the code and every text field. `defaults` fill fields that a row leaves empty, and transforms
  apply to them too.
- Prices are parsed with the profile's `decimalStyle` (`"₺22.001,50"`, `"$1,250.00"`, `"1.250,-"`). An empty cell
  or `-` means "no price"; a row with no price at all is still an item (the diff flags it) plus a `no-prices`
  warning. A currency marker that contradicts the profile's `currency` is an error.
- The `SourceRef` of each item holds the row number and the row's text (cells joined with ` | ` for workbooks, the
  raw record for CSV).

**Workbook cells**

- Formulas are read from the result saved in the file, which is what the supplier saw in Excel. Formulas without a
  saved result (files written by tools that do not calculate) are calculated by ClosedXML and reported once as a
  `formula-calculated` warning.
- Numbers keep their stored value for prices, never the formatted text, and their displayed text for codes and text
  fields, so a code formatted `00000` keeps its leading zeros. Values convert to `decimal` with Excel's 15
  significant digits (`0.1 + 0.2` reads as `0.3`).
- A merged range's value belongs to its first column and repeats down that column, so a series merged over five
  rows applies to all five while a heading merged across the sheet does not leak into price columns. Merges that
  start in or above the header row never fill data rows.
- Error cells (`#N/A`, `#REF!`) are `invalid-price` errors in price columns, `missing-code` errors in the code column
  and `cell-error` warnings in text columns.

**CSV text**

- Encoding: a byte order mark wins, then the profile's `encoding`, then UTF-8 if the bytes are valid UTF-8, otherwise
  windows-1254 (Excel's "CSV" on a Turkish Windows), reported as `encoding-fallback`.
- Delimiter: the profile's `delimiter`, otherwise whichever of `;`, `,` and tab splits the header row into the most
  of the profile's column names. Counting separators would be fooled by `1.450,00` prices and commas in descriptions.
- Row numbers count every line, blank ones included, so they match the row numbers Excel shows for the same file. A
  quoted field may span lines. A stray quote inside a field (`12" wide`) is a `malformed-field` warning; a quote
  that is never closed is a `malformed-field` error, because the lines after it were swallowed into one field.

**Problems the tabular readers report**

| Code | Severity | When |
|---|---|---|
| `layout-mismatch` | error | Sheet, header row or a mapped column not found, a header matching several columns, an empty sheet, or no items at all (diffed, an empty list would remove every product). |
| `invalid-price` | error | A price cell that is not an amount; the problem carries the row and the raw cell text. |
| `currency-mismatch` | error | A price marked with another currency than the profile's. |
| `duplicate-key` | error | Two rows with the same normalized code; both rows stay in the snapshot. |
| `missing-code` | error / warning | The code cell is an error value (error), or a row has a price but no code (warning). |
| `malformed-field` | error / warning | A CSV quote that is never closed (error) or a stray quote (warning). |
| `no-prices` | warning | A row with a code but no price in any price column. |
| `cell-error`, `formula-calculated` | warning | An error value in a text column; formulas the reader had to calculate. |
| `skipped`, `encoding-fallback` | info | A `skip` rule matched; a CSV file was decoded as windows-1254. |

**Limitations**

- One sheet and one header row per profile; a two-row header works through merged cells as shown above. Header
  aliases (one column known by several names across editions) are not supported.
- Legacy `.xls`, password-protected workbooks and `.ods` are not read; save as `.xlsx` first.
- Hidden rows, columns and sheets are read like visible ones.
- Currency symbols in Excel number formats are not checked; the profile's `currency` applies to numeric cells.
- Prices come from the stored number, not the rounded display: a formula showing `1,234.57` that stores
  `1234.5678` is read as `1234.5678`, and the diff shows it.

## Profiles

A profile is a JSON document describing one supplier layout. Profiles are versioned (`"version": 1`), lenient
about syntax (comments, trailing commas, property case) and strict about meaning (unknown properties are errors,
every validation error is reported at once). Full examples: [`docs/profiles/tabular.example.json`](docs/profiles/tabular.example.json)
and [`docs/profiles/pdf.example.json`](docs/profiles/pdf.example.json).

### Common settings

| Property | Type | Default | Description |
|---|---|---|---|
| `kind` | `"tabular"` \| `"pdf"` | required | Reader family. |
| `version` | int | `1` | Profile format version. |
| `name` | string | required | Recorded in snapshots and reports. |
| `currency` | ISO 4217 | required | Currency of prices without their own marker. |
| `decimalStyle` | `auto` \| `decimalComma` \| `decimalPoint` | `auto` | How to read `1.234` / `1,234`. |
| `culture` | culture name | invariant | Used by `uppercase` / `lowercase` (e.g. `tr-TR`). |
| `skip` | regex[] | `[]` | Rows whose raw code matches are skipped. |
| `defaults` | { field: text } | `{}` | Stamped on every item, e.g. `{ "attr:Brand": "Northwind Seating" }`. |
| `transforms` | { field or `*`: transform[] } | `{}` | `trim`, `uppercase`, `lowercase`, `collapse-spaces`, applied in order. |

Field paths are shared by profiles, changes and the journal: `code`, `series`, `name`, `type`, `currency`,
`attr:<name>`, `price:<point>`.

### Tabular (`.xlsx`, `.xlsm`, `.csv`, `.tsv`, `.txt`)

| Property | Type | Default | Description |
|---|---|---|---|
| `sheet` | name or 1-based index | first sheet | Workbook sheet (ignored for CSV). Names match ignoring case and accents. |
| `headerRow` | int | `1` | 1-based row holding the column titles; data starts below it. |
| `columns.code` | header | required | Column with the product code. |
| `columns.name` / `series` / `type` | header | – | Optional descriptive columns. |
| `columns.prices` | { point: header } | required | At least one, e.g. `{ "List": "PRICE (USD)" }`. |
| `columns.attributes` | { attribute: header } | `{}` | e.g. `{ "Color": "COLOR" }`. |
| `delimiter` | one character | detected | CSV only, e.g. `";"` or `"\t"`. When omitted, `;`, `,` or tab is detected from the header row. |
| `encoding` | encoding name | detected | CSV only; Windows code pages such as `windows-1254` work. When omitted: BOM, else UTF-8, else windows-1254. |

Headers are matched ignoring case, whitespace and accents (`"urun kodu"` finds `ÜRÜN KODU`), and every mapped column
must exist exactly once. See [Reading Excel/CSV](#reading-excelcsv) for how rows and cells are read.

### PDF

The reader rebuilds visual lines from positioned words (grouped by baseline within `lineMergeTolerance`, ordered
by x), so patterns are written against what the page looks like, not against the PDF's internal text order.
Each line is then classified: ignored, section header, block header, item row, or other.

| Property | Type | Default | Description |
|---|---|---|---|
| `pages` | page list | all | e.g. `"5-7,9"` or `"12-"`. |
| `lineMergeTolerance` | points | `2.0` | Baseline distance within which words form one line. |
| `columnGap` | points | – | Wider gaps become `\t` in the rebuilt line, so patterns can split on columns. |
| `row.pattern` | regex | required | Over the whole line. Named groups `code` (required), `name` (alias `desc`), `type`, `series`. |
| `row.prices` | { group: point } | required | Price groups. A line without at least one parsed price is not an item, so captions that repeat a code are ignored. |
| `row.attributes` | { group: attribute } | `{}` | Extra captured groups. |
| `columns` | [{ name, minX, maxX }] | `[]` | Optional anchors: the words of a matched row whose centre falls in the range replace the group with the same name. |
| `section` | header rule | – | e.g. series headings; `field` defaults to `series`. |
| `block` | header rule | – | e.g. a material line; `field` is required (`"attr:Material"`). Reset by each section. |
| `ignore` | regex[] | `[]` | Footers, URLs, page numbers. |

A header rule is `{ "pattern": "...", "field": "...", "minFontSize": 14, "maxFontSize": 30 }`; its text (group
`value`, or the whole match) is carried into the following rows until the next header of the same rule.

## Design decisions

The reasoning is in [docs/DESIGN.md](docs/DESIGN.md). In short:

- **Immutable records** for items, snapshots, changes and journal entries; a snapshot is evidence.
- **Keys are normalized, codes are not**: `NW-01`, `nw 01` and `NW  01` share the key `NW 01`; the printed code
  is kept verbatim, and a pure formatting change shows up as a `code` change.
- **`decimal`, never `double`**, with strict thousands-group validation, because a mis-read column usually shows
  up as a malformed number.
- **Deterministic diff ids** (hash of key, field, old and new value) so a selection survives a re-run and an
  edited change file is rejected.
- **Optimistic concurrency twice**: field-level expectations checked by the engine, compare-and-swap of whole
  item states inside the target.
- **Rollback from recorded state**, not from the change file, so it is exact even after a forced apply.

## Local package feed

The two libraries are published as local NuGet packages:

```bash
dotnet pack src/CatalogEngine.slnx -c Release -o artifacts
# → artifacts/CatalogEngine.Core.0.1.0.nupkg, artifacts/CatalogEngine.Readers.0.1.0.nupkg
```

In the consuming solution, add the folder as a package source (for example in its `nuget.config`):

```xml
<packageSources>
  <add key="catalog-engine-local" value="../catalog-engine/artifacts" />
</packageSources>
```

and reference `CatalogEngine.Core` / `CatalogEngine.Readers` version `0.1.0`.

NuGet caches a package by id and version. After re-packing the same version, clear the cached copy
(`dotnet nuget locals global-packages --clear`) or, better, bump `<Version>` in `Directory.Build.props`.

## Repository conventions

- C# / .NET 10, nullable enabled, warnings as errors, central package management with transitive pinning.
- `dotnet list src/CatalogEngine.slnx package --vulnerable --include-transitive` must stay clean.
- Tests and samples use fabricated catalogs only.

## License

To be decided by the author. Until a license is added, all rights are reserved.
