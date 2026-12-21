# Changelog

All notable changes to FlowTrace. Version numbers match `VERSION` and the git tag.

## Unreleased

## 0.6.1 — double-line ducts rebuilt at tagged widths

### Fixed
- **A double-line duct whose inner wall sits on a different layer than the outer wall now draws as
  one duct at its tagged size.** The 0.6.0 tag-width rebuild rejected cross-layer edge pairs
  outright, so on drawings where the inner rectangle is on a background layer nothing was rebuilt
  and the traced walls were drawn instead of the duct. Cross-layer pairs are now allowed
  (same-layer pairs still win ties), the edges of already-drawn runs are consumed so a rebuilt pair
  can never glue unrelated structures together, tagged widths follow the CAD link's scale, and the
  preview notes report how many tag-width centrelines were rebuilt.

## 0.6.0 — tags first: draw over tagged runs only

### Added
- **Tag-anchored tracing is now the default workflow (config schema v6, `detection.tagAnchored`).**
  FlowTrace reads the drawing's tags first and draws only over the geometry each tag names, instead
  of candidating every line in the drawing and attaching tags by proximity afterwards:
  - Rectangular tags (`SAD 450 x 200`) seed only paired duct edges whose gap matches the tag;
    CHWP/CHWS/CHWR tags seed the single pipe line they sit on — or, for a double-line CHW pair the
    pairer merged into one fake duct, the one edge of that pair the tag is on, so supply and return
    draw as two pipes instead of one centreline between them.
  - Untagged lines (walls, grids, doors, untagged ducts) are no longer drawn as ducts/pipes; they
    are counted in the preview notes. Placement (link transform / identity / bounds-fit) is chosen
    by seed count, leader arrows outrank text proximity, ambiguous landings are refused, and the
    fallback to the old geometry-first sweep happens only when no readable tags exist at all.
  - Mitred paired-edge elbows are joined at the corner (`CenterlineBuilder.JoinPairedElbows`) so a
    tag seeded on one leg propagates around the bend; propagation itself now follows only straight
    continuations and ~90° elbows (no more hopping onto touching walls/grids at any angle), and a
    system-only tag (`SAD` with no size beside it) can seed a run.
  - The Mapping window **Workflow** dropdown gains **tags first (draw over tagged runs)** alongside
    the existing geometry-first and layer-rules workflows; the preview reports `settings.tagAnchored`
    and `tags.anchoredSeeds`. A Revit-free synthetic-drawing regression test
    (`tests/FlowTrace.TagAnchored.Test`) runs in CI.
- **Offline DWG + Leader companion engine (`DwgCompanionEngine`).**
  - `DwgLabelReader` now extracts all `MLEADER` arrowhead tip coordinates (`LeaderRoots` → `Lines` →
    `Points`, supporting multi-arrow multileaders), classic `LEADER` entities (also in
    `DxfLabelReader`), loose non-closed `LINE` / `LwPolyline` / `Polyline2D` / `Polyline3D` dogleg
    leader chains (up to 3 hops), and DWG linetype/color/lineweight metadata dropped by Revit's
    `ImportInstance`.
  - `TagMatcher` prioritizes explicit arrow tips (`mleader` → `leader` → `polyline-leader` →
    text proximity), splits parallel CHWS/CHWR pairs using arrow tips when available, adds
    text-rotation alignment disambiguation for crowded corridors plus a soft `CENTER` linetype
    boost for single-line pipes, and flags arrow-pinned runs with `matched by leader arrow`.
  - `SystemDetector.CanPropagate` refuses to bleed tags across conflicting DWG linetypes
    (`CONTINUOUS` vs `DASHED`/`HIDDEN`) or distinct active ACI colors.
  - **Bundled pure-C# smart detection engines (zero extra NuGet packages, offline, in-process).**
    - **`MepTopologyEngine` (MEP Topology & Fittings):** reads `ARC` entities (DWG) and classified
      `INSERT` block names (DWG & DXF) to detect concentric duct elbows, tapered duct reducers
      between collinear paired runs, door-swing arcs (demoting door leaves), square isolated
      column-like stubs, and connected HVAC run networks.
    - **HVAC Block Anchor Engine:** recognizes diffusers, grilles, dampers (`VCD`/`FD`/`MSD`),
      `VAV`/`FCU`/`AHU`, valves, strainers, and pumps (`duct-fitting` / `pipe-fitting`) vs doors,
      furniture, sanitary fixtures, columns, and titleblocks (`arch-block`).
    - **`GlobalAssignment` (Global Bipartite Tag Matcher):** replaces greedy tag-to-run pairing
      with an exact 1-based Kuhn–Munkres / Hungarian minimum-cost solver per connected conflict
      cluster (per anchor-priority tier, `mleader` → `leader` → `polyline-leader` → text),
      resolving crossed parallel-duct/pipe tags while preserving single-tag ambiguity checks.
    - **Explainable 0–100 Duct-vs-Wall Scorer:** stores `HvacScore` and a human-readable
      `HvacReason` breakdown on every `CadSegment` and `PreviewSegment` and surfaces it in
      `ScanCommand`, `TagForm`, and the web review `Inspector`.
    - **`LearningStore` (simple local self-learning + in-drawing style calibration):** stores
      your Approve / Exclude decisions from `decisions.json` in a plain readable JSON file
      (`%AppData%\FlowTrace\learning.json`, also picking up a shared `learning.json` in a project
      folder when you deploy to a team later). Remembers layer and custom `INSERT` block votes
      (requires >= 2 votes and >= 70% agreement before firing), nudges per-feature `HvacScore`
      weights via capped L2-regularized online logistic updates, deduplicates re-applied decisions,
      and runs a two-pass in-drawing style calibration from arrow-pinned / tag-confirmed runs.
      Includes a **Reset memory** button in `TagForm`.
  - **Architectural / non-HVAC exclusion hardening.**
    - `CenterlineBuilder.BuildAllEdges` skips unmistakably non-HVAC architectural/structural/
      annotation layers (`A-WALL*`, `A-DOOR*`, `A-FURN*`, `S-GRID*`, `S-COL*`, `S-BEAM*`,
      `DEFPOINTS`, `*HATCH*`, `*TITLE*`, etc.) unless the layer carries an HVAC hint or an explicit
      rule maps it to a system (layer `0` is never skipped). `AssignPartners` prefers same-layer
      pairs over cross-layer pairs when widths are close.
    - `SizeParser.IsNonHvacTag` rejects door, window, wall-thickness, CHB, beam, column, slab, FFL/
      SFL, and room-area labels that contain no HVAC system token.
    - `DwgLabelReader` collects wall/column-sized `HATCH` bounds (skipping whole-floor slabs);
      `DwgCompanionEngine` marks hatched paired runs and gray halftone (`ACI 8, 9, 250–254`)
      non-HVAC layers as `IsArchBackground`. `TagMatcher.GeometryAffinityTier` demotes them (`+2`
      tiers unless an explicit arrow points at them) and separates `WidthMm` (`tier 0`) from
      `HeightMm` (`tier 1`) so a 200 mm wall cannot tie with a 450 x 200 duct.
    - `SystemDetector.CanPropagate` never propagates onto `IsArchBackground` runs and restricts
      `HeightMm` matching strictly to collinear continuations (fixing perpendicular 200 mm walls
      inheriting `SAD 450 x 200`). `ApplySecondaryLayerRules` drops untagged `IsArchBackground` runs.
  - Added `MatchedByLeaderArrow` and `SemanticsEnriched` counters to `TagMatchSummary`,
    `PreviewTagInfo`, `ScanCommand`, `TagForm`, and the web review page.
- **Geometry + tag-first primary workflow (schema v5).** FlowTrace now detects duct-like paired
  parallel edges (including elongated rectangles) and pipe-like single lines across **all** layers
  regardless of CAD layer names (`detection.geometryFirst = true`), using an angle-bucketed
  sweep-and-prune matcher (`CenterlineBuilder.BuildAllEdges` + `PairGeometryFirst`).
- **Tag parsing, combining, unpairing, and propagation.**
  - Expanded `SizeParser`, `DxfLabelReader`, and `SystemDetector` for `\U+XXXX` / `%%c` diameter
    escapes, `400 dia` / `Ø400`, glued prefixes (`SAD450x200`), and `CHWP` (defaults to CHW - Supply
    with a `chw side defaulted to supply` flag when no supply/return marker is present).
  - `TagMatcher.ApplyGeometryFirst` combines adjacent split system + size labels, unpairs parallel
    CHWS/CHWR lines before matching pipe tags, scores by edge-adjusted distance + geometry affinity,
    and updates `TagMatchSummary` with `Propagated`, `ChwSideAssumedCount`, `UntaggedPairsDropped`,
    and `UntaggedLinesDropped`.
  - `SystemDetector.PropagateTagsAlongRuns` propagates directly matched tags onto connected matching
    elbows/continuations (up to `detection.maxPropagationHops`, default 12).
  - `SystemDetector.ApplySecondaryLayerRules` applies layer rules only as a fallback and skips
    untagged background walls/grids when `detection.requireTagOrRule = true`.
- **Direct Scan & Detect flow.** The ribbon is now `Scan & Detect → Size tags → Preview → Layer mapping (optional)`.
  `ScanCommand` detects geometry and tags right away and offers **Draw ducts & pipes** without
  forcing layer mapping first. `MappingForm` adds a **Workflow** dropdown (`geometry + tags first` /
  `layer rules first`) plus switches for propagation and skipping untagged background geometry.
- **Review page schema v5 support (`web/`).** Added `geometryFirst`, `propagated`,
  `chwSideAssumedCount`, `untaggedPairsDropped`, and `untaggedLinesDropped` to `PreviewSettings` /
  `PreviewTagInfo`, marked CAD layers as optional, and updated help/footer text.
- **The updater can track `main` instead of releases.** `Update-FlowTrace.cmd --source` (and the
  Start-menu **Update FlowTrace** shortcut, which now passes it) checks `origin/main` for new
  commits and, on **Y**, pulls, rebuilds with dotnet and deploys - no release needed. Requires git
  and the .NET SDK; plain `update.cmd` still installs the latest release.
- `update.cmd --source` now pins the checkout to `main` (fetch + checkout + fast-forward pull), so
  a source update always means the latest `main`; `--no-pull` still builds the checkout as-is.

### Changed
- **The drawing's own tag text wins over the layer mapping.** When a tag clearly names a different
  system than the layer rule ("SAD.600x450" on a layer mapped to supply), the tag's system is used
  and marked `from tag text`; a tag that agrees with the rule now confirms it. Previously an
  explicit layer rule always won and tag text could never correct it.

### Fixed
- **Scan & Detect no longer traces every line as a duct or pipe.** The geometry-first sweep turned
  wall double-lines into duct candidates and grid/door singles into pipe candidates, attached tags
  to the nearest of them, and propagated along any touching run — so background geometry was drawn
  over and two parallel CHW pipes collapsed into one centreline between them. Tag-anchored tracing
  (above) seeds only tagged geometry, and tag propagation no longer crosses arbitrary-angle
  touches, tee branches or crossings.
- **A duct drawn as a double rectangle (outer + inner wall lines) now draws as one duct at its
  tagged size.** Nearest-first pairing glued each outer edge to its neighbouring inner edge, so a
  `RAD.600x400` duct was traced as two thin outlines instead of one exact-dimension duct.
  Tag-anchored tracing now also re-pairs the raw edges at exactly the widths the tags name
  (same layer only, concentric duplicates suppressed) and seeds the rebuilt centreline.
- **An imported DWG now feeds tag detection anyway.** FlowTrace matches the import's file name in
  the project folder (falling back to the only DWG there) and reads size and system tags from that
  file, instead of reporting "No CAD link to read tags from".
- **A save batch Revit refuses is now reported as failures, not successes.** The chunked build
  transactions had their `Commit()` result ignored, so a silently rolled-back batch still counted
  as "Created N elements". Every run in a refused batch now counts as failed with an issue, and a
  group that will not save reports that nothing was written to the model.
- **The tag source calls out an imported DWG.** When the drawing sits in the model as an import
  (which hides its file path), FlowTrace cannot read the drawing's own size tags; the note now says
  so and points at Insert > Link CAD or `tags.sourceFile`.
- **The updater runs on stock Windows PowerShell 5.1 again.** `update.cmd --source` (and the
  shortcut's **Y**) aborted with a raw git line such as `From https://...` shown as the error:
  PS 5.1 turns `2>&1`-redirected native stderr into terminating errors under
  `$ErrorActionPreference = 'Stop'`, and git prints normal progress on stderr. The git calls now
  write straight to the console (`fetch`/`pull` stay `--quiet`), and `update.cmd` now normalizes
  hyphenated flags, so `--no-pull`, `--no-hash-check` and `--local-zip` reach PowerShell as
  `-nopull` / `-nohashcheck` / `-localzip` (parameter names contain no hyphens - which is why
  `--no-pull` failed with "A parameter cannot be found ... 'no-pull'").
- **Build launched from the Scan / Mapping / Preview / Size tags dialogs no longer fails with
  "Cannot modify the document for either a read-only external command is being executed, or changes
  to the document are temporarily disabled."** Those commands were declared
  `[Transaction(TransactionMode.ReadOnly)]` but chain into `BuildCommand.RunBuild`
  ("Map layers now" → "Preview now" → "Build from this preview"), so Revit refused
  `TransactionGroup.Start()` on the very first run and every such build rolled back with 0 elements
  written. `Scan`, `Mapping`, `Preview` and `Size tags` are `Manual` now (which opens no transaction
  by itself — `RouteBuilder` remains the only writer, behind its confirm dialog and rollback);
  `Take-off`, `Config`, `Update` and `Help` stay `ReadOnly`.

## 0.5.0 — systems detected on unmapped layers

A layer the rule list does not cover is no longer always left unmapped: FlowTrace now reads the
system from the layer name or from the size tag's own text, flags every guess, and still lets an
explicit rule win.

### Add-in (`addin/`)
- **New `Core/Cad/SystemDetector.cs`.** A first-config schema bump (`schemaVersion` 4, `detection`
  block) with `enabled`, `guessLayersFromName` and `useTagText` — all on by default.
- **Layer name detection.** On a layer no rule covers, unambiguous names are read as a system:
  `SAD` / `SA` / `S/A`, `RAD` / `RA` / `R/A`, `EAD` / `EA` / `E/A`, `CHWS` / `CWS` / `CHS`,
  `CHWR` / `CWR` / `CHR`, the glued forms (`CHWSUP`, `DUCT-RET`), and `SUPPLY` / `RETURN` /
  `EXHAUST` / `SUP` / `RET` / `EXH` only next to a duct word (`DUCT`, `HVAC`, `MECH`, `AIR`, `H-V`).
  A lone `S` or `R` only counts after `CHW` (`H-P-CHW-R`). Names that could mean two things
  (`ELEC-SUPPLY`, `M-HVAC-RETURN-SUPPLY`, bare `CHW`, `S-COLS-STRUCT`) stay unmapped.
- **Tag text detection.** A size tag that names a system (`600x400 SAD`, `DN150 CHWS`,
  `600W x 400H SUPPLY`) sets the system of the run it lands on — even when the layer had no rule
  at all: such a layer is traced as a candidate, and a candidate run nothing tags is dropped again.
  A tag that disagrees with a layer-name guess wins (`450x300 RAD` on an `M-HVAC-SAD` layer becomes
  return duct and says so in the notes). On a layer with an explicit rule the tag only sets the size.
- **Nothing is silent.** Guessed runs carry `system guessed`, tag-named runs `system from tag`; the
  layer list reports `guess: layer name` / `tag text` and the preview gets `systemSource`
  (`rule | guess | tag`), `tags.systemsFromTag`, `tags.detectedLayers` and notes for each.
  A tag-named run is raised to the buildable confidence floor; a guessed run keeps its confidence.
- **Mapping window:** the detection settings grew a **Detect systems on unmapped layers** switch,
  unmapped layers with a readable name are pre-filled in amber as suggestions (`guess: layer name`),
  and **Auto-guess unmapped** now uses the same strict detector (the old loose heuristic could
  guess `S-COLS-STRUCT` as ducts).
- **Review page:** the inspector shows **System from** (`layer rule` / `name guess` / `tag text`),
  the layer panel tags detected layers, and the footer counts detected layers and tag-named systems.
- Tag pipeline: `TagPipeline.HintLayers` and `TagPipeline.Apply`/`TraceEngine.Run` take the layer
  hints so candidate layers are traced; `SystemDetector.FinalizeAfterTags` drops unresolved
  candidates, moves tag-named runs to their system's elevation, and rebuilds `SourceId`.

## 0.4.0 — sizes straight from the DWG

The linked drawing is now the tag source on its own: no `SAVEAS > DXF` export, no CSV export.

### Add-in (`addin/`)
- **New `Core/Tags/DwgLabelReader.cs`** reads `.dwg` with ACadSharp (MIT, pure C#, shipped next to the
  add-in): model-space `TEXT`, `MTEXT`, `ATTRIB`, `ATTDEF` and `MLEADER` text, block expansion with
  the insert transform, multi-line attribute values (`MText`), `%%c`/`%%d` and MTEXT formatting codes,
  and `$INSUNITS` for drawing units. DWG from R14 through AutoCAD 2018+ is supported.
- **`LabelSource`** now prefers the linked DWG itself, then a DXF / labels CSV next to it, then the
  project folder. **`LabelReader`** dispatches `.dwg` to the new reader; `sourceKind` gains `dwg`
  (`auto | dwg | dxf | csv`), and the **Size tags** window offers `.dwg` in the picker and *Use CAD
  link* selects the linked DWG.
- **Unreadable DWG degrades, never crashes:** an old, corrupt or password-protected file comes back as
  a warning with the DXF/CSV fallback still available.
- **Fixed two long-standing label placement bugs shared by DWG and DXF** (`DxfLabelReader`, new reader):
  attribute values (`ATTRIB`) already carry world coordinates, but the insert transform was applied a
  second time, moving every block tag; and justified text now anchors at its alignment point (group
  11/21) instead of the insert point, matching AutoCAD's own placement. Newline/`^J`/`^M` control
  characters in MTEXT and attribute values are collapsed so the same tag reads the same from either
  file.
- **Block tags with a non-zero base point, rotation or scale land where AutoCAD draws them.** The
  insert transform is built with the DXF rule (translate · rotate · scale · translate(−base point))
  instead of ACadSharp's `Insert.GetTransform()`, which subtracts the base point in world space.
- **Fixed square duct tags (`350x350`) being read as round.** `SizeParser.Apply` treated equal
  width and height as a diameter, so a square tag on an MEP plan such as `RAD.350x350` became Ø350 and
  failed the shape check on a rectangular run. A tag written `AxB` stays rectangular; a diameter still
  needs `Ø` / `DN` / `DIA` or a bare single number.
- `ACadSharp` 3.8.67 package added (plus `System.Memory` on net48); `Verify-Package.ps1` fails the
  release if `ACadSharp.dll` is missing from the package.

### Samples & docs
- New `samples/tags/labels.dwg` fixture with the same known content as `labels.dxf` (9 labels, 6
  sizes); the DXF fixture's `ATTRIB` coordinates were corrected to world coordinates.
- `docs/TAGS.md`, `docs/ARCHITECTURE.md`, `README.md` and the review-page sample describe the DWG as
  the tag source, with DXF/CSV as fallbacks.

## 0.3.2 — readable mapping window

- The mapping window's **Detection settings** strip was a single row of eight controls and overlapped
  itself once "Duct aspect ratio" was added (labels clipped, numbers on top of each other). It is now a
  4 x 2 grid with fixed spacing, and the button row grew so "Auto-guess unmapped" stops wrapping.
- (0.4.0 note: the "DWG itself is not enough" wording added in 0.3.2 is superseded — FlowTrace now
  reads the linked DWG directly.)

## 0.3.1 — a tag always outranks the aspect ratio

- A size tag that disagrees with a height derived from `ductAspectRatio` no longer raises a false
  `size conflict`, and the `height from aspect ratio` flag is dropped when the tag replaces it. The
  ratio only ever fills a gap: a tag, a layer rule or a size in the layer name still wins.

## 0.3.0 — duct heights from a width:height ratio

A plan drawing gives a rectangular duct's width (the gap between its two long edges) and never its
height, so runs traced from geometry alone had half a size and were skipped by the build. An optional
ratio turns that width into a buildable size.

### Add-in (`addin/`)
- New `geometry.ductAspectRatio` (mapping window: **Duct aspect ratio w:h**, `0` = off). When set, a
  rectangular duct run with a measured width and no tagged or ruled size gets
  `height = width / ratio`, rounded to 5 mm and floored at 25 mm.
- Such runs are recorded as `sizeSource: geometry` with the flag **`height from aspect ratio`**, and the
  preview adds a note counting them. A tag or a layer size still outranks the ratio, and the default
  (`0`) leaves the previous "size unknown, skip" behaviour untouched.
- The flag also appears in the review page and the take-off, so an audited schedule can separate
  measured sizes from conventional ones.

## 0.2.1 — scanning imported CAD works again

### Add-in (`addin/`)
- **Fixed `Scan CAD` failing on every plan view.** `Options.DetailLevel` and `Options.View` cannot both
  be assigned: the `View` setter throws `InvalidOperationException` ("DetailLevel is already set when
  DetailLevel is set view-specific geometry can't be extracted"), which Revit surfaces as a blocking
  error dialog and no scan at all. Revised `CadScanner.BuildOptions` sets the detail level only —
  imported CAD is model geometry, not view-specific geometry, so no view is needed.

## 0.2.0 — sizes from the drawing's tags

Duct and pipe sizes now come from the **tags on the drawing** instead of the layer name, which is what
the brief asked for. The Revit API does not expose text from imported or linked CAD, so the text is read
from the drawing file itself (DXF, or a `Text,X,Y` CSV) and joined to the traced runs by position.

### Add-in (`addin/`)
- **`Core/Tags/`**: `LabelSource` (configured file → DXF beside the linked DWG → project folder),
  `DxfLabelReader` (TEXT/MTEXT/ATTRIB/ATTDEF, block expansion with scale/rotation/base point,
  `$INSUNITS`, `%%d`/`%%c`/MTEXT formatting codes), `CsvLabelReader` (header discovery, any column
  order, `DATAEXTRACTION` friendly), `TagMatcher` (placement + join + refusal rules).
- **Placement**: `import-transform` (uses the CAD link's transform, now captured by `CadScanner`),
  `identity`, `bounds-fit` (both axes must agree), and `auto` which keeps whichever lands the most tags.
- **Precedence**: tag → layer rule size → layer name → measured paired-edge width → flagged unknown.
  A tag only replaces a lower source; it never downgrades another tag.
- **Refusals, not guesses**: ambiguous tags, tags beyond `maxLeaderMm`, rectangular sizes on pipes and
  round sizes on rectangular ducts are counted and flagged (`size conflict`), never applied.
- **`sizeSource` provenance** on every run (`tag | rule | layer | geometry | default | review | none`),
  in the preview, the take-off and the review page. `SizeParser.ParseTag` handles tag text such as
  `600W x 400H SUPPLY` and `DN150 CHWS`.
- **Size tags window** (ribbon: *Size tags*): pick the file, choose units/placement/tolerances, **Test**
  (a read-only trace + join, reported in the window), then save and preview.
- `FlowTrace/tags.json` summary; preview `tags` block and notes; review overrides marked `review`.
- Config `tags` block (schema 3, defaults added on load); preview schema 3.
- `Session.Pipeline.Preview` runs the tag pass between tracing and the preview build.

### Updater (`update.cmd`)
- Fixed the "property 'Count' cannot be found" failure on a repo with exactly **one** published
  release: PowerShell unrolls a single-element array on return, so the release list is now wrapped
  with `@()` at both call sites.
- `--version <x.y.z>` no longer needs the GitHub API: if the lookup fails (proxy, rate limit), the
  updater falls back to the public `releases/download/<tag>/<asset>` URLs and still verifies the
  SHA-256.
- Lookup failures now report the underlying exception instead of a generic network hint.
- Fixed the first-install crash on a clean machine ("The property 'Name' cannot be found"): probing a
  `PSCustomObject` that has no properties yet (a fresh `state.json` has no entry for Revit 2026) is a
  hard error under `Set-StrictMode -Version 2.0`. Property probing now goes through `Test-HasProperty`
  / `Get-PropertyValue` / `Remove-PropertyValue` everywhere, including `--check`, `--rollback` and
  `--uninstall`, which had the same latent fault.

### Review page (`web/`)
- Inspector shows **where the size came from** as a badge, and the footer shows `tags 118/131`.
- `preview.tags` notes are surfaced in the notes tab; sample data now demonstrates tag, layer and
  measured sizes side by side (schema 3).

### Docs
- New [docs/TAGS.md](docs/TAGS.md); size precedence updated in README, ARCHITECTURE and MAPPING;
  REVIEW-PAGE documents the provenance badges.

## 0.1.0 — first usable build

Rebuilt the project around a read → review → build → measure pipeline, with a `cmd` updater.

### Add-in (`addin/`)
- **Read-only CAD scan** of imported *and* linked DWG: transforms applied, nested blocks traversed,
  layer names resolved from graphics styles, per-import diagnostics and warnings.
- **Layer mapping window** (WinForms): every layer found, its curve/run counts, a system dropdown, an
  optional fixed size, and name-based auto-guess suggestions. Saves `exact` rules on top of the generic
  wildcards, per project or per user.
- **Centre-line extraction** for both drawing conventions: single-line centre-line layers and
  paired-edge ducts (parallel detection, overlap, skew, width from geometry), with per-layer auto
  detection and a config override.
- **Cleaning**: endpoint snapping on a spatial hash, collinear merging, duplicate removal, minimum
  length, stable `SourceId` hashes. Crossings are never joined.
- **Size resolution** from layer rules, layer names (`600x400`, `Ø150`, `DN150`) or paired-edge width,
  with `size unknown` / `size conflict` flags and a skip-by-default policy.
- **Preview artifacts**: `preview.json` (+ timestamped copy) written next to the `.rvt`, a JSON contract
  shared with the review page.
- **Transactional build**: validated project types only, chunked transactions in one transaction group,
  per-element error log, failure-ratio rollback, duplicate-safe re-runs via extensible storage
  `SourceId` tagging.
- **Reconciliation + take-off**: quantities by level / system / size, duct surface area, separate
  exclusions CSV, element-level match report.
- **Ribbon**: Scan CAD · Layer mapping · Preview · Build · Take-off · Config · Check for update · Help.
- **In-Revit update check** against GitHub releases, with the exact `update.cmd` command to run.

### Updater (`update.cmd`, `tools/`)
- `update.cmd` with `--check`, `--install`, `--source`, `--rollback`, `--uninstall`, `--revit`,
  `--version`, `--local-zip`, `--json`, `--help`; `--flag` and `-Flag` both accepted.
- Versioned side-by-side installs (`%LOCALAPPDATA%\FlowTrace\addins\<year>\<version>`), manifests in
  `%APPDATA%\Autodesk\Revit\Addins\<year>`, state file for rollback.
- SHA-256 verification against published `.sha256` assets; install aborts on mismatch.
- Revit year detection from the registry, then from `%ProgramFiles%\Autodesk`.
- `Build-FlowTrace.ps1` builds and packages per Revit year; `Verify-Package.ps1` checks a zip before it
  is published or installed.

### Updater (`update.cmd`)
- Fixed the "property 'Count' cannot be found" failure on a repo with exactly **one** published
  release: PowerShell unrolls a single-element array on return, so the release list is now wrapped
  with `@()` at both call sites.
- `--version <x.y.z>` no longer needs the GitHub API: if the lookup fails (proxy, rate limit), the
  updater falls back to the public `releases/download/<tag>/<asset>` URLs and still verifies the
  SHA-256.
- Lookup failures now report the underlying exception instead of a generic network hint.

### Review page (`web/`)
- Drag-and-drop the add-in's `preview.json`; synthetic sample plan for exploring the UI.
- Zoomable/pannable plan view, system filters, level filter, flagged-only mode, exclusion markers.
- Run inspector with approve / exclude / reset and width / height / diameter overrides.
- Live layer re-mapping with rule export; take-off table by system and size; CSV export.
- Decisions export in the exact format the add-in consumes.

### CI
- `release.yml` builds Revit 2022 – 2026 in a matrix, packages zips with hashes and publishes a release
  on `v*` tags.

### Known gaps
- Straight runs only: no fittings, transitions, hangers, insulation or equipment.
- No DWG text parsing (the Revit API does not expose it) — sizes come from layers, rules or geometry.
- Multi-storey drawings must be traced one level at a time.
