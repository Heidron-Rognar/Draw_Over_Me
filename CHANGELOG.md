# Changelog

All notable changes to FlowTrace. Version numbers match `VERSION` and the git tag.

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
