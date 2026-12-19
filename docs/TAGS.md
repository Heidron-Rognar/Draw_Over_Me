# Size tags (sizes from the drawing's annotation)

Duct and pipe sizes are read from the **tags in the drawing**, not from layer names. This page explains
why that needs a second file, what happens when it goes wrong, and how to keep it honest.

## Why a second file

The Revit API does not expose text from an imported or linked DWG. `ImportInstance` gives FlowTrace
geometry, layers and a transform — and nothing else. There is no `TextNote` for CAD content, so
"read the tag in Revit" is not possible, by design of the API.

FlowTrace therefore reads the text from the **drawing file itself**, outside Revit, and joins it to the
traced runs by position:

```
M-101.dwg  ──linked──►  Revit  ──►  FlowTrace traces the lines   (geometry, in project coordinates)
M-101.dxf  ──read────►  FlowTrace  ──►  labels with x, y, text    (RAW drawing coordinates)
                                            │
                                            ▼
                       TagMatcher: place the labels with the CAD link's transform, then attach each
                       size label to the nearest run (≤ maxDistanceMm) unless it is ambiguous.
```

So you need a readable text export of the same drawing. Either:

* **DXF** (recommended) — in AutoCAD `SAVEAS` → *AutoCAD 2018 DXF* (ASCII), same name and folder as the
  DWG. FlowTrace reads `TEXT`, `MTEXT`, `ATTRIB` and `ATTDEF`, expands blocks (size tags are usually a
  block with an attribute), and honours `$INSUNITS`. No manual column mapping.
* **CSV** — `DATAEXTRACTION` with `Text`, `X`, `Y` columns (any order, header discovered), or a
  hand-made sheet. Useful when the DWG must not leave Revit's folder, or when the tags live in a
  schedule.

DWG itself is binary; FlowTrace reports that and asks for a DXF (`Core/Tags/LabelReader.cs`).

## Using it

In Revit: **Size tags** → pick the file (or *Use CAD link*) → **Test** → **Save and preview**.

The test is free and read-only: it traces the CAD in memory, applies the tags and reports

```
File:      C:\Projects\Tower\CAD\M-101.dxf
Type:      dxf, units mm, placement import-transform
Labels:    214 read, 131 with a size
Applied:   118 (90%)
Skipped:   4 ambiguous, 9 unmatched, 2 conflict(s)
```

Nothing is saved until you press *Save and preview*, and nothing is written to the model until **Build**.

## Placement

Tag coordinates are raw drawing coordinates; the traced runs are in project coordinates. Three ways to
bridge them (`tags.alignment`):

| Mode | When it is right |
| --- | --- |
| `import-transform` | the CAD is **linked** and placed with a rotation / offset / scale in Revit. Uses the link's own transform (`CadImportInfo.Transform`). |
| `identity` | the CAD sits on the same coordinates as the model at scale 1 (imported, or linked with an identity placement). |
| `bounds-fit` | the drawing was re-scaled, and the tag cloud covers the same area as the traced runs. Only accepted when both axes agree within 5 % — a rotated or mirrored layout is refused rather than guessed. |
| `auto` (default) | tries each and keeps the one that lands the most tags on a run. The chosen mode is reported in the preview. |

An **imported** (not linked) DWG is the awkward case: Revit keeps no source path, and the import may
have been scaled or moved. `auto` will usually fall back to `identity` or `bounds-fit`, and the notes
say so. Prefer linking.

## What is refused, and why

| Situation | Result |
| --- | --- |
| Tag almost as close to a second run (`< 1.2 × distance`), or 500–3000 mm away with a competitor inside 1.5 × | `ambiguous` — not applied (`allowAmbiguous` can override, per project) |
| Two runs of the same system meeting at a shared endpoint (one duct split in two) | applied to the nearer half, flagged `size tag at joint` — the tag is not guessing which half of the same duct |
| Rectangular size (`600x400`) on a pipe run | `size conflict` — not applied |
| Round size (`DN150`) on a run already known to be rectangular | `size conflict` — not applied |
| Nothing within `maxLeaderMm` (default 3000 mm) | `unmatched` |
| Tag text that is not a size: `ROOM 101`, `LEVEL 2`, `FCU-03` (any letters left after removing unit/shape/system words) | ignored, counted as "no size in the text" |
| A bare number (`600`) | accepted as ⌀600 on a round run — that is how round ducts and pipes are tagged |
| A run with no tag | keeps its layer/measured size if it has one, otherwise stays `size unknown` |

A tag that *does* land replaces a layer-rule or measured size (`overrideExisting: true`, the default)
and the run records `sizeSource: "tag"` plus a `size from tag` flag. A tag 500–3000 mm away is applied
only when unambiguous and is flagged `size tag by leader` so a reviewer can check it.

## Testing the reader

`samples/tags/` holds a hand-written DXF and a CSV with a known content (9 labels, 6 of them sizes,
plus three that must be ignored) and the expected counts. Link the DXF in a scratch project, open
**Size tags** and press **Test**: if the numbers do not match `samples/tags/README.md`, the reader is at
fault, not your drawing. That page also has the checklist for testing a real drawing, the review page
and CI.

## Numbers that matter

* `maxDistanceMm` (500) — how close a tag has to be to be "on" a run. Increase for drawings with long
  leaders, decrease for dense plant rooms.
* `maxLeaderMm` (3000) — the hard limit. Beyond this a tag is never used.
* `allowAmbiguous` (false) — leave it off. Two nearby runs with one tag between them is exactly the
  case where a wrong size costs money.
* `labelUnits` (`auto`) — `auto` uses the DXF header, then millimetres. If every tag misses, this is
  the first thing to check (a drawing in inches or metres).

## Outputs

* `FlowTrace/tags.json` — the full summary (file, units, alignment, counts, notes).
* `preview.json` → `tags` block and per-run `sizeSource`, shown in the review page.
* One note per skipped tag conflict in the preview notes, plus one summary line.

## Config reference

```jsonc
"tags": {
  "enabled": true,
  "sourceFile": "",          // empty = next to the linked DWG, then the .rvt
  "sourceKind": "auto",      // auto | dxf | csv
  "labelUnits": "auto",      // auto | mm | cm | m | inch | ft
  "alignment": "auto",       // auto | import-transform | identity | bounds-fit
  "maxDistanceMm": 500,
  "maxLeaderMm": 3000,
  "overrideExisting": true,
  "allowAmbiguous": false
}
```

## Limits, stated plainly

* One tag file per project config. Multi-building jobs get one config per building (the config lives
  next to the `.rvt`).
* Tags are matched by distance only — a tag on the wrong side of a wall can still reach a run. That is
  what `ambiguous` and the `size tag by leader` flag are for, and what the review page is for.
* No OCR: a scanned or exploded-to-geometry drawing has no text to read. Text drawn as curves cannot be
  recovered, by any tool.
* `TEXT` rotated onto its side is still read; text inside an xref that is *not* in the DXF export is
  not (export with `XREF` bound, or run `ETRANSMIT`).
