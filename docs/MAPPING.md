# Layer mapping, sizes and tolerances

The mapping is the only place where FlowTrace decides *what* a CAD line is. Everything downstream is
geometry. Get this right once per drawing convention and it stops needing attention.

## 1. Rules

Rules live in the config (`layers` array), in order, first match wins.

```jsonc
{
  "match": "wildcard",     // wildcard | contains | exact | regex
  "pattern": "*CHWS*",
  "system": "chw-supply",  // duct-supply | duct-return | duct-exhaust | chw-supply | chw-return | ignore | unknown
  "size": "",              // optional fixed size for the whole layer, e.g. "600x400" or "DN150"
  "enabled": true,
  "note": "chilled water supply"
}
```

Wildcards: `*` matches anything, `?` one character, matching is case-insensitive on the whole name.
`unknown` means "leave it unmapped" and lets later rules decide; `ignore` stops evaluating.

The mapping window writes the layers you mapped as `exact` rules at the **top**, keeps the generic
wildcards underneath as a safety net, and saves the result to
`flowtrace.config.json` next to the `.rvt` (or `%APPDATA%\FlowTrace\config.json`).

## 1b. Systems detected on unmapped layers

A layer the rules do not cover is not automatically left unmapped. Two conservative detectors run
after the rules, and only for layers no enabled rule matched:

| Source | Examples | Accepted when |
| --- | --- | --- |
| layer name | `M-HVAC-SAD`, `A-DUCT-SUPPLY-01`, `M-HVAC-EAD`, `M-HVAC-CHWS`, `H-P-CHW-R` | the name says exactly one system |
| size tag text | `600x400 SAD`, `DN150 CHWS`, `600W x 400H SUPPLY`, `300x300 EXHAUST` | the tag lands on the run and names one system |

Rules of the road:

* A **rule always wins.** A tag only sets the *size* on a layer an explicit rule mapped.
* A name that could mean two things stays unmapped: `ELEC-SUPPLY`, `M-HVAC-RETURN-SUPPLY`, bare
  `CHW`, `M-HVAC-CHW-EXHAUST`, `S-COLS-STRUCT`. `SUPPLY` / `RETURN` / `EXHAUST` only count next to a
  duct word (`DUCT`, `HVAC`, `MECH`, `AIR`, `H-V`); `SAD` / `RAD` / `EAD` / `CHWS` / `CHWR` count on
  their own. A lone `S` or `R` only counts after `CHW`.
* A layer with no rule at all that has a tag naming a system is traced as a **candidate**. Each run
  then takes its system from its own tag; a candidate run that no tag lands on is dropped again
  (it produced nothing before either).
* When a layer-name guess and a tag disagree, the tag wins and the preview notes it.
* Every guess is flagged: `system guessed` (layer name) or `system from tag` (tag text), with a note
  per layer and per count. The review page shows **System from** on each run and marks detected
  layers in the layer panel.

Config (`detection` block, schema 4):

```jsonc
"detection": {
  "enabled": true,            // master switch; off = rules only
  "guessLayersFromName": true,
  "useTagText": true
}
```

The mapping window has the same switch (**Detect systems on unmapped layers**). Layers whose name
reads as a system are pre-filled there in amber as suggestions; they only become rules when you press
**Save mapping**. **Auto-guess unmapped** uses the same strict detector.

## 2. A convention that works

| Layer | System | Why |
| --- | --- | --- |
| `H-V-SUP` / `A-DUCT-SUPPLY` | `duct-supply` | supply trunk and branches |
| `H-V-RET` / `A-DUCT-RETURN` | `duct-return` | return |
| `H-V-EXH` / `A-DUCT-EXHAUST` | `duct-exhaust` | exhaust, toilets, plantrooms |
| `H-P-CHWS` / `H-P-CWR` | `chw-supply` | chilled water supply |
| `H-P-CHWR` / `H-P-CWS-R` | `chw-return` | chilled water return |
| `A-ANNO-*`, `DEFPOINTS`, `TEXT`, `DIM`, `HATCH` | `ignore` | never trace annotations |
| `S-COLS-*`, `A-WALL-*` | `unknown` | reported as unmapped, so you notice |

Recommendation: one system per layer, and never share a layer between supply and return. If a layer
mixes them, split it in CAD — FlowTrace will not guess per-run.

The review page can also re-map a layer live (left panel) to answer "what if this was CHW return?" and
export the resulting rules as `flowtrace-layer-rules.json`.

## 3. Sizes

Resolution order (highest first):

1. **Size tags** in the drawing — `600x400`, `600 X 400`, `600*400`, `Ø150`, `DN150`, `150DIA`,
   `600W x 400H SUPPLY`. The drawing's own annotation is the most trustworthy source, so a tag
   overrides everything below it. See [docs/TAGS.md](TAGS.md) for how the text is obtained.
2. `size` on the matching layer rule (good for a drawing that only labels sizes once, or for a
   schedule that says the whole layer is one size).
3. A size in the layer name: `600x400`, `600 X 400`, `600*400`, `Ø150`, `D150`, `DN150`, `150DIA`.
4. The paired-edge width (ducts drawn as two lines).

Each run records which of those supplied its size (`sizeSource` in the preview, shown as a badge in the
review page), so a take-off can be audited.

```jsonc
"tags": {
  "enabled": true,
  "sourceFile": "",              // empty = the linked DWG, then a DXF / labels CSV next to it, then the .rvt
  "sourceKind": "auto",          // auto | dwg | dxf | csv
  "labelUnits": "auto",          // auto | mm | cm | m | inch | ft (auto = drawing $INSUNITS, else mm)
  "alignment": "auto",           // auto | import-transform | identity | bounds-fit
  "maxDistanceMm": 500,          // a tag this close to a run belongs to it
  "maxLeaderMm": 3000,           // never trust a tag further away than this
  "overrideExisting": true,      // a tag beats a layer rule / measured width
  "allowAmbiguous": false        // a tag almost as close to a second run is reported, not applied
}
```

Rules of thumb:

* Rectangular ducts are normalised so width ≥ height, matching Revit's convention.
* Bare numbers are trusted for pipes (`DN`-ish) and for a duct tag that is nothing but a number
  (`600` on a round duct becomes ⌀600). A layer called `A-DUCT-400` is *not* assumed to be a size.
* A tag is skipped and counted when it carries a rectangular size on a pipe run, or a round size on a
  duct run known to be rectangular (`size conflict`). It is never averaged or "rounded to".`
* If the traced size and the layer size disagree by more than 60 mm, the run gets a `size conflict`
  flag and both values are shown. Geometry wins for paired edges, because it is measured.
* `unknownSizePolicy`:
  * `skip` (default) — never build a run without a size; it stays in the preview, flagged.
  * `default-with-flag` — use the per-system `defaultSize` and mark the run.

### When only the width is drawn

A plan view shows a rectangular duct's **width** - the gap between its two long edges - and never its
height. Rule 4 above therefore supplies half a size, and half a size cannot be built.

`ductAspectRatio` closes that gap:

```jsonc
"geometry": {
  "ductAspectRatio": 2.0      // width:height. 2.0 = 600 wide -> 300 high. 0 = off (default)
}
```

Also in the mapping window as **Duct aspect ratio w:h**. With a ratio set, a rectangular run that has a
measured width but no tagged or ruled size gets `height = width / ratio` (rounded to 5 mm, never below
25 mm), `sizeSource: geometry`, and the flag **`height from aspect ratio`**. The preview and the take-off
both carry that flag, so nobody has to guess later which runs were built on a convention.

Left at `0`, those runs stay `size unknown` and the build skips them - an invented height is worse than
a missing duct if the take-off is going to be used for procurement. A tag or layer size always wins over
the ratio.

## 4. Tolerances

| Setting | Default | What it changes |
| --- | --- | --- |
| `minPairWidthMm` | 80 | below this, two parallel lines are not a duct (they are a wall or a hatch) |
| `maxPairWidthMm` | 3000 | above this, they are two different runs |
| `parallelAngleDeg` | 1.5 | how parallel two edges must be |
| `minPairOverlapRatio` | 0.6 | how much the edges must run alongside each other |
| `snapToleranceMm` | 25 | endpoint snapping; raise for sloppy CAD (50–75), lower for dense plantrooms |
| `maxGapMm` | 60 | collinear runs separated by less than this merge |
| `minSegmentLengthMm` | 150 | noise floor; raise to 300 on busy architectural backgrounds |
| `duplicateToleranceMm` | 5 | duplicate detection |
| `collinearAngleDeg` | 1.5 | merge angle for continuations |

`geometry.mode`:

* `auto` (default) — decide per layer: ≥ 40 % of edges finding a partner means paired-edge drawing.
* `centerline` — force single-line interpretation (use when a layer has decorative parallel hatching).
* `paired-edges` — force pairing (use when a layer is clearly two-line ducts but partly broken).

## 5. Reading the flags

| Flag | Meaning | What to do |
| --- | --- | --- |
| `no mating edge` | one side of a paired-edge duct has no partner | check the CAD for a missing line, or exclude the run |
| `size unknown` | no size from a tag, rule, layer name or geometry | add a readable tag, or set the size in the review page |
| `height from aspect ratio` | width was measured, height came from `ductAspectRatio` | fine for a pilot; tag the real size before a take-off leaves the office |
| `size conflict` | a tag, a layer size and the measured width disagree | confirm which is right and set it explicitly |
| `size from tag` | a size tag was applied (informational) | nothing - the best case |
| `size tag by leader` | the tag sits 500–3000 mm from the run and was unambiguous | check the tag really belongs to that run |
| `size tag at joint` | the tag was equidistant to two halves of the same duct | nothing - both halves carry the same size |
| `system guessed` | no rule matched; the system came from the layer name | confirm the layer in the mapping window; saving makes it a rule |
| `system from tag` | the run's system came from a size tag's text (`600x400 SAD`) | check the tag; it beats a name guess and needs no rule |
| `low confidence` | below the threshold (default 0.5) | review visually; excluded from Build by default |
| `cad instance scaled` | the DWG import is not scale 1 | fix the import scale, then re-scan |
| `closed outline` (exclusion) | closed polyline — riser, room, equipment | nothing, unless it really is a duct |
| `already in model` | SourceId already exists in the project | expected on re-runs; the build skips it |

## 6. Per-project vs user config

* `flowtrace.config.json` next to the `.rvt` — wins, travels with the project, reviewable in git.
* `%APPDATA%\FlowTrace\config.json` — your defaults across projects.

Only the first found is loaded. Save from the mapping window to whichever one you loaded; if none
existed, it writes the project file, which is usually what you want for a real project.
