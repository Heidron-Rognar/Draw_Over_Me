# Tag fixtures — check the reader before trusting it on a real drawing

Two tiny label files with a known, fixed content. Use them to prove that FlowTrace reads tags, and to
prove that it *refuses* text that is not a size. Both cover the cases that actually break in practice:
blocks with attributes, a rotated block, MTEXT formatting codes, `600W x 400H`, and words that look a
bit like sizes (`ROOM 101`, `LEVEL 2`, `FCU-03`).

| File | What it is |
| --- | --- |
| `labels.dxf` | hand-written ASCII DXF (mm, `$INSUNITS = 4`): two tag blocks, an `MTEXT`, six `TEXT` items, one undefined block reference |
| `labels.csv` | `Text,X,Y` columns, the shape `DATAEXTRACTION` produces |

Neither is a drawing: they contain no duct or pipe geometry, only annotation.

## Expected result

`labels.dxf` — **9 labels read, 6 with a size**:

| Text | Entity | Position (mm) | Parsed as |
| --- | --- | --- | --- |
| `900x500` | ATTRIB of `SIZE-TAG` | 1000, 2000 | 900 × 500 rectangular |
| `600x400` | ATTRIB of a rotated `SIZE-TAG` | 11850, 9000 | 600 × 400 rectangular |
| `800x400` | ATTDEF (block used without an attribute) | 20000, 9000 | 800 × 400 rectangular |
| `DN100 CHWS` | MTEXT with `{\fArial|b0;…}` formatting | 3000, 5400 | ⌀100 |
| `600W x 400H SUPPLY` | TEXT | 8000, 9000 | 600 × 400 rectangular |
| `150DIA` | TEXT | 30000, 6000 | ⌀150 |
| `ROOM 101` | TEXT | 5000, 20000 | ignored — letters, not a size |
| `LEVEL 2` | TEXT | 6000, 20000 | ignored |
| `FCU-03` | TEXT | 7000, 20000 | ignored |

plus one warning: `Block 'MISSING-TAG' is not defined in the DXF; its tags were skipped.`

`labels.csv` — **5 rows read, 4 with a size** (the fifth is `ROOM 101`).

If any number differs, the reader is not seeing what it should — that is the signal to stop and look at
the file rather than the run.

## How to run it

### In Revit, on a scratch project (5 minutes)

1. New project → Level 1 plan → **Link CAD** → `samples/tags/labels.dxf` (Origin to Origin).
   No duct geometry is needed; the point is the text.
2. FlowTrace tab → **Size tags** → *Browse* → the same `labels.dxf` → **Test**.
3. Expected in the window:

   ```
   Type:      dxf, units mm, placement -
   Labels:    9 read, 6 with a size
   Applied:   0 (0%)
              (no traced run to place them on yet - the file and the tag text are readable)
   Skipped:   0 ambiguous, 0 unmatched, 0 conflict(s)
   ```

   (`placement -` because there is no run to place a tag on; the notes say "Nothing was traced, so no
   tag could be placed on a run." That is the expected result here.)

   Then repeat with `labels.csv`: **5 read, 4 with a size**.
4. Nothing was written: the *Test* button only reads. Close the window with *Cancel*.

If Revit refuses to link the hand-written DXF (it is a minimal file, not an AutoCAD export), use
`labels.csv` for the reader check and a DXF exported from your own drawing for the block check.

### On a real drawing (the test that matters)

1. In AutoCAD: `SAVEAS` → *DXF* next to the DWG (same name), or `DATAEXTRACTION` → `Text, X, Y` CSV.
2. Revit → **Size tags** → pick that file → **Test**.
3. Read the numbers before saving:
   * `Applied` should be roughly the number of visible size tags in the drawing. Under ~80 % means the
     tags are not landing: check *Drawing units* first, then *Placement*.
   * `ambiguous` should be small (a handful). A large number means tags sit between parallel runs —
     tighten `maxDistanceMm` or fix the drawing.
   * `conflict(s)` means a rectangular size on a pipe run or a round size on a rectangular duct. Each
     one is listed in the notes; fix the tag or the layer mapping.
4. **Save and preview** → review page → click a run: *Size from* must read **size tag** for the runs
   that had one, and the footer shows `tags N/M`.
5. `FlowTrace/tags.json` next to the `.rvt` holds the same numbers, plus the file path and the notes.

### In the browser, without Revit

```cmd
cd web
npm run dev
```

Open the page, press **Sample**, then click any run: the inspector shows the *Size from* badge
(`size tag` / `layer name` / `measured`), and the footer shows `tags 118/131`. This checks the review
side only — it uses the synthetic sample, not your project.

### In CI, without Revit installed

```cmd
gh run list --workflow=release.yml
```

The workflow builds the add-in for Revit 2022–2026 on `windows-latest`, so it is also the first real
compile of the C#. A green matrix means the code builds; it does not mean the tags land correctly on
*your* drawing — that is the Revit test above.

## What a good run looks like

* `preview.json` → `tags.applied` ≈ `tags.labelsWithSize`, and `counts.flagged` lower than in the same
  drawing without tags (fewer `size unknown`).
* Take-off sizes match a handful of tags you read by eye in AutoCAD.
* `size conflict` flags only where the drawing really disagrees with the layer rule.
