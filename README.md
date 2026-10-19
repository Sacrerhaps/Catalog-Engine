# Catalog Engine

Turn supplier price lists (PDF, Excel, CSV) into a normalized catalog, see exactly what changed compared with
the live catalog, apply only the changes a person approved, and roll any import back.

Catalog Engine is a .NET 10 library, a small CLI and **Studio**, a local web app that walks a person through an
import: read the file, review what would change, apply the selected changes, roll back. A store is reached only
through the neutral [Catalog Target API](docs/target-api-v1.md), so the engine never depends on one store's code;
a site that would rather build the review into its own admin panel gets everything it needs from the library (a
reviewable change set with stable ids, a journal, and a rollback that refuses to clobber later edits).

> Status: v0.2.0. The core (model, normalization, diff, apply, journal, rollback, JSON file target, CLI), the
> Excel, CSV and PDF readers (with `inspect-pdf`), the Catalog Target API contract with its REST connector, and
> [Studio](#studio) are done. [docs/DEMO.md](docs/DEMO.md) records a run of every CLI command on the bundled
> samples; [CHANGELOG.md](CHANGELOG.md) lists what each version added and fixed.

## Why

A supplier sends a new price list a few times a year, as a typeset PDF or a spreadsheet nobody designed for
machines. Getting it into a live store usually means retyping or a one-off script, and both fail the same way:
a mis-read column or a duplicated row silently publishes a wrong price, and nobody can say afterwards which file
the price came from or how to undo the import.

The engine treats an import as a reviewable, reversible transaction:

- **Every value has provenance**: file, page, row and the raw text it was parsed from.
- **Nothing is merged or guessed silently**: a code that appears twice is an error, not "last row wins".
- **The diff is the unit of review**: each difference has a stable id, review flags (price jump, zero price,
  missing price, removal, currency change, key collision) and can be approved individually.
- **A bad read stops the pipeline**: a snapshot keeps the problems its reader reported, and `diff` and `apply`
  refuse one with read errors unless told otherwise, because a rejected row is simply missing from it.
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
| `CatalogEngine.Connectors.Contract` | The neutral [Catalog Target API v1](docs/target-api-v1.md) ([OpenAPI](docs/target-api-v1.openapi.json)) through which the engine reaches a live store: wire types, value rules, a typed client, an in-memory reference target, and a conformance kit that checks any store over HTTP. No dependency on the engine; a store implements the API with its own code. |
| `CatalogEngine.Connectors.Rest` | `RestTarget`: an `ITarget` for any store that serves the Catalog Target API, with the store's receipts kept in the journal. |
| `CatalogEngine.Studio` | The local web app (ASP.NET Core Razor Pages, SQLite, English and Turkish). See [Studio](#studio). |
| `CatalogEngine.Tests`, `CatalogEngine.Studio.Tests` | xUnit tests, all on fabricated data. |

## Studio

Studio is the engine's own user interface. It runs on your computer and keeps everything in one data folder.

```bash
dotnet run --project src/CatalogEngine.Studio    # http://127.0.0.1:5310
```

On first start it creates a **Northwind demo** workspace (last year's catalog in a JSON file target, plus the three
sample profiles), so the whole flow can be tried with no store and no files of one's own.

- **Workspace**: one store. Either a store that serves the Catalog Target API (base URL and API key; the key is
  encrypted with ASP.NET Core Data Protection and never shown again) or a JSON file target in the data folder, for
  trials. Once a workspace has a history with a store, its address cannot change, and a new address always needs
  the key again.
- **Profiles**: upload or paste a supplier profile; the engine's loader validates it. Open one to edit its JSON.
  For a PDF profile, *Inspect a PDF* draws a page with every reconstructed line boxed and labelled with what the
  profile makes of it (item, section, block, ignored, no-price, rejected, ...), which is how a profile is tuned.
- **Import**: upload a price list and pick a profile. *Read* lists the items and the reader's problems; a read with
  errors cannot be compared. *Compare with the store* fetches the store's current catalog and diffs it.
- **Review**: changes grouped as changed, new, removed and flagged, filterable by text and flag. Unflagged changes
  start selected; flagged ones are held until a person selects them; blocked ones can never be applied. For a PDF,
  every row links to the page with that row highlighted.
- **Apply** sends the selection; if the store changed since the comparison, nothing is applied and the conflicts are
  listed. **History** shows every apply and rollback; a rollback applies the exact inverse and refuses when those
  values were edited since.

Configuration (`appsettings.json`, section `Studio`, or environment variables such as `Studio__DataDirectory`):

| Setting | Default | Meaning |
|---|---|---|
| `DataDirectory` | the user's local app data folder, `CatalogEngine.Studio` | Database, JSON file targets, uploaded files, rendered pages, encryption keys. |
| `SeedDemo` | `true` | Create the Northwind demo workspace on first start. |
| `MaxUploadMegabytes` | `64` | Largest upload. |
| `PreviewDpi` | `110` | Resolution of rendered PDF pages. |
| `BasicAuth:Username`, `BasicAuth:Password` | empty | HTTP basic authentication. Studio listens on `127.0.0.1` unless told otherwise and refuses any other address without it. |

PDF pages are rendered with PDFtoImage (PDFium), bundled for Windows, Linux and macOS; a page larger than about
4,000 × 4,000 pixels at the preview resolution is drawn at a lower one.

Security notes. On loopback, Studio answers only the host names `localhost`, `127.0.0.1` and `[::1]` (unless
`AllowedHosts` says otherwise), so a web page whose own name resolves to 127.0.0.1 cannot drive it from the browser.
The Data Protection keys that encrypt store API keys live in the data folder's `keys` directory; on macOS and Linux
they are not encrypted themselves, so anyone who can read the data folder can read the API keys: keep it in your
own account. Basic auth sends the password with every request; before listening on a network address, put Studio
behind HTTPS (a reverse proxy).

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

# 3. Apply every unflagged change. Flagged ones (price jump, zero or missing price, removal, currency change)
#    are held for review, blocked ones (duplicate keys) are never applied.
catalog-engine apply demo/changes.json --target demo/shop --actor alice

# 4. Approve a flagged change explicitly by id (ids are printed in the report and by apply).
catalog-engine apply demo/changes.json --target demo/shop --only <change-id>

# 5. Inspect and undo.
catalog-engine journal --target demo/shop
catalog-engine rollback <journal-id> --target demo/shop --actor alice
```

Step 0 is reading the supplier file into a snapshot. `samples/` holds the 2026 list above as a workbook and as its
CSV export, plus a separate typeset PDF price list in lira (details in [Reading Excel/CSV](#reading-excelcsv) and
[Reading PDF price lists](#reading-pdf-price-lists)):

```bash
catalog-engine read samples/northwind-2026.xlsx --profile samples/profiles/northwind-xlsx.json -o demo/2026.json
catalog-engine read samples/northwind-2026.csv  --profile samples/profiles/northwind-csv.json  -o demo/2026-csv.json
catalog-engine inspect-pdf samples/northwind-pricelist.pdf --pages 1   # positioned lines, to help write a PDF profile
catalog-engine read samples/northwind-pricelist.pdf --profile samples/profiles/northwind-pdf.json -o demo/2026-pdf.json
```

The two tabular reads exit with code 2 on purpose: the list repeats `NW 50`, a duplicate key is an error, and the
snapshot is still written so the diff can show it as a blocked change.

A snapshot keeps every problem its read reported (`problems`). `diff` refuses a snapshot with read errors, and
`apply` refuses a change set computed from one, because a row the reader rejected (an unreadable price, a currency
marker that contradicts the profile) is missing from the snapshot and would otherwise be diffed as a removal or an
unchanged price. Duplicate keys are the exception: both rows stay in the snapshot and the diff blocks the key itself.
`--allow-errors` overrides the refusal, once at `diff` (the report then lists the errors) and again at `apply`.

Exit codes: `0` success, `1` usage error, `2` refused or failed (conflicts, read errors).

### What the diff reports

| Kind | Field | Meaning |
|---|---|---|
| `added` | `item` | Key only in the new snapshot; `item` holds the full new item. |
| `removed` | `item` | Key only in the old snapshot; `item` holds the removed item. |
| `changed` | `code`, `series`, `name`, `type`, `currency`, `attr:<name>`, `price:<point>` | One field of an existing item; `old` and `new` are canonical text, `delta` and `deltaPercent` are set for prices. |

| Flag | Raised when | Effect |
|---|---|---|
| `PriceJump` | A price moves by more than `--price-jump` percent (default 15) in either direction, in the same currency. | Review hint; held by the CLI unless selected. |
| `PriceMissing` | A price point disappears, or an added item has no price. | Review hint; held by the CLI unless selected. |
| `SuspiciousZero` | A new price is 0. | Review hint; held by the CLI unless selected. |
| `Removed` | An item is missing from the new snapshot (often a row the reader skipped, not a discontinued product). | Review hint; held by the CLI unless selected. |
| `CurrencyChanged` | The item's currency changes; set on the currency change and on every price change of that item. | Held by the CLI unless selected; the currency change and its price changes are applied together or not at all, and no delta or percentage is computed across currencies. |
| `LikelyRename` | An added and a removed key differ only in separators (`NW01` / `NW-01`). Both changes are flagged, with a note naming the other half. | Review hint; held by the CLI unless selected. Apply both to replace the item, or neither. |
| `TargetLocked` | The old snapshot's `locks` (values a target protects, see [Catalog Target API v1](docs/target-api-v1.md)) cover the change's field, or the item's listing for an added or removed item. | Review hint; held by the CLI unless selected. The locks the flags were derived from are recorded in the change set (`old.locks`). |
| `KeyCollision` | A key occurs more than once in either snapshot. | **Blocks** the change; fix the source or profile and diff again. |

Flags are not part of the change id. `apply` derives every change's flags again from its content and the change
set's `priceJumpThresholdPercent` and `old.locks`, and refuses a change file whose flags differ, so deleting `"flags"` from
`changes.json` cannot release a held change. The threshold itself is a visible review setting (it is printed in the
report); choosing another one means running `diff --price-jump` again.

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
| `spaceThousands` | bool | `false` | Plain spaces group thousands (`1 250,00`). No-break spaces always do; either way a space-grouped price needs a decimal part, so `310 320` is never one number. |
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
Each line is then classified, in this order: ignored, section header, block header, item row, or other text.
See [Reading PDF price lists](#reading-pdf-price-lists) for the workflow.

| Property | Type | Default | Description |
|---|---|---|---|
| `pages` | page list | all | e.g. `"5-7,9"` or `"12-"`. |
| `lineMergeTolerance` | points | `2.0` | Baseline distance within which words form one line. |
| `columnGap` | points | – | Wider gaps become `\t` in the rebuilt line, so patterns can split on columns. |
| `regions` | [{ minX, maxX }] | `[]` | Vertical bands read one after another, for pages with price tables side by side. Words outside every band are not read; bands must not overlap. |
| `row.pattern` | regex | required | Over the whole line. Named groups `code` (required), `name` (alias `desc`), `type`, `series`; every other named group must be mapped below. The body of `code` also defines what a code looks like (see [two rows on one line](#when-the-layout-fights-back)). |
| `row.prices` | { group: point } | required | Price groups (named, not numbered). A row whose price cells are all empty is still an item, read without prices and reported, so a "price on request" product is not mistaken for a removed one. |
| `row.attributes` | { group: attribute } | `{}` | Extra captured groups. |
| `row.allowCodesInText` | bool | `false` | Accept code-shaped words inside names and other text fields ("sold with NW 02", or a dimension such as `1600` under four-digit codes). A line is still refused when the text before such a word is a complete row. |
| `columns` | [{ name, minX, maxX }] | `[]` | Optional anchors: the words of a matched row whose centre falls in `[minX, maxX)` replace the group with the same name (an empty range clears it). Each anchor must be named after a field or a mapped group. |
| `section` | header rule | – | e.g. series headings; `field` defaults to `series`. |
| `block` | header rule | – | e.g. a material line; `field` is required (`"attr:Material"`). Reset by each section. |
| `ignore` | regex[] | `[]` | Footers, URLs, page numbers. |

A header rule is `{ "pattern": "...", "field": "...", "minFontSize": 14, "maxFontSize": 30 }`; its text (group
`value`, or the whole match) is carried into the following rows until the next header of the same rule.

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

### Finding the columns

- The sheet is chosen by name (exact first, then ignoring case, spacing and Turkish letters) or by 1-based position;
  the first sheet when omitted.
- Headers are compared after folding case, whitespace (line breaks included) and accents, with the same rules as
  keys: `ÜRÜN KODU`, `Ürün  Kodu` and `URUN KODU` are the same header, on any machine culture.
- Every column the profile names must appear exactly once in the header row. A missing or ambiguous column is a
  `layout-mismatch` error listing the headers that were found, and nothing is read: a partial column map would
  produce items that look complete but silently lack a field.

### Reading rows

- Rows below the header are read until the last used row. Rows whose mapped cells are all empty (blank lines,
  notes in other columns, decoration) are ignored, and so are rows without a code and without a price (section
  titles). A row with a price but no code is a `missing-code` warning.
- `skip` rules match the code cell's text (trimmed, before transforms); matching rows are reported as `skipped`.
- Transforms apply to the code and every text field. `defaults` fill fields that a row leaves empty, and transforms
  apply to them too.
- Prices are parsed with the profile's `decimalStyle` (`"₺22.001,50"`, `"$1,250.00"`, `"1.250,-"`). A plain space
  inside a price is an error unless the profile sets `spaceThousands`. An empty cell
  or `-` means "no price"; a row with no price at all is still an item (the diff flags it) plus a `no-prices`
  warning. A currency marker that contradicts the profile's `currency` is an error.
- The `SourceRef` of each item holds the row number and the row's text (cells joined with ` | ` for workbooks, the
  raw record for CSV).

### Workbook cells

- Formulas are read from the result saved in the file, which is what the supplier saw in Excel. Formulas without a
  saved result (files written by tools that do not calculate) are calculated by ClosedXML and reported once as a
  `formula-calculated` warning.
- Numbers keep their stored value for prices, never the formatted text, and their displayed text for codes and text
  fields, so a code formatted `00000` keeps its leading zeros. Values convert to `decimal` with Excel's 15
  significant digits (`0.1 + 0.2` reads as `0.3`).
- The number format of a price cell is checked. A currency it shows (`#,##0.00 [$€-407]`, `"₺"#,##0.00`,
  `[$USD] #,##0.00`, or a word such as `#,##0.00 "EURO"`, `"Avro"`, `"Dolar"`, `"Türk Lirası"`) must match the
  profile's `currency` (`currency-mismatch` error otherwise, as for CSV text). A word that several currencies share
  ("Dollar", "Franc", "Krone") accepts any of them. A format with two currencies, an unknown symbol or a minor unit
  (`"kuruş"`, `"cents"`) is an error too, and Excel's built-in currency formats, whose symbol depends on the
  computer, are a `currency-unchecked` warning. Percent and date formats are `invalid-price` errors.
- Prices are read as displayed: rounded to the decimals the format shows (a formula shown as `792.03` but stored as
  `792.033644859813` reads as `792.03`), or to the currency's minor unit in General format. Each read reports its
  roundings once as `price-rounded`: info when only digits nobody saw were dropped, a warning when the sheet showed
  a different price (a `#,##0` format hiding cents, or General showing more decimals than the currency has).
- A merged range's value belongs to its first column and repeats down that column, so a series merged over five
  rows applies to all five while a heading merged across the sheet does not leak into price columns. Merges that
  start in or above the header row never fill data rows.
- Error cells (`#N/A`, `#REF!`) are `invalid-price` errors in price columns, `missing-code` errors in the code column
  and `cell-error` warnings in text columns.

### CSV text

- Encoding: a byte order mark wins, then the profile's `encoding`, then UTF-8 if the bytes are valid UTF-8, otherwise
  windows-1254 (Excel's "CSV" on a Turkish Windows), reported as `encoding-fallback`.
- Delimiter: the profile's `delimiter`, otherwise whichever of `;`, `,` and tab splits the header row into the most
  of the profile's column names. Counting separators would be fooled by `1.450,00` prices and commas in descriptions.
- Row numbers count every line, blank ones included, so they match the row numbers Excel shows for the same file. A
  quoted field may span lines. A stray quote inside a field (`12" wide`) is a `malformed-field` warning; a quote
  that is never closed is a `malformed-field` error, because the lines after it were swallowed into one field.
- Every row must have as many fields as the header row. A row with more (an unquoted `1,250.00` in a comma-separated
  file) or fewer fields is a `field-count` error and is not read, because every column after the fault is shifted.
  Empty trailing fields and header columns without a title do not count. Rows matched by a `skip` rule are skipped
  before the check.

### What the tabular readers report

| Code | Severity | When |
|---|---|---|
| `layout-mismatch` | error | Sheet, header row or a mapped column not found, a header matching several columns, an empty sheet, or no items at all (diffed, an empty list would remove every product). |
| `invalid-price` | error | A price cell that is not an amount (including percent and date formats); the problem carries the row and the raw cell text. |
| `currency-mismatch` | error | A price marked with another currency than the profile's, in its text or its number format, or a format whose currency cannot be identified. |
| `currency-unchecked` | warning | Price cells in Excel's built-in currency formats, whose symbol depends on the computer. |
| `price-rounded` | info / warning | Price cells stored more decimals than they show and were read rounded; a warning when the sheet showed a different price. |
| `duplicate-key` | error | Two rows with the same normalized code; both rows stay in the snapshot. |
| `missing-code` | error / warning | The code cell is an error value (error), or a row has a price but no code (warning). |
| `malformed-field` | error / warning | A CSV quote that is never closed (error) or a stray quote (warning). |
| `field-count` | error | A CSV row with more or fewer fields than the header; the row is not read. |
| `no-prices` | warning | A row with a code but no price in any price column. |
| `cell-error`, `formula-calculated` | warning | An error value in a text column; formulas the reader had to calculate. |
| `skipped`, `encoding-fallback` | info | A `skip` rule matched; a CSV file was decoded as windows-1254. |

### Limitations

- One sheet and one header row per profile; a two-row header works through merged cells as shown above. Header
  aliases (one column known by several names across editions) are not supported.
- Legacy `.xls`, password-protected workbooks and `.ods` are not read; save as `.xlsx` first.
- Hidden rows, columns and sheets are read like visible ones.
- A currency symbol in a quoted literal is recognized when it is a known marker (`₺`, `TL`, `$`, `€`, `£`, `₽`) or
  an ISO 4217 code; other words in a format (`"adet"`, `"+KDV"`) are ignored. `$` alone means USD unless a locale id
  says otherwise (`[$$-C09]` is AUD).

## Reading PDF price lists

A typeset price list is a picture of a table, not a table. The PDF stores positioned glyphs in whatever order the
producer drew them (often all codes first, then all prices), photo captions repeat product codes, series names
appear once above many rows, and the same layout spans hundreds of pages with images. The PDF reader handles this
in three steps:

```mermaid
flowchart LR
    P[PDF page] -->|PdfPig words<br/>x, baseline, font size| L[Lines<br/>grouped by baseline,<br/>ordered by x]
    L --> C{Classify}
    C -->|ignore| X[dropped]
    C -->|section / block| H[header text carried<br/>into following rows]
    C -->|row| I[CatalogItem<br/>with page, line, raw text]
    C -->|row without price| N[CatalogItem without prices<br/>warning: no-prices]
    C -->|two rows, glued prices,<br/>bad price| E[nothing read<br/>error]
    C -->|text starting with a code| W[nothing read<br/>warning: possible-row]
    H -.-> I
```

1. **Rebuild lines.** Words whose baselines lie within `lineMergeTolerance` (2pt by default) of a line's mean
   baseline join it; the line's text is its words left to right. Each word keeps its x range, so column anchors
   and regions can select words by position. A word printed twice at the same spot (fake bold) is kept once.
2. **Classify each line**, in this order: `ignore` patterns, the `section` rule, the `block` rule, the row pattern.
   Header rules can require a font size, so a 9pt mention of "ARIA SERIES" in body text does not start a series.
3. **Build items.** Section text, then block text, fill their fields in the following rows, across page breaks,
   until the next header (a section also clears the block). Values captured by the row itself win over carried
   headers, which win over `defaults`. A row whose price cells are all empty ("price on request") is an item without
   prices and a `no-prices` warning, as in the tabular readers: dropping it would make the diff report the product
   as removed. Nothing on a line is ever merged or guessed: a line holding two rows, amounts printed without a gap or
   an unreadable price is an error and none of it is read, and a text line that starts with a code is a warning.

Pages are parsed one at a time and nothing of a page is kept once its lines are read. On a 300-page, 109 MB
image-heavy test file, live memory stayed flat at the size of the file itself (which `SourceDocument` holds once to
hash it) plus under 10 MB, and the 7,500 rows were read in about a second.

### Writing a profile

The sample `samples/northwind-pricelist.pdf` is a fabricated two-page price list with photo captions, three
series, upholstery blocks, three price grades, Turkish-style thousands separators ("22.001") and a section that
runs across the page break. Its profile is [`samples/profiles/northwind-pdf.json`](samples/profiles/northwind-pdf.json),
and `dotnet run --project samples/generator` rebuilds the PDF.

**1. Look at the rebuilt lines.** `inspect-pdf` prints every line with its page line number (`r.7` is what ends up in
`source.row`), baseline `y`, largest font size, text, and each word's x range:

```text
$ catalog-engine inspect-pdf samples/northwind-pricelist.pdf --pages 1
r.4   y= 610.00  size=16.0  ARIA SERIES
      x: 40.00-79.10 ARIA | 83.55-142.24 SERIES
r.7   y= 556.00  size= 9.0  NW 01 Aria task chair 22.001 23.500 25.250
      x: 40.00-54.99 NW | 57.50-67.50 01 | 95.00-111.00 Aria | ... | 352.48-380.00 22.001 | 422.48-450.00 23.500 | 492.48-520.00 25.250
```

Coordinates are PDF points from the bottom-left corner (an A4 page is 595 x 842). `--tolerance 3` tries a looser
line merge.

**2. Write the rules** against those lines: a row pattern with a `code` group and price groups, header rules for
series and material lines (with `minFontSize` where body text could look the same), `ignore` for footers and, once
`inspect-pdf` has shown them, photo captions.

**3. Check what the profile makes of every line** by passing it to `inspect-pdf`. It uses the profile's pages,
tolerance, column gap and regions, labels each line and shows the exact fields the reader would store:

```text
$ catalog-engine inspect-pdf samples/northwind-pricelist.pdf --profile samples/profiles/northwind-pdf.json
r.4   y= 610.00  size=16.0  section   ARIA SERIES
      -> series: ARIA
r.7   y= 556.00  size= 9.0  item      NW 01 Aria task chair 22.001 23.500 25.250
      -> attr:Brand: Northwind Seating | attr:Material: Fabric | code: NW 01 | name: Aria task chair | price:A: 22001 | price:B: 23500 | price:C: 25250 | series: ARIA
r.12  y= 603.00  size= 9.0  no-price  NW 23 Cove lounge chair, price on request - - -
      -> attr:Brand: Northwind Seating | attr:Material: Mesh | code: NW 23 | name: Cove lounge chair, price on request | series: COVE
      !! WARNING no-prices: 'NW 23' has no price; it is read without prices, which the diff flags. If the row does show prices, check the price groups or anchors.
...
Lines by label: text 9, ignored 3, section 3, block 4, item 12, no-price 1, skipped 1
```

Labels are `text`, `ignored`, `section`, `block`, `item`, `no-price` (an item without prices), `skipped` (a `skip`
rule matched the code) and `rejected` (nothing read). Errors and warnings are printed under their line with `!!`.
The inspection and the reader share one code path, so what is shown is what `read` produces.

**4. Read**: `catalog-engine read samples/northwind-pricelist.pdf --profile samples/profiles/northwind-pdf.json -o demo/2026-pdf.json`.

### When the layout fights back

- **Columns that a regex cannot split.** An empty price cell makes a lazy pattern shift the next number into the
  wrong column. Add `columns` anchors: within a matched row, the words whose centre lies in an anchor's x range
  replace the group of the same name. A row can even take every field from anchors and use the pattern only to
  recognise rows (`"pattern": "^NW \\d{2}\\b"`). `columnGap` is the lighter alternative: wide gaps become `\t`, so the
  pattern can split on tabs.
- **Two price tables side by side.** One visual line then holds a row of each table. Read as one row, the
  right-hand row would vanish into the left-hand description, so the reader refuses such a line: every code on it
  gets a `multiple-rows-in-line` error and nothing on it is read. A second row is recognised when:
  - `row.pattern` matches again after the first match, or, with `columns`, in words left or right of every anchor;
  - a word that no field reads looks like a code, meaning it matches the body of the `code` group (before or after
    the match, or inside it but outside every capture and anchor, as with a pattern ending in `.*`);
  - a word inside the name, type, series or an attribute looks like a code;
  - the text up to a word of the name (or another text field) is a complete row with at least two price cells, which
    catches a right-hand row whose code has another shape (`NW-51`) or that has no code at all.

  Declare `regions`, for example `[{ "minX": 0, "maxX": 297.5 }, { "minX": 297.5, "maxX": 595 }]`: the left band is
  read top to bottom, then the right band, each with its own headers. Because the code group doubles as the
  definition of a code, keep it specific (`NW[- ]\d{2}` rather than `\S+`): a group that matches ordinary words
  rejects every row whose name contains one. Where names really contain codes (numeric codes next to dimensions such
  as `1001 Desk 1600 mm`, or "sold with NW 02"), set `row.allowCodesInText`: a code-shaped word in a text field is
  then accepted unless the text before it is a complete row. Likewise keep price groups specific (`[\d.]+,\d{2}`
  rather than `[\d.,]+`): a name holding as many price-shaped numbers as a row has prices reads as a complete row.
- **Captions and repeated codes.** Make the price cells required (`[\d.]+,\d{2}|-` rather than optional groups)
  so a caption such as "NW 01 Aria" is not a row. Lines that start with a code but do not match `row.pattern` are
  reported as `possible-row` warnings; once checked, add them to `ignore` (the sample profile does this for its
  photo captions). A code that appears twice with prices is reported as `duplicate-key`, never merged.
- **Cells printed without a gap.** When two price cells nearly touch, the PDF yields one word ("1.250,001.300,00").
  Any word made of two or more well-formed amounts of one kind is a `glued-prices` error, on a row or on a line the
  pattern did not match, so the row is never dropped as plain text or read with shifted columns. Amounts count with
  two decimals or as whole amounts with thousands groups (`1.2501.300`), and with a currency sign or `TL` before or
  after each (`1.250,00₺1.300,00₺`).

### What the PDF reader reports

| Code | Severity | When |
|---|---|---|
| `no-prices` | warning | A row whose price cells are all empty ("on request"). It is an item without prices, which the diff flags. |
| `skipped` | info | A row whose raw code matches a `skip` pattern; its prices are not even parsed. |
| `invalid-price` | error | A price group holds text that is not a valid amount (e.g. `1,3900.00`), or two groups give one price point different amounts. The row is left out. |
| `currency-mismatch` | error | A price carries a currency marker (`$`, `TL`, `EUR`...) other than the profile's. The row is left out. |
| `multiple-rows-in-line` | error | One line holds more than one row; one error per row on the line (keyed when the row's code is known), nothing on it is read. Use `regions`, a more specific `code` or price group, or `row.allowCodesInText`. |
| `glued-prices` | error | A word made of several amounts printed without a gap (`1.250,001.300,00`); nothing on the line is read. |
| `missing-code` | error / warning | A row with a price but no code (error), or with neither (warning); usually an anchor in the wrong place. |
| `possible-row` | warning | A line that starts with a code but does not match `row.pattern` (a caption, or a row whose layout changed). Add it to `ignore` once checked. |
| `layout-mismatch` | error | No item rows at all, no row with a price, or `pages` selects no page. Either snapshot would otherwise diff as "everything removed". |
| `layout-mismatch` | warning | `pages` reaches beyond the last page; the existing pages are read. |
| `duplicate-key` | error | The same key on two rows (from the shared snapshot builder). |

Every problem tied to a row carries the row's key (`Problem.Key`) when it has a usable code, so a rejected row can be
traced to the product it would have changed.

A file that is not a readable PDF, an invalid profile and a pattern that runs into the one-second regex timeout
are exceptions (`read` exits with 2) rather than problems. Profile validation also rejects names that nothing would
read: a numbered group in `row.prices` or `row.attributes`, an anchor named after no field or mapped group (a typo
such as `dsc`), and a named group in `row.pattern` that is neither a field, mapped, nor back-referenced.

### Limitations

- Text must be in the PDF: scanned price lists need OCR first.
- A name or note that legitimately mentions another code ("sold with NW 02") is refused as `multiple-rows-in-line`
  unless the profile sets `row.allowCodesInText`. With that switch, and in rows with a single price cell, a
  right-hand row is only caught by its code or by the anchors: a second row inside a name, with no code-shaped word
  and with a one-price layout (`NW 01 Aria 1.250 Armrest kit 120`), looks exactly like a name containing a number
  (`NW 01 Desk 1600 mm 1.250`). Use `regions` for side-by-side tables. Inline options for the code shape are taken
  from the start of `row.pattern` only (`(?i)^...`), and a `code` group with a back-reference to another group is a
  profile error.
- Only horizontal text is read; rotated words (stamps, vertical labels) are dropped.
- Header text is carried only from pages that are read: with `"pages": "5-7"`, a series heading on page 4 is not
  known on page 5.
- The PDF is held in memory once (for its SHA-256); pages are parsed one at a time.
- Tests embed a generated TrueType font to cover Turkish letters and "₺", because PdfPig's standard 14 fonts cannot
  encode them. The bundled sample uses Helvetica and is therefore ASCII only.

## Design decisions

The reasoning is in [docs/DESIGN.md](docs/DESIGN.md). In short:

- **Immutable records** for items, snapshots, changes and journal entries; a snapshot is evidence.
- **Keys are normalized, codes are not**: `NW-01`, `nw 01`, `NW  01` and `ＮＷ-０１` share the key `NW 01`
  (invisible characters such as zero-width spaces are dropped); the printed code is kept verbatim, and a pure
  formatting change shows up as a `code` change. `NW01` stays a different key, and the diff flags such a pair as
  `LikelyRename`.
- **`decimal`, never `double`**, with strict thousands-group validation, because a mis-read column usually shows
  up as a malformed number.
- **Deterministic diff ids** (hash of key, field, old and new value) so a selection survives a re-run and an
  edited change file is rejected; review flags are re-derived at apply time rather than trusted from the file.
- **Optimistic concurrency twice**: field-level expectations checked by the engine, compare-and-swap of whole
  item states inside the target.
- **Rollback from recorded state**, not from the change file, so it is exact even after a forced apply. The journal
  also records the catalog's source file list before and after each operation, so a rollback restores it, and
  rolling back a rollback puts the original entry back in effect (it can then be rolled back again).

## Local package feed

The libraries (`Core`, `Readers`, `Connectors.Contract`, `Connectors.Rest`) are published as local NuGet packages:

```bash
dotnet pack src/CatalogEngine.slnx -c Release -o artifacts
# → artifacts/CatalogEngine.Core.0.2.0.nupkg, artifacts/CatalogEngine.Readers.0.2.0.nupkg, ...
```

In the consuming solution, add the folder as a package source (for example in its `nuget.config`):

```xml
<packageSources>
  <add key="catalog-engine-local" value="../catalog-engine/artifacts" />
</packageSources>
```

and reference `CatalogEngine.Core` / `CatalogEngine.Readers` version `0.2.0`.

Release builds set `ContinuousIntegrationBuild`, so source and `.pdb` paths inside the packed DLLs are `/_/...`
rather than the packing machine's directories.

NuGet caches a package by id and version. After re-packing the same version, clear the cached copy
(`dotnet nuget locals global-packages --clear`) or, better, bump `<Version>` in `Directory.Build.props`.

## Repository conventions

- C# / .NET 10, nullable enabled, warnings as errors, central package management with transitive pinning.
- `dotnet list src/CatalogEngine.slnx package --vulnerable --include-transitive` must stay clean.
- Tests and samples use fabricated catalogs only.

## License

To be decided by the author. Until a license is added, all rights are reserved.
