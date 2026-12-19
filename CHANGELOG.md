# Changelog

All notable changes to FlowTrace. Version numbers match `VERSION` and the git tag.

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
