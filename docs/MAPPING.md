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

Resolution order:

1. `size` on the matching layer rule (highest priority — good for a drawing that only labels sizes once).
2. A size in the layer name: `600x400`, `600 X 400`, `600*400`, `Ø150`, `D150`, `DN150`, `150DIA`.
3. The paired-edge width (ducts drawn as two lines).

Rules of thumb:

* Rectangular ducts are normalised so width ≥ height, matching Revit's convention.
* Bare numbers are only trusted for pipes (`DN`-ish), never for ducts — a layer called `A-DUCT-400`
  could be a size or a zone, so it is not assumed.
* If the traced size and the layer size disagree by more than 60 mm, the run gets a `size conflict`
  flag and both values are shown. Geometry wins for paired edges, because it is measured.
* `unknownSizePolicy`:
  * `skip` (default) — never build a run without a size; it stays in the preview, flagged.
  * `default-with-flag` — use the per-system `defaultSize` and mark the run.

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
| `size unknown` | no size from rule, layer name or geometry | set a size in the review page or on the layer rule |
| `size conflict` | layer size disagrees with measured width | confirm which is right and set it explicitly |
| `low confidence` | below the threshold (default 0.5) | review visually; excluded from Build by default |
| `cad instance scaled` | the DWG import is not scale 1 | fix the import scale, then re-scan |
| `closed outline` (exclusion) | closed polyline — riser, room, equipment | nothing, unless it really is a duct |
| `already in model` | SourceId already exists in the project | expected on re-runs; the build skips it |

## 6. Per-project vs user config

* `flowtrace.config.json` next to the `.rvt` — wins, travels with the project, reviewable in git.
* `%APPDATA%\FlowTrace\config.json` — your defaults across projects.

Only the first found is loaded. Save from the mapping window to whichever one you loaded; if none
existed, it writes the project file, which is usually what you want for a real project.
