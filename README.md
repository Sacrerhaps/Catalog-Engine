# Catalog Engine

Turn supplier price lists (PDF, Excel, CSV) into a normalized catalog, see exactly what changed compared with
the live catalog, apply only the changes a person approved, and roll any import back.

Catalog Engine is a .NET 10 library plus a small CLI. It has no UI of its own: the consuming site's admin panel
is the UI, and the engine gives it everything it needs (a reviewable change set with stable ids, a journal, and
a rollback that refuses to clobber later edits).

> Status: v0.1. The core (model, normalization, diff, apply, journal, rollback, JSON file target, CLI) is done.
> The Excel, CSV and PDF readers are being implemented; `read` and `inspect-pdf` currently report
> "not implemented" (exit code 3).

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
