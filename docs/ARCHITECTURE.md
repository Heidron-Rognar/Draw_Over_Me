# FlowTrace architecture

## 1. Pipeline

```
CadScanner ──► ScanResult ──► CenterlineBuilder ──► RunCleaner ──► TraceEngine ────┐
 (Revit API)    (curves,        (edges → pairs        (snap, merge,   (levels,     │ segments
                 layers)        or centre lines)       dedupe)         policies)   │
                                                                                 ▼
LabelSource ──► LabelReader ──► TagMatcher ─────────────────────► PreviewBuilder ──► preview.json
 (DWG/DXF/CSV)  (text + x,y)    (join tags to runs)                (contract)
                                                                        │
                                                                        ▼
                                  RouteBuilder ──► Reconciler ──► TakeoffExporter
                                  (Duct.Create /   (SourceId ↔     (CSV by level /
                                   Pipe.Create)     element)        system / size)
```

Everything before `RouteBuilder` is **read-only**: no component opens a transaction except
`RouteBuilder` itself. The commands that can chain into a build (`Scan`, `Mapping`, `Preview`,
`Size tags`) are declared `[Transaction(TransactionMode.Manual)]` so the build's transaction group
is allowed — `Manual` opens nothing by itself, it only permits the explicit transactions
`RouteBuilder` starts; declaring them `ReadOnly` made Revit refuse `TransactionGroup.Start()` with
"Cannot modify the document for either a read-only external command is being executed...". Commands
that never write (`Take-off`, `Config`, `Update`, `Help`) stay `ReadOnly`.

## 2. CAD access (`Core/Cad/CadScanner.cs`)

* Collects `ImportInstance` elements (imports **and** links).
* `get_Geometry(Options)` with `DetailLevel = Fine` and the active plan view when available, so the
  flattest, cheapest geometry is returned.
* `GeometryInstance.GetInstanceGeometry()` is used because it returns geometry **already transformed**
  into project coordinates. The instance transform scale is read only to warn when the CAD was scaled
  (rare, and a classic source of wrong sizes).
* Curves become `CadCurve { Layer, Points[], Kind }`:
  * `Line` → 2 points
  * `PolyLine` → its coordinates
  * `Arc`/splines → `Curve.Tessellate()`
* Layer names come from the graphics style's sub-category (`LayerNameResolver`), with fallbacks to the
  style name. Blocks are traversed up to a depth of 6; the curve cap is 400 000.

**Units:** imported CAD geometry is in Revit internal units (feet) after import scaling. FlowTrace never
applies a unit factor to geometry — it only converts to millimetres for display, sizes and tolerances
(`TracePoint.MmPerFoot = 304.8`). This removes an entire class of scale bugs.

## 3. Layer mapping (`Core/Cad/LayerMatcher.cs`)

Rules are ordered; first match wins. Kinds: `wildcard` (default), `contains`, `exact`, `regex`.

```
*CHWS*        -> chw-supply
*CHWR*        -> chw-return
*DUCT*SUPPLY* -> duct-supply
A-ANNO-TEXT   -> ignore
```

The mapping window writes the layers you actually mapped back as `exact` rules at the top of the list,
keeping the generic wildcards underneath as a safety net for drawings you have not seen yet.

### Detection for layers no rule covers (`Core/Cad/SystemDetector.cs`)

After the rules, two conservative sources can still name a system, and every guess is flagged:

* **Layer name** — `SAD`/`S/A`, `RAD`/`R/A`, `EAD`/`E/A`, `CHWS`, `CHWR`, glued forms (`CHWSUP`,
  `DUCT-RET`), and `SUPPLY`/`RETURN`/`EXHAUST`/`SUP`/`RET`/`EXH` only beside a duct word (`DUCT`,
  `HVAC`, `MECH`, `AIR`, `H-V`). A lone `S`/`R` counts only after `CHW`. Ambiguous names return
  nothing. Guessed runs carry `system guessed`.
* **Size tag text** — a tag such as `600x400 SAD` or `DN150 CHWS` names its run's system
  (`system from tag`). Layers with no rule that have such a tag on them are traced as candidates
  (`TagPipeline.HintLayers` → `CenterlineBuilder.BuildEdges`); `TagMatcher` settles each run from its
  tag, and `SystemDetector.FinalizeAfterTags` drops candidates no tag resolved, applies the resolved
  system's elevation and rebuilds `SourceId`.

An explicit rule always wins: a tag only sets the size on a rule-mapped layer. Config block:
`detection { enabled, guessLayersFromName, useTagText }` (schema 4). The preview reports
`systemSource` per run and `tags.systemsFromTag` / `tags.detectedLayers`.

## 4. Centre lines (`Core/Geometry/CenterlineBuilder.cs`)

Two drawing conventions are supported:

1. **Centre-line layer** — one line per run. Used directly.
2. **Paired edges** — a duct drawn as two parallel lines. The centre line is the midpoint between the
   pair, and the perpendicular distance becomes the duct width.

Pairing rules (all configurable in `Tolerances`):

| Rule | Default |
| --- | --- |
| parallel within | 1.5° |
| distance between | 80 – 3000 mm |
| both endpoints equally far from the partner (parallel, not converging) | skew ≤ max(50 mm, 8 % of length) |
| overlap along the run | ≥ 60 % of the shorter edge |

Candidates are assigned greedily, nearest pair first, so a triple of parallel lines pairs the two
closest and leaves the third unpaired — which then gets the `no mating edge` flag instead of a guess.

Mode detection per layer: if at least 40 % of edges found a partner, the layer is treated as paired-edge;
otherwise centre-line. `geometry.mode` forces either behaviour.

### Tag-anchored tracing (default, schema v6)

`TraceEngine.RunTagAnchored` inverts the order above. Candidates are still built the same way
(`BuildAllEdges` + `PairGeometryFirst` + `RunCleaner`, plus `CenterlineBuilder.JoinPairedElbows`,
which extends paired centrelines to a mitred elbow corner so the two legs actually meet), but they
stay **internal** until a tag claims them. `TagAnchoredTracer` parses each label (combined split
labels, system from tag text, size from `SizeParser`) and seeds only geometry of the shape the tag
describes: rectangular tags → paired runs whose gap matches the tag width (height as a weaker
tier); pipe tags → single lines, or the nearer edge of a double-line pair (two CHW pipes drawn
250 mm apart pair into one fake duct — the CHWS tag seeds the supply edge, the CHWR tag the return
edge, never the shared centreline). Placement (link transform / identity / bounds-fit) is chosen by
which one seeds the most tags, leader-arrow tips outrank text proximity, and ambiguous landings are
refused as in the proximity matcher. `SystemDetector.PropagateTagsAlongRuns` then grows each seed
only straight or around a ~90° elbow at matching size (refusing tees' branches, crossings and
architectural background), and the caller drops every candidate no seed reached. With
`detection.tagAnchored = false` the previous geometry-first sweep (candidate everything, match
tags by proximity, secondary layer rules) runs unchanged; with no readable tags at all,
tag-anchored mode falls back to that sweep.

## 5. Cleaning (`Core/Geometry/RunCleaner.cs`)

1. Closed outlines (risers, room boundaries, equipment) are **excluded**, with a reason.
2. Endpoints snap to a spatial-hash node grid (`snapToleranceMm`, default 25 mm). All runs sharing a
   node use the identical coordinate, so Revit connectors actually connect.
3. Collinear continuations sharing a node are merged (angle ≤ 1.5°, no size conflict, exactly one
   candidate — ambiguity stops the merge).
4. Exact duplicates (same node pair, same system) collapse to the highest-confidence copy.
5. Runs below `minSegmentLengthMm` (default 150 mm) are excluded with a reason.
6. `SourceId` = first 16 hex chars of SHA-1 over `layer|system|startXY|endXY` (0.1 mm precision).
   Stable across sessions and machines, which is what makes re-runs idempotent.

**Crossings are never joined.** Only shared endpoints merge. A crossing is not a connection, and
inventing one would corrupt connectivity and quantities.

## 6. Sizes — tags first

Precedence, highest first:

1. **Size tags** — the drawing's own annotation text (`600x400`, `DN150`, `Ø200`, `600W x 400H SUPPLY`).
2. Fixed `layer rule size`.
3. Size embedded in the layer name (`A-DUCT-SUPPLY-900x500`).
4. Width measured between paired CAD edges.
5. `size unknown` flag (and, with `default-with-flag`, a per-system `defaultSize` that is reported).

Every run records where its size came from (`sizeSource`: `tag | rule | layer | geometry | default |
review | none`) and the review page shows it.

Rectangular ducts are normalised so width ≥ height. Unknown sizes get the `size unknown` flag and, by
default (`policies.unknownSizePolicy = "skip"`), are never built.

### How tags are read (`Core/Tags/`)

**The Revit API does not expose text from an imported or linked DWG.** `ImportInstance` gives geometry
and a transform, and that is all; there is no `TextNote` for CAD content. So the tag text is read from
the drawing file itself, outside Revit, and joined to the traced runs by position:

```
LabelSource  ──►  LabelReader            ──►  TagMatcher                ──►  CadSegment.SizeSource = "tag"
(configured       DWG: ACadSharp reader       place every label, find the
 file, the        (TEXT/MTEXT/ATTRIB/ATTDEF/   nearest run (≤ 500 mm), reject
 linked DWG, or    MLEADER, block expansion)   ambiguous and shape-mismatched
 DXF / CSV)       DXF: same entities, parsed   labels, write the size
                  CSV: X,Y,Text columns
```

* `LabelSource` resolution order: `tags.sourceFile` in the config → the linked DWG itself → a DXF /
  `-labels.csv` beside that DWG → `flowtrace-labels.csv|dxf`, `labels.csv`, `tags.csv` next to the
  `.rvt`.
* `DwgLabelReader` (`Core/Tags/DwgLabelReader.cs`) reads the DWG with ACadSharp (MIT, pure C#, shipped
  next to the add-in): model-space TEXT / MTEXT / ATTRIB / ATTDEF / MLEADER, block expansion with the
  insert transform, `$INSUNITS`. A file it cannot read returns a warning, never an exception.
* Placement (`tags.alignment`): `import-transform` uses the CAD link's own transform
  (`CadImportInfo.Transform`, captured by `CadScanner`), `identity` uses drawing coordinates as-is,
  `bounds-fit` scales one bounding box onto the other when the drawing was re-scaled. `auto` tries
  each and keeps the one that lands the most tags on a run.
* A tag is rejected (and counted) when it is almost as close to a second run (`ambiguous`), when it
  carries a rectangular size on a pipe or a round size on a known rectangular duct (`conflict`), or when
  nothing is within `tags.maxLeaderMm` (`unmatched`). Nothing is guessed.
* The pass writes `FlowTrace/tags.json` and a `Tags` block in the preview, and adds one note to the
  preview so a reviewer can see what was read.

DXF and DATAEXTRACTION → CSV remain as fallbacks (an old or unreadable DWG, or a drawing that is not
on disk); see [docs/TAGS.md](TAGS.md).

## 7. Build (`Core/Revit/RouteBuilder.cs`)

* Refuses to run if the document is already modifiable.
* `TypeCatalog` resolves duct types, pipe types and system types **that exist in the project**; missing
  types are reported and the run fails cleanly instead of substituting something arbitrary.
* One `TransactionGroup` wraps chunked `Transaction`s (`transactionChunkSize`, default 150 elements).
  On success the group is assimilated; if the failure ratio exceeds `abortOnFailureRatio` it is rolled
  back and nothing is written.
* Each element is created with `Duct.Create(doc, systemTypeId, ductTypeId, levelId, start, end)` or
  `Pipe.Create(...)`, then sized through `SizeSetter` (parameter lookup by definition name, internal
  units), then tagged.
* `SourceIdStore` (extensible storage schema `FlowTraceTrace`, plus a `Comments` echo) is what
  `SkipExistingSourceIds` and `Reconciler` rely on.

**Sizing note:** Revit's width/height/diameter parameters are localised. FlowTrace looks them up by
definition name (`Width`, `Height`, `Diameter`, `Size`). On a non-English Revit, extend the candidate
names in `SizeSetter` or rename the project parameters; a failure is reported as
`size not settable`, never silently accepted.

## 8. JSON contracts

### `preview.json` (also `preview-latest.json`)

```jsonc
{
  "schemaVersion": 4,
  "generator": "FlowTrace 0.2.0",
  "generatedUtc": "2026-12-19T09:12:00Z",
  "units": "mm",
  "document": { "title": "...", "number": "...", "revitVersion": "2024", "viewName": "..." },
  "bounds": { "width": 42000, "height": 28000, "originX": 40200, "originY": 100400 },
  "levels": [ { "name": "Level 1", "elevationMm": 0, "elementId": 312 } ],
  "systems": [ { "key": "duct-supply", "count": 9, "lengthM": 93.4, "surfaceAreaM2": 120.1 } ],
  "layers": [ { "name": "A-DUCT-SUPPLY", "curves": 812, "segments": 9, "system": "duct-supply" } ],
  "counts": { "segments": 24, "excluded": 3, "flagged": 2, "totalLengthM": 290.5 },
  "segments": [
    {
      "id": "S0001", "sourceId": "ft-1a2b3c4d",
      "layer": "A-DUCT-SUPPLY", "system": "duct-supply", "level": "Level 1",
      "x1": 3000, "y1": 9000, "x2": 18000, "y2": 9000, "zMm": 3200,
      "lengthMm": 15000, "sizeLabel": "900x500", "widthMm": 900, "heightMm": 500,
      "sizeSource": "tag", "sizeText": "900x500",
      "confidence": 0.9, "systemSource": "tag", "flags": [], "state": "pending"
    }
  ],
  "exclusions": [ { "layer": "S-COLS-STRUCT", "reason": "closed outline", "lengthMm": 0 } ],
  "tags": {
    "sourceFile": "C:\\Projects\\Tower\\CAD\\M-101.dwg", "kind": "dwg", "units": "mm",
    "alignment": "import-transform", "labelsRead": 214, "labelsWithSize": 131,
    "applied": 118, "ambiguous": 4, "unmatched": 9, "conflicts": 2, "matchRate": 0.9
  },
  "notes": [], "cadFiles": [], "settings": { "sizeTagsEnabled": true }
}
```

All plan coordinates are millimetres **relative to `bounds`**, Y up (CAD convention). The review page
flips Y for SVG.

### `preview-latest.decisions.json`

```jsonc
{
  "schemaVersion": 1,
  "previewId": "Level 1 - HVAC coordination|2026-12-19T09:12:00Z",
  "decisions": [
    { "sourceId": "ft-1a2b3c4d", "state": "approved" },
    { "sourceId": "ft-9f8e7d6c", "state": "excluded" },
    { "sourceId": "ft-4c3b2a19", "state": "approved", "widthMm": 700, "heightMm": 400 }
  ]
}
```

The add-in loads this automatically from the output folder before Build and applies it to both the
preview and the buildable segments.

## 9. Extension points

* **Other CAD formats** — DWG, DXF and CSV size tags are implemented (see §6 and
  [docs/TAGS.md](TAGS.md)). Another format would plug into `LabelReader` and only has to return
  `LabelItem { XMm, YMm, Text }`.
* **Fittings** — `RouteBuilder` creates straight runs only. Fitting creation belongs in a follow-up that
  walks the snapped node graph and inserts elbows/tees at degree-2/degree-3 nodes.
* **Agent assist** — `agent.md` scopes an optional agent to *propose* layer/size mappings. Any such
  proposal must land in the same mapping window for human approval; CAD content is data, never
  instructions.
