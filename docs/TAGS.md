# Size tags (sizes from the drawing's annotation)

Duct and pipe sizes are read from the **tags in the drawing**, not from layer names. This page explains
how the tags get from the drawing into FlowTrace, what happens when it goes wrong, and how to keep it
honest.

## The DWG is enough

The Revit API does not expose text from an imported or linked DWG. `ImportInstance` gives FlowTrace
geometry, layers and a transform — and nothing else. There is no `TextNote` for CAD content, so
"read the tag in Revit" is not possible, by design of the API.

FlowTrace therefore reads the text from the **drawing file itself**, outside Revit, with ACadSharp, and
joins it to the traced runs by position. The DWG that is linked into Revit is the tag source: link the
drawing, open **Size tags**, press **Test**. No `SAVEAS > DXF` step.

```
M-101.dwg  ──linked──►  Revit  ──►  FlowTrace traces the lines   (geometry, in project coordinates)
    │
    └──────read────────────────────►  FlowTrace reads TEXT / MTEXT / ATTRIB / ATTDEF / MLEADER
                                            │                        (RAW drawing coordinates)
                                            ▼
                       TagMatcher: place the labels with the CAD link's transform, then attach each
                       size label to the nearest run (≤ maxDistanceMm) unless it is ambiguous.
```

Accepted files, in the order FlowTrace looks for them:

* **DWG** (default) — the linked drawing is read directly (`Core/Tags/DwgLabelReader.cs`). FlowTrace
  reads `TEXT`, `MTEXT`, `ATTRIB`, `ATTDEF` and `MLEADER` text, expands blocks (size tags are usually a
  block with an attribute), and honours `$INSUNITS`. DWG from R14 through AutoCAD 2018+ is supported.
* **DXF** — still works, and is handy when you already have an export or the DWG is not on disk. Same
  entities, same block expansion, honours `$INSUNITS`.
* **CSV** — `DATAEXTRACTION` with `Text`, `X`, `Y` columns (any order, header discovered), or a
  hand-made sheet.

If the DWG cannot be read (old pre-R14 format, corrupt, password-protected) FlowTrace says so in the
window and you can fall back to a DXF or CSV of the same drawing — it never guesses tag positions.

## Using it

In Revit: **Size tags** → leave the file empty to read the linked DWG (or pick a file, or *Use CAD
link*) → **Test** → **Save and preview**.

The test is free and read-only: it traces the CAD in memory, applies the tags and reports

```
File:      C:\Projects\Tower\CAD\M-101.dwg
Type:      dwg, units mm, placement import-transform
Labels:    214 read, 131 with a size
Applied:   118 (90%)
Skipped:   4 ambiguous, 9 unmatched, 2 conflict(s)
```

Nothing is saved until you press *Save and preview*, and nothing is written to the model until **Build**.

## A tag can also name the system

A tag whose text names a system — `600x400 SAD`, `DN150 CHWS`, `600W x 400H SUPPLY`, `300x300 EXHAUST`
— sets the system of the run it lands on, flagged **`system from tag`**. That is how a run on a layer
with no rule at all gets traced: such a layer is a *candidate* while tags are matched, and a candidate
run that no tag lands on is dropped again.

* On a layer an explicit rule mapped, the tag only sets the **size** — the rule keeps the system.
* If the tag disagrees with a layer-name guess (`system guessed`), the tag wins and the preview note
  says so.
* `detection.useTagText` (schema 4, default on) turns the system part off; `detection.enabled` is the
  master switch. See [docs/MAPPING.md](MAPPING.md).

## Tag-anchored tracing (the default): tags first, geometry second

With `detection.tagAnchored = true` (the default since schema v6) FlowTrace no longer candidates
every line in the drawing and then hunts for tags nearby. It reads the tags **first**, parses each
one into a system + size, and draws over only the geometry that tag names:

| Tag text | Geometry it seeds |
| --- | --- |
| `SAD 450 x 200`, `RAD 600x400`, bare `450x200` | paired duct edges whose measured gap matches the tag **width** (height counts only as a weaker match). The tag may sit inside the duct, beside it (≤ `maxDistanceMm` from an edge), or on a leader-arrow tip. |
| `CHWP 400 dia`, `CHWP Ø400`, `DN150 CHWS`, `CHWR Ø200` | the single pipe line nearest the tag/arrow — or, when supply and return were drawn as a double line and the pairer merged them into one fake duct, **the one edge of that pair the tag sits on**, so CHWS and CHWR draw as two pipes on their own lines instead of one centreline between them. |
| `Ø400` / `400 dia` (no system word) | a single line (pipe or round duct), or a paired run whose gap matches the diameter (round duct). Layer name breaks the tie when it can. |
| `SAD` / `CHWP` with no size nearby | the matching paired duct / single pipe line, with the size the geometry gives (flagged `size unknown` where a dimension is still missing). |
| `DOOR 900x2100`, `ROOM 101`, wall/beam/grid labels | nothing. Non-HVAC labels are ignored before any geometry is considered. |

Seeded runs then grow only along **their own** run — straight continuations and ~90° elbows of
matching width/diameter (mitred paired-edge elbows are joined at the corner first, so a tag on one
leg reaches around the bend). Branches at tees and perpendicular crossings do not inherit the tag:
a branch needs its own tag, because its size is usually different. Everything no tag reaches —
walls, grids, doors, untagged ducts — is counted in the preview notes
(`untaggedPairsDropped` / `untaggedLinesDropped`) and **not drawn**.

Fall-backs, in order: if the tag file cannot be read at all, or contains no usable duct/CHW tags,
tag-anchored tracing falls back to the older geometry-first sweep plus layer rules (the old
behaviour, selectable any time as **Workflow → geometry + tags first**). If tags were read but none
land on matching geometry, nothing is drawn over and the notes say which tags missed — fix the
placement in **Size tags** (a linked DWG's own transform is the reliable option) instead of
silently tracing background lines.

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

`samples/tags/` holds a DWG, a DXF and a CSV with the same known content (9 labels, 6 of them sizes,
plus three that must be ignored) and the expected counts. Link `labels.dwg` in a scratch project, open
**Size tags** and press **Test**: if the numbers do not match `samples/tags/README.md`, the reader is at
fault, not your drawing. That page also has the checklist for testing a real drawing, the review page
and CI.

## Numbers that matter

* `maxDistanceMm` (500) — how close a tag has to be to be "on" a run. Increase for drawings with long
  leaders, decrease for dense plant rooms.
* `maxLeaderMm` (3000) — the hard limit. Beyond this a tag is never used.
* `allowAmbiguous` (false) — leave it off. Two nearby runs with one tag between them is exactly the
  case where a wrong size costs money.
* `labelUnits` (`auto`) — `auto` uses the drawing header (`$INSUNITS` in DWG and DXF), then
  millimetres. If every tag misses, this is the first thing to check (a drawing in inches or metres).

## Outputs

* `FlowTrace/tags.json` — the full summary (file, units, alignment, counts, notes).
* `preview.json` → `tags` block and per-run `sizeSource`, shown in the review page.
* One note per skipped tag conflict in the preview notes, plus one summary line.

## Config reference

```jsonc
"tags": {
  "enabled": true,
  "sourceFile": "",          // empty = the linked DWG, then a DXF / labels CSV next to it, then the .rvt
  "sourceKind": "auto",      // auto | dwg | dxf | csv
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
* `TEXT` rotated onto its side is still read; text inside an xref that is *not* attached to the drawing
  is not (bind the xref, or run `ETRANSMIT` so the xref travels with the file).
