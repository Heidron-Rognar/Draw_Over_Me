# FlowTrace — draw over imported CAD, in Revit

FlowTrace reads the HVAC CAD that is already linked or imported into a Revit model, works out which
lines are **supply duct, return duct, exhaust duct, CHW supply and CHW return**, shows you the traced
runs for review, and only then creates native Revit ducts and pipes on a validated level — followed by
a CSV take-off.

The point is the order of operations: **read → review → build → measure**. Nothing touches the model
until you have seen every run, every flag and every exclusion.

```
 imported / linked DWG
          |
   Scan & Detect         ->  read tags first ("SAD 450 x 200", "CHWP 400 dia" / Ø400), seed only the
          |                  duct / CHWP geometry each tag names (paired edges matching the tag size,
          |                  the single pipe line it sits on), grow along that run's own elbows
          |                  -> offer "Draw ducts & pipes"
          |
   Size tags (optional)  ->  pick/test the DWG, DXF or CSV tag file if auto-detect missed it
          |
   Preview (read only)   ->  FlowTrace/preview-latest.json  +  browser review page
          |
   Layer mapping (opt.)  ->  secondary fallback rules, tolerances & workflow mode toggle
          |
   Build (transactional) ->  native ducts + pipes, SourceId tagged, duplicate safe
          |
   Take-off              ->  CSV by level / system / size + exclusions
```

---

## 1. Quick start (Windows)

```cmd
git clone https://github.com/Heidron-Rognar/Draw_Over_Me.git
cd Draw_Over_Me
update.cmd --source
```

`--source` builds the add-in for the Revit versions found on your machine and installs it. Then
**restart Revit**: a **FlowTrace** tab appears with `Scan & Detect · Size tags · Preview · Layer mapping (optional) · Build · Take-off`.

Don't want to build? Install a published release instead:

```cmd
update.cmd
```

That downloads the release asset matching each installed Revit year, verifies its SHA-256 and writes
the add-in manifest. See [docs/UPDATING.md](docs/UPDATING.md) for the full updater reference.

### The primary workflow (tags first)

1. **Scan & Detect** — finds the imported or linked DWG, reads its tags first (`SAD 450 x 200`,
   `CHWP 400 dia`, `CHWP Ø400`, `DN150 CHWS`, split labels), then draws over only the geometry each
   tag names: a rectangular tag seeds the paired duct edges whose gap matches the tag, a CHWP tag
   seeds the single pipe line it sits on (or its own line of a double-line CHW pair — never the
   centreline between supply and return). Seeded runs then grow along their own elbows and
   continuations; every other line in the drawing (walls, grids, untagged ducts) is left alone.
   Layer rules remain as a fallback for drawings with no readable tags.
2. **Size tags** *(optional)* — if the DWG is embedded or tags live in a companion DXF/CSV, pick
   the file and test the match before building.
3. **Preview** — writes `FlowTrace/preview-latest.json` next to your `.rvt` (schema v5).
4. **Layer mapping** *(optional secondary fallback)* — only needed to override specific layers,
   ignore noisy layers, tune tolerances, or switch back to `layer rules first`. See
   [docs/MAPPING.md](docs/MAPPING.md).
5. **Review page** — the browser app in `web/`:

   ```cmd
   cd web
   npm install
   npm run dev
   ```

   Drag `preview-latest.json` onto the page, approve/exclude runs, fix sizes, optionally override
   layers, then **Export decisions** as `preview-latest.decisions.json` in the same folder.
6. **Build** — FlowTrace re-reads the preview and the decisions file, asks for confirmation, then
   creates native ducts/pipes in chunked transactions inside one transaction group.
7. **Take-off** — CSV quantities by level, system and size, plus a separate exclusions file.

---

## 2. What it actually does

| Step | Behaviour |
| --- | --- |
| CAD access | `ImportInstance` (imported **and** linked), nested block geometry, transforms applied. Geometry is already in Revit internal units — no unit guessing. |
| Geometry detection | Tag-anchored mode (`detection.tagAnchored = true`, schema v6) reads the DWG tags first and seeds only matching geometry: paired duct edges (angle-bucketed sweep-and-prune, including elongated rectangles and cross-layer pairs) whose gap matches a rectangular tag, and single pipe lines for CHWP/CHWS/CHWR tags. Curves are scanned across **all** layers regardless of layer name — even on layer `0` — but a line becomes a duct/pipe only when a tag (or a tagged run) reaches it. |
| Tags & sizes | Read straight from the linked/imported DWG (DXF / `Text,X,Y` CSV also work). Decodes `\U+XXXX` / `%%c` diameter symbols, glued tokens (`SAD450x200`), `400 dia` / `Ø400`, and bare `CHWP` (defaults to CHW — Supply, flagged). Combines split system + size labels and splits parallel CHWS/CHWR lines mistakenly paired together. |
| Leader & semantics companion | Offline in-process `DwgCompanionEngine` extracts `MLEADER` arrow tips (including multi-arrow multileaders), classic `LEADER` entities (DWG & DXF), and loose short `LINE`/`LWPOLYLINE` dogleg leader chains (up to 3 hops). Arrow hits outrank text proximity in crowded corridors; un-anchored tags use text-rotation alignment and geometry affinity. Also reads DWG linetype/color semantics (dropped by Revit's `ImportInstance`) to guard propagation and favor `CENTER` pipe lines. |
| Propagation | Directly tagged runs propagate system and size only along their own run: straight continuations and ~90° elbows of matching width/diameter (mitred paired-edge elbows are joined at the corner first; branches at tees and crossings do not inherit), up to `maxPropagationHops` (default 12), flagged `propagated from tagged run`. |
| Layers (secondary) | Only applied where no tag settled a run (explicit exact rules beat name guesses). Untagged background runs with no tag and no layer rule are skipped when `requireTagOrRule` is on. Layer rules remain optional and can still be switched to `layer rules first`. |
| Cleaning | Endpoint snapping, cross-layer collinear merging for paired edges, same-layer merging for single lines, duplicate removal, minimum length. |
| Levels | Level of the CAD import, else nearest level below, else the lowest level; can be forced by name. Elevation = level + per-system offset. |
| Build | `Duct.Create` / `Pipe.Create` with types and system types that already exist in the project. Sizes applied by parameter name (`width >= height`). |
| Traceability | Every created element carries its CAD `SourceId` in extensible storage + comments, so re-runs skip duplicates and quantities reconcile. |
| Failures | Per-element error log, failure ratio threshold, automatic rollback of the whole group. |

**Explicitly out of scope today:** fittings and transitions, hangers, insulation, equipment, CAD
formats other than DWG/DXF, OCR of vectorised drawings, and any pricing. Straight runs only, flagged
honestly.

---

## 3. The updater (`update.cmd`)

Double-click **`Update-FlowTrace.cmd`** if you would rather not type: it checks, tells you what it
found, and updates when you press **Y**. Run `Update-FlowTrace.cmd --shortcut` once to put
**Update FlowTrace** in the Start menu, where typing `flowtrace` will find it - the shortcut runs
with `--source`, so it always updates from `main` (git + .NET SDK required). Everything below is the
same updater without the prompt; plain `update.cmd` still installs the latest release.

| Command | What it does |
| --- | --- |
| `update.cmd` | install / update to the latest release for every installed Revit year |
| `update.cmd --check` | report only — exit code `2` when an update exists (script friendly) |
| `update.cmd --source` | update to `origin/main` + build from this checkout + deploy (dev loop) |
| `update.cmd --source --no-pull` | build what is on disk right now |
| `update.cmd --rollback` | switch the manifest back to the previously installed version |
| `update.cmd --uninstall` | remove manifests (`--force` also deletes downloaded versions) |
| `update.cmd --revit 2024,2025` | restrict to specific years |
| `update.cmd --version 0.2.0` | install a specific release |
| `update.cmd --local-zip x.zip` | install from a zip you already have (offline / USB) |
| `update.cmd --json` | machine readable result |

* Versions install **side by side** (`%LOCALAPPDATA%\FlowTrace\addins\<year>\<version>`), so a running
  Revit is never blocked by a locked DLL — the next start picks up the new build.
* Manifests live in `%APPDATA%\Autodesk\Revit\Addins\<year>\FlowTrace.addin`.
* Downloads are hash-verified against the published `.sha256` asset; mismatches abort.
* Exit codes: `0` ok, `1` error, `2` update available (`--check`), `3` nothing to do.

---

## 4. Repository layout

```
addin/                       C# Revit add-in (Revit 2022-2026)
  FlowTrace.Revit/           App, ribbon, commands, UI
    Core/                    config, CAD scan, geometry, build, take-off
  Directory.Build.props      one switch per Revit year
web/                         browser review page (React + Vite, single-file build)
tools/                       update / build / verify PowerShell
update.cmd                   the cmd entry point
flowtrace.json               updater configuration (repo, asset naming, paths)
VERSION                      current version, stamped into the assembly
docs/                        architecture, mapping rules, updating, building, review page
.github/workflows/           CI: build every Revit year, package, publish release
```

| Doc | Contents |
| --- | --- |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | pipeline, algorithms, JSON contracts, extension points |
| [docs/MAPPING.md](docs/MAPPING.md) | layer rules, size parsing, tolerance tuning |
| [docs/TAGS.md](docs/TAGS.md) | size tags: reading the DWG, placement, refusals, config |
| [docs/UPDATING.md](docs/UPDATING.md) | updater internals, install layout, releases, troubleshooting |
| [docs/BUILDING.md](docs/BUILDING.md) | building locally, offline builds, CI matrix |
| [docs/REVIEW-PAGE.md](docs/REVIEW-PAGE.md) | review page, decisions file, hosting |
| [docs/AGENT-BRIEF.md](docs/AGENT-BRIEF.md) | the original product/engineering brief |

---

## 5. Requirements

* Revit **2022 – 2026** (2022/2023/2024 → .NET Framework 4.8, 2025/2026 → .NET 8).
* Windows 10/11, Windows PowerShell 5.1 (built in).
* To build: .NET SDK 8 (`dotnet --version`). MSBuild from Visual Studio works too.
* Node 20+ for the review page.

## 6. Status

Early, deliberately small, and honest about it:

* Every number comes with its provenance (SourceId, layer, confidence, flags, and which source
  supplied the size).
* Anything unresolved is excluded and listed — never counted, never guessed.
* Validate the take-off against a manual one on **one floor** before rolling it out.

CAD text is treated strictly as data, never as instructions.
