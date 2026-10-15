# End-to-end demo

A recorded run of the CLI on the bundled, fabricated *Northwind Seating* samples: read the Excel workbook, its CSV
export and the PDF price list, diff snapshots, apply a reviewed change set to a `JsonFileTarget`, roll it back, see
what a default apply holds for review, and see a rejected row refused rather than diffed as a removal.

Recorded on 2026-10-15 (version 0.1.1) from the repository root with the Release build of `src/CatalogEngine.Cli`
(`dotnet run --project src/CatalogEngine.Cli --` behaves the same). Output is pasted as printed, with stdout and
stderr interleaved and the exit code appended as `[exit n]`; only the absolute repository path is shortened and the
`inspect-pdf` listing is trimmed. Timestamps and journal ids differ on every run; change ids do not, because they
hash the key, field, old and new value. `demo/` is ignored by git.

## 1. Read the Excel workbook

The workbook has two title rows, a two-row header with merged cells, series merged over their rows and a formula
price. It deliberately repeats `NW 50`, so the read reports a `duplicate-key` error and exits with 2; the snapshot is
still written so the problem can be reviewed.

```text
$ catalog-engine read samples/northwind-2026.xlsx --profile samples/profiles/northwind-xlsx.json -o demo/2026.json
INFO skipped: Row 14: '* Prices exclude VAT and delivery.' matches skip rule '^\*'. [northwind-2026.xlsx r.14]
ERROR duplicate-key: Key 'NW 50' appears 2 times: 'NW-50' at northwind-2026.xlsx r.11; 'NW 50' at northwind-2026.xlsx r.12. Fix the source or the profile; duplicates are never merged. [northwind-2026.xlsx r.12]
Read 8 item(s) from northwind-2026.xlsx into demo/2026.json.
1 error(s): fix the source or the profile before diffing.
[exit 2]
```

## 2. Read the CSV export

Same list, exported with semicolons and European thousands separators. It reads into the same items, which the diff
confirms: nothing changed, and the ambiguous `NW 50` is blocked rather than guessed.

```text
$ catalog-engine read samples/northwind-2026.csv --profile samples/profiles/northwind-csv.json -o demo/2026-csv.json
INFO skipped: Row 10: 'TOTAL' matches skip rule '^TOTAL$'. [northwind-2026.csv r.10]
ERROR duplicate-key: Key 'NW 50' appears 2 times: 'NW-50' at northwind-2026.csv r.8; 'NW 50' at northwind-2026.csv r.9. Fix the source or the profile; duplicates are never merged. [northwind-2026.csv r.9]
Read 8 item(s) from northwind-2026.csv into demo/2026-csv.json.
1 error(s): fix the source or the profile before diffing.
[exit 2]
```

```text
$ catalog-engine diff demo/2026.json demo/2026-csv.json
# Catalog changes

- Old: 8 items, northwind-seating-xlsx, northwind-2026.xlsx (sha256 591b2a28fa1b), 2026-10-15 12:00:06Z
- New: 8 items, northwind-seating-csv, northwind-2026.csv (sha256 520cab630d66), 2026-10-15 12:00:07Z
- Price jump threshold: 15%

| Added | Removed | Changed items | Field changes | Unchanged | Flagged | Blocked |
|---:|---:|---:|---:|---:|---:|---:|
| 0 | 0 | 0 | 0 | 6 | 1 | 1 |

## Blocked (cannot be applied)

| Id | Key | Old candidates | New candidates | Note |
|---|---|---|---|---|
| `095a1c96128113c5` | NW 50 | NW 50 (northwind-2026.xlsx r.12); NW-50 (northwind-2026.xlsx r.11) | NW 50 (northwind-2026.csv r.9); NW-50 (northwind-2026.csv r.8) | Key 'NW 50' is ambiguous (2 items in the old snapshot, 2 items in the new snapshot). Fix the source or the profile and diff again. |

[exit 0]
```

## 3. Read the PDF price list

A separate, typeset two-page list in lira with photo captions, series headings, upholstery blocks and a section
that runs across the page break. The profile ignores the photo captions (lines that start with a code are otherwise
reported) and reads the "price on request" row as an item without prices. `inspect-pdf --profile` shows what the
profile makes of every rebuilt line (excerpt):

```text
$ catalog-engine inspect-pdf samples/northwind-pricelist.pdf --profile samples/profiles/northwind-pdf.json
northwind-pricelist.pdf: page 1-2 of 2. Points from the bottom-left corner: y is the baseline, x the left-right extent of each word.
Words within 2pt of a line's baseline join it.
Profile 'northwind-seating-pdf' labels each line: text, ignored, section, block, item, no-price, skipped or rejected.

page 1 (595 x 842 pt, 18 lines)
r.1   y= 800.00  size=20.0  text      NORTHWIND SEATING
      x: 40.00-164.42 NORTHWIND | 169.98-258.88 SEATING
r.2   y= 784.00  size= 9.0  text      Price list 2026 - prices in Turkish lira, VAT excluded
      x: 40.00-60.50 Price | 63.00-74.00 list | 76.50-96.52 2026 | 101.52-104.52 - | 109.53-133.53 prices | 136.03-143.03 in | 145.53-175.04 Turkish | 177.54-192.04 lira, | 194.54-212.04 VAT | 214.55-250.56 excluded
r.3   y= 646.00  size= 8.0  ignored   NW 01 Aria NW 02 Aria NW 10 Bora
      x: 40.00-53.33 NW | 55.55-64.45 01 | 66.67-80.90 Aria | 222.00-235.33 NW | 237.55-246.45 02 | 248.67-262.90 Aria | 404.00-417.33 NW | 419.55-428.45 10 | 430.67-447.57 Bora
r.4   y= 610.00  size=16.0  section   ARIA SERIES
      x: 40.00-79.10 ARIA | 83.55-142.24 SERIES
      -> series: ARIA
r.5   y= 590.00  size= 9.0  text      Code Description Grade A Grade B Grade C
      x: 40.00-62.50 Code | 95.00-144.51 Description | 344.99-371.00 Grade | 373.50-380.00 A | 414.99-441.00 Grade | 443.50-450.00 B | 484.99-511.00 Grade | 513.50-520.00 C
r.6   y= 572.00  size=10.0  block     Fabric upholstery
      x: 40.00-67.78 Fabric | 70.56-117.54 upholstery
      -> attr:Material: Fabric
r.7   y= 556.00  size= 9.0  item      NW 01 Aria task chair 22.001 23.500 25.250
      x: 40.00-54.99 NW | 57.50-67.50 01 | 95.00-111.00 Aria | 113.50-130.01 task | 132.51-152.02 chair | 352.48-380.00 22.001 | 422.48-450.00 23.500 | 492.48-520.00 25.250
      -> attr:Brand: Northwind Seating | attr:Material: Fabric | code: NW 01 | name: Aria task chair | price:A: 22001 | price:B: 23500 | price:C: 25250 | series: ARIA
...
Lines by label: text 9, ignored 3, section 3, block 4, item 12, no-price 1, skipped 1
[exit 0]
```

```text
$ catalog-engine read samples/northwind-pricelist.pdf --profile samples/profiles/northwind-pdf.json -o demo/2026-pdf.json
WARNING no-prices: 'NW 23' has no price; it is read without prices, which the diff flags. If the row does show prices, check the price groups or anchors. [northwind-pricelist.pdf p.2 r.12]
INFO skipped: Code 'NW 99' matches a skip rule. [northwind-pricelist.pdf p.2 r.13]
Read 13 item(s) from northwind-pricelist.pdf into demo/2026-pdf.json.
[exit 0]
```

## 4. Diff last year's catalog against the new workbook

The flags hold risky changes for review (the removal of `NW 20` counts as flagged); the duplicate key is blocked.

```text
$ catalog-engine diff samples/northwind-2025.snapshot.json demo/2026.json
# Catalog changes

- Old: 6 items, northwind-seating-csv, northwind-2025.xlsx (sha256 5d1f0c7a0e2b), 2025-09-01 08:00:00Z
- New: 8 items, northwind-seating-xlsx, northwind-2026.xlsx (sha256 591b2a28fa1b), 2026-10-15 12:00:06Z
- Price jump threshold: 15%

| Added | Removed | Changed items | Field changes | Unchanged | Flagged | Blocked |
|---:|---:|---:|---:|---:|---:|---:|
| 1 | 1 | 4 | 6 | 1 | 5 | 1 |

## Blocked (cannot be applied)

| Id | Key | Old candidates | New candidates | Note |
|---|---|---|---|---|
| `fde4acabffd1541a` | NW 50 | – | NW 50 (northwind-2026.xlsx r.12); NW-50 (northwind-2026.xlsx r.11) | Key 'NW 50' is ambiguous (2 items in the new snapshot). Fix the source or the profile and diff again. |

## Added

| Id | Key | Name | Prices | Flags | Source |
|---|---|---|---|---|---|
| `e6f0fffa3760083e` | NW 40 | Eon Bench 3-Seat | List 640 USD |  | northwind-2026.xlsx r.10 |

## Removed

| Id | Key | Name | Prices | Flags |
|---|---|---|---|---|
| `027b08497522d0aa` | NW 20 | Cove Meeting Chair | List 210 USD | **Removed** |

## Changed

| Id | Key | Field | Old | New | Δ | Δ% | Flags |
|---|---|---|---|---|---:|---:|---|
| `20bff193c07ba9ae` | NW 01 | price:List | 310 | 325 | +15 | +4.84% |  |
| `30178d761567a3bb` | NW 10 | price:Fabric | 820 | 860 | +40 | +4.88% |  |
| `1942835e8b64a687` | NW 10 | price:Leather | 1140 | 1390 | +250 | +21.93% | **PriceJump** |
| `551fcfbf3554b5d3` | NW 11 | price:Leather | 1990 | – |  |  | **PriceMissing** |
| `510fbf3dd38031fa` | NW 30 | name | Dune Stool | Dune Bar Stool |  |  |  |
| `93005b51fb258276` | NW 30 | price:List | 145 | 0 | -145 | -100% | **PriceJump, SuspiciousZero** |

[exit 0]
```

## 5. Edit a price in a copy, apply to a JSON file target, roll back

A target seeded from the PDF snapshot:

```text
$ catalog-engine init demo/shop --from demo/2026-pdf.json
Initialized demo/shop/catalog.json with 13 item(s).
[exit 0]
```

A copy of the snapshot with two prices edited, one small and one beyond the 15% price-jump threshold:

```python
import json
snapshot = json.load(open("demo/2026-pdf.json"))
for item in snapshot["items"]:
    if item["key"] == "NW 01": item["prices"]["A"] = 23100   # 22001 -> 23100, +5%
    if item["key"] == "NW 05": item["prices"]["B"] = 44990   # 35990 -> 44990, +25%
json.dump(snapshot, open("demo/2026-pdf-edited.json", "w"), indent=2, ensure_ascii=False)
```

Diff the target's catalog against the edited copy. The report goes to `demo/report.md`, the machine-readable change
set to `demo/changes.json`:

```text
$ catalog-engine diff demo/shop/catalog.json demo/2026-pdf-edited.json -o demo/report.md --changes demo/changes.json
0 added, 0 removed, 2 changed (2 field changes), 11 unchanged, 1 flagged, 0 blocked.
[exit 0]
```

```markdown
# Catalog changes

- Old: 13 items, northwind-seating-pdf, northwind-pricelist.pdf (sha256 a19e6fa0db92), 2026-10-15 12:00:07Z
- New: 13 items, northwind-seating-pdf, northwind-pricelist.pdf (sha256 a19e6fa0db92), 2026-10-15 12:00:07Z
- Price jump threshold: 15%

| Added | Removed | Changed items | Field changes | Unchanged | Flagged | Blocked |
|---:|---:|---:|---:|---:|---:|---:|
| 0 | 0 | 2 | 2 | 11 | 1 | 0 |

## Changed

| Id | Key | Field | Old | New | Δ | Δ% | Flags |
|---|---|---|---|---|---:|---:|---|
| `04f9169cc2223e22` | NW 01 | price:A | 22001 | 23100 | +1,099 | +5% |  |
| `30da77fbb2c07a74` | NW 05 | price:B | 35990 | 44990 | +9,000 | +25.01% | **PriceJump** |
```

Apply. Unflagged changes land; the price jump is held until someone selects it by id:

```text
$ catalog-engine apply demo/changes.json --target demo/shop --actor demo
Applied 1 change(s) to 1 item(s). Journal entry: 20261015T120008252Z-eea6b8
Held for review (PriceJump): 30da77fbb2c07a74 NW 05 price:B. Apply it with --only 30da77fbb2c07a74 or --include-flagged.
[exit 0]
```

```text
$ catalog-engine journal --target demo/shop
20261015T120008252Z-eea6b8  2026-10-15 12:00:08Z  apply        1 change(s)  demo
[exit 0]
```

Approve the held change explicitly, then compare the target with the PDF snapshot it was seeded from:

```text
$ catalog-engine apply demo/changes.json --target demo/shop --only 30da77fbb2c07a74 --actor demo
Applied 1 change(s) to 1 item(s). Journal entry: 20261015T120008491Z-7be1b4
[exit 0]
```

```text
$ catalog-engine diff demo/2026-pdf.json demo/shop/catalog.json
# Catalog changes

- Old: 13 items, northwind-seating-pdf, northwind-pricelist.pdf (sha256 a19e6fa0db92), 2026-10-15 12:00:07Z
- New: 13 items, northwind-seating-pdf, northwind-pricelist.pdf (sha256 a19e6fa0db92), 2026-10-15 12:00:08Z
- Price jump threshold: 15%

| Added | Removed | Changed items | Field changes | Unchanged | Flagged | Blocked |
|---:|---:|---:|---:|---:|---:|---:|
| 0 | 0 | 2 | 2 | 11 | 1 | 0 |

## Changed

| Id | Key | Field | Old | New | Δ | Δ% | Flags |
|---|---|---|---|---|---:|---:|---|
| `04f9169cc2223e22` | NW 01 | price:A | 22001 | 23100 | +1,099 | +5% |  |
| `30da77fbb2c07a74` | NW 05 | price:B | 35990 | 44990 | +9,000 | +25.01% | **PriceJump** |

[exit 0]
```

Roll both entries back, newest first. Each rollback is itself a journal entry:

```text
$ catalog-engine rollback 20261015T120008491Z-7be1b4 --target demo/shop --actor demo
Rolled back 20261015T120008491Z-7be1b4: reverted 1 change(s). Journal entry: 20261015T120008804Z-65e062
[exit 0]
```

```text
$ catalog-engine rollback 20261015T120008252Z-eea6b8 --target demo/shop --actor demo
Rolled back 20261015T120008252Z-eea6b8: reverted 1 change(s). Journal entry: 20261015T120008930Z-11cb76
[exit 0]
```

```text
$ catalog-engine journal --target demo/shop
20261015T120008252Z-eea6b8  2026-10-15 12:00:08Z  apply        1 change(s)  demo (rolled back by 20261015T120008930Z-11cb76)
20261015T120008491Z-7be1b4  2026-10-15 12:00:08Z  apply        1 change(s)  demo (rolled back by 20261015T120008804Z-65e062)
20261015T120008804Z-65e062  2026-10-15 12:00:08Z  rollback     1 change(s)  demo reverts 20261015T120008491Z-7be1b4
20261015T120008930Z-11cb76  2026-10-15 12:00:08Z  rollback     1 change(s)  demo reverts 20261015T120008252Z-eea6b8
[exit 0]
```

The target is back to the state it was seeded with, and a second rollback of the same entry is refused:

```text
$ catalog-engine diff demo/2026-pdf.json demo/shop/catalog.json
# Catalog changes

- Old: 13 items, northwind-seating-pdf, northwind-pricelist.pdf (sha256 a19e6fa0db92), 2026-10-15 12:00:07Z
- New: 13 items, northwind-seating-pdf, northwind-pricelist.pdf (sha256 a19e6fa0db92), 2026-10-15 12:00:08Z
- Price jump threshold: 15%

| Added | Removed | Changed items | Field changes | Unchanged | Flagged | Blocked |
|---:|---:|---:|---:|---:|---:|---:|
| 0 | 0 | 0 | 0 | 13 | 0 | 0 |

No differences.
[exit 0]
```

```text
$ catalog-engine rollback 20261015T120008252Z-eea6b8 --target demo/shop --actor demo
error: Journal entry '20261015T120008252Z-eea6b8' was already rolled back by '20261015T120008930Z-11cb76'.
[exit 2]
```

## 6. Apply the new workbook to last year's catalog

A target seeded from the 2025 snapshot, diffed against the 2026 workbook from step 1. Only the four unflagged changes
land. The price jump, the missing price, the zero price and the removal of `NW 20` are held until someone selects them,
and the ambiguous `NW 50` is skipped:

```text
$ catalog-engine init demo/shop-2025 --from samples/northwind-2025.snapshot.json
Initialized demo/shop-2025/catalog.json with 6 item(s).
[exit 0]
```

```text
$ catalog-engine diff demo/shop-2025/catalog.json demo/2026.json --changes demo/changes-2026.json -o demo/report-2026.md
1 added, 1 removed, 4 changed (6 field changes), 1 unchanged, 5 flagged, 1 blocked.
[exit 0]
```

```text
$ catalog-engine apply demo/changes-2026.json --target demo/shop-2025 --actor demo
Applied 4 change(s) to 4 item(s). Journal entry: 20261015T120009530Z-beeb2e
Held for review (PriceJump): 1942835e8b64a687 NW 10 price:Leather. Apply it with --only 1942835e8b64a687 or --include-flagged.
Held for review (PriceMissing): 551fcfbf3554b5d3 NW 11 price:Leather. Apply it with --only 551fcfbf3554b5d3 or --include-flagged.
Held for review (Removed): 027b08497522d0aa NW 20 item. Apply it with --only 027b08497522d0aa or --include-flagged.
Held for review (PriceJump, SuspiciousZero): 93005b51fb258276 NW 30 price:List. Apply it with --only 93005b51fb258276 or --include-flagged.
Skipped blocked change fde4acabffd1541a (NW 50): Key 'NW 50' is ambiguous (2 items in the new snapshot). Fix the source or the profile and diff again.
[exit 0]
```

## 7. A row the reader rejected is not a removal

A copy of the CSV export in which someone typed an unquoted `;` into the description of `NW-10`, so that row has one
field more than the header:

```python
s = open("samples/northwind-2026.csv", encoding="utf-8").read()
s = s.replace("NW-10;Bora;Bora Lounge Chair;Lounge", "NW-10;Bora;Bora Lounge Chair; walnut legs;Lounge")
open("demo/2026-edited.csv", "w", encoding="utf-8").write(s)
```

The row is reported as a `field-count` error and not read, so the snapshot lacks `NW 10`:

```text
$ catalog-engine read demo/2026-edited.csv --profile samples/profiles/northwind-csv.json -o demo/2026-edited.json
ERROR field-count: Row 4 has 9 fields but header row 1 has 8: values past the last column ('LEATHER PRICE'), as when a delimiter inside an unquoted value such as "1,250.00" splits it. Every column after the fault would be shifted, so the row was not read; quote the value or fix the row. [2026-edited.csv r.4]
INFO skipped: Row 10: 'TOTAL' matches skip rule '^TOTAL$'. [2026-edited.csv r.10]
ERROR duplicate-key: Key 'NW 50' appears 2 times: 'NW-50' at 2026-edited.csv r.8; 'NW 50' at 2026-edited.csv r.9. Fix the source or the profile; duplicates are never merged. [2026-edited.csv r.9]
Read 7 item(s) from 2026-edited.csv into demo/2026-edited.json.
2 error(s): fix the source or the profile before diffing.
[exit 2]
```

Diffed, the missing row would look like a discontinued product, so the diff refuses the snapshot:

```text
$ catalog-engine diff demo/2026-csv.json demo/2026-edited.json
error: Refusing to diff: the new snapshot has 1 read error(s). A row the reader rejected is missing from its snapshot, so the diff would show it as removed or unchanged. Fix the source or the profile and read it again, or override explicitly (AllowSnapshotErrors; --allow-errors in the CLI).
  - new: ERROR field-count: Row 4 has 9 fields but header row 1 has 8: values past the last column ('LEATHER PRICE'), as when a delimiter inside an unquoted value such as "1,250.00" splits it. Every column after the fault would be shifted, so the row was not read; quote the value or fix the row. [2026-edited.csv r.4]
[exit 2]
```

With `--allow-errors` the report starts with the read errors, and the removal is flagged. Applying such a change set
needs `--allow-errors` again.

```text
$ catalog-engine diff demo/2026-csv.json demo/2026-edited.json --allow-errors
# Catalog changes

- Old: 8 items, northwind-seating-csv, northwind-2026.csv (sha256 520cab630d66), 2026-10-15 12:00:07Z
- New: 7 items, northwind-seating-csv, 2026-edited.csv (sha256 393b8b45a182), 2026-10-15 12:00:09Z
- Price jump threshold: 15%

| Added | Removed | Changed items | Field changes | Unchanged | Flagged | Blocked |
|---:|---:|---:|---:|---:|---:|---:|
| 0 | 1 | 0 | 0 | 5 | 2 | 1 |

## Read errors (diffed with errors allowed)

Rows the reader rejected are missing from their snapshot: they show up below as removed or unchanged. Applying this change set needs errors to be allowed again.

| Snapshot | Code | Message | Source |
|---|---|---|---|
| new | field-count | Row 4 has 9 fields but header row 1 has 8: values past the last column ('LEATHER PRICE'), as when a delimiter inside an unquoted value such as "1,250.00" splits it. Every column after the fault would be shifted, so the row was not read; quote the value or fix the row. | 2026-edited.csv r.4 |

## Blocked (cannot be applied)

| Id | Key | Old candidates | New candidates | Note |
|---|---|---|---|---|
| `c03f2a6b5bfdc642` | NW 50 | NW 50 (northwind-2026.csv r.9); NW-50 (northwind-2026.csv r.8) | NW 50 (2026-edited.csv r.9); NW-50 (2026-edited.csv r.8) | Key 'NW 50' is ambiguous (2 items in the old snapshot, 2 items in the new snapshot). Fix the source or the profile and diff again. |

## Removed

| Id | Key | Name | Prices | Flags |
|---|---|---|---|---|
| `533302a9a605e5ba` | NW 10 | Bora Lounge Chair | Fabric 860, Leather 1390 USD | **Removed** |

[exit 0]
```

