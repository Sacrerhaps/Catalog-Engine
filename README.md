# Catalog Engine

Turn supplier price lists (PDF, Excel, CSV) into a normalized catalog, see exactly what changed compared with
the live catalog, apply only the changes a person approved, and roll any import back.

Catalog Engine is a .NET 10 library plus a small CLI. It has no UI of its own: the consuming site's admin panel
is the UI, and the engine gives it everything it needs (a reviewable change set with stable ids, a journal, and
a rollback that refuses to clobber later edits).

> Status: v0.1. The core (model, normalization, diff, apply, journal, rollback, JSON file target, CLI) and the PDF
> reader (with `inspect-pdf`) are done. The Excel and CSV readers are being implemented; `read` on those files
> currently reports "not implemented" (exit code 3).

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

Step 0 is reading the supplier file into a snapshot (the PDF walkthrough is in
[Reading PDF price lists](#reading-pdf-price-lists)):

```bash
catalog-engine inspect-pdf samples/northwind-pricelist.pdf --pages 1   # positioned lines, to help write a PDF profile
catalog-engine read samples/northwind-pricelist.pdf --profile samples/profiles/northwind-pdf.json -o demo/2026-pdf.json
catalog-engine read samples/northwind-2026.csv --profile samples/profiles/northwind-csv.json -o demo/2026.json  # once the CSV reader lands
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
| `sheet` | name or 1-based index | first sheet | Workbook sheet (ignored for CSV). |
| `headerRow` | int | `1` | 1-based row holding the column titles. |
| `columns.code` | header | required | Column with the product code. |
| `columns.name` / `series` / `type` | header | – | Optional descriptive columns. |
| `columns.prices` | { point: header } | required | At least one, e.g. `{ "List": "PRICE (USD)" }`. |
| `columns.attributes` | { attribute: header } | `{}` | e.g. `{ "Color": "COLOR" }`. |
| `delimiter` | one character | detected | CSV only. |
| `encoding` | encoding name | UTF-8 | CSV only; Windows code pages such as `windows-1254` work. |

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
| `row.pattern` | regex | required | Over the whole line. Named groups `code` (required), `name` (alias `desc`), `type`, `series`. |
| `row.prices` | { group: point } | required | Price groups. A line without at least one parsed price is not an item, so captions that repeat a code are ignored. |
| `row.attributes` | { group: attribute } | `{}` | Extra captured groups. |
| `columns` | [{ name, minX, maxX }] | `[]` | Optional anchors: the words of a matched row whose centre falls in `[minX, maxX)` replace the group with the same name (an empty range clears it). |
| `section` | header rule | – | e.g. series headings; `field` defaults to `series`. |
| `block` | header rule | – | e.g. a material line; `field` is required (`"attr:Material"`). Reset by each section. |
| `ignore` | regex[] | `[]` | Footers, URLs, page numbers. |

A header rule is `{ "pattern": "...", "field": "...", "minFontSize": 14, "maxFontSize": 30 }`; its text (group
`value`, or the whole match) is carried into the following rows until the next header of the same rule.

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
    C -->|row + at least one price| I[CatalogItem<br/>with page, line, raw text]
    C -->|row without price| N[not an item<br/>info: no-prices]
    H -.-> I
```

1. **Rebuild lines.** Words whose baselines lie within `lineMergeTolerance` (2pt by default) of a line's mean
   baseline join it; the line's text is its words left to right. Each word keeps its x range, so column anchors
   and regions can select words by position. A word printed twice at the same spot (fake bold) is kept once.
2. **Classify each line**, in this order: `ignore` patterns, the `section` rule, the `block` rule, the row pattern.
   Header rules can require a font size, so a 9pt mention of "ARIA SERIES" in body text does not start a series.
3. **Build items.** Section text, then block text, fill their fields in the following rows, across page breaks,
   until the next header (a section also clears the block). Values captured by the row itself win over carried
   headers, which win over `defaults`. A matched line needs at least one parsed price to become an item; photo
   captions and "price on request" rows are reported as `no-prices` (info) and skipped.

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
series and material lines (with `minFontSize` where body text could look the same), `ignore` for footers.

**3. Check what the profile makes of every line** by passing it to `inspect-pdf`. It uses the profile's pages,
tolerance, column gap and regions, labels each line and shows the exact fields the reader would store:

```text
$ catalog-engine inspect-pdf samples/northwind-pricelist.pdf --profile samples/profiles/northwind-pdf.json
r.4   y= 610.00  size=16.0  section   ARIA SERIES
      -> series: ARIA
r.7   y= 556.00  size= 9.0  item      NW 01 Aria task chair 22.001 23.500 25.250
      -> attr:Brand: Northwind Seating | attr:Material: Fabric | code: NW 01 | name: Aria task chair | price:A: 22001 | price:B: 23500 | price:C: 25250 | series: ARIA
r.12  y= 603.00  size= 9.0  no-price  NW 23 Cove lounge chair, price on request - - -
...
Lines by label: text 10, ignored 2, section 3, block 4, item 12, no-price 1, skipped 1
```

Labels are `text`, `ignored`, `section`, `block`, `item`, `no-price`, `skipped` (a `skip` rule matched the code)
and `rejected` (an error, printed under the line with `!!`). The inspection and the reader share one code path, so
what is shown is what `read` produces.

**4. Read**: `catalog-engine read samples/northwind-pricelist.pdf --profile samples/profiles/northwind-pdf.json -o demo/2026-pdf.json`.

### When the layout fights back

- **Columns that a regex cannot split.** An empty price cell makes a lazy pattern shift the next number into the
  wrong column. Add `columns` anchors: within a matched row, the words whose centre lies in an anchor's x range
  replace the group of the same name. A row can even take every field from anchors and use the pattern only to
  recognise rows (`"pattern": "^NW \\d{2}\\b"`). `columnGap` is the lighter alternative: wide gaps become `\t`, so the
  pattern can split on tabs.
- **Two price tables side by side.** One visual line then holds a row of each table, and a lazy pattern will
  swallow the right-hand row into the left-hand description. Declare `regions`, for example
  `[{ "minX": 0, "maxX": 297.5 }, { "minX": 297.5, "maxX": 595 }]`: the left band is read top to bottom, then the
  right band, each with its own headers.
- **Captions and repeated codes.** Make price groups specific (`[\d.]+,\d{2}` rather than `\S+`) so a caption
  such as "NW 01 NW 02" cannot pass a code off as a price. A code that appears twice with prices is reported as
  `duplicate-key`, never merged.

### What the PDF reader reports

| Problem | Severity | When |
|---|---|---|
| `no-prices` | info | A line matched `row.pattern` but has no price (captions, "on request"); not an item. |
| `skipped` | info | A row whose raw code matches a `skip` pattern; its prices are not even parsed. |
| `invalid-price` | error | A price group holds text that is not a valid amount (e.g. `1,3900.00`), or two groups give one price point different amounts. The row is left out. |
| `currency-mismatch` | error | A price carries a currency marker (`$`, `TL`, `EUR`...) other than the profile's. The row is left out. |
| `missing-code` | error | A priced row has no code (usually an anchor in the wrong place). |
| `layout-mismatch` | error | No item rows at all, or `pages` selects no page. An empty snapshot would otherwise diff as "everything removed". |
| `layout-mismatch` | warning | `pages` reaches beyond the last page; the existing pages are read. |
| `duplicate-key` | error | The same key on two rows (from the shared snapshot builder). |

A file that is not a readable PDF, an invalid profile and a pattern that runs into the one-second regex timeout
are exceptions (`read` exits with 2) rather than problems.

### Limitations

- Text must be in the PDF: scanned price lists need OCR first.
- Only horizontal text is read; rotated words (stamps, vertical labels) are dropped.
- Header text is carried only from pages that are read: with `"pages": "5-7"`, a series heading on page 4 is not
  known on page 5.
- The PDF is held in memory once (for its SHA-256); pages are parsed one at a time.
- Tests embed a generated TrueType font to cover Turkish letters and "₺", because PdfPig's standard 14 fonts cannot
  encode them. The bundled sample uses Helvetica and is therefore ASCII only.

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
