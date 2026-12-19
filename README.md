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
   Scan CAD (read only)  ->  layers, curve counts, warnings
          |
   Layer mapping         ->  duct / CHW systems, tolerances, level
          |
   Size tags (read only) ->  duct / pipe sizes from the drawing's tags (read from the DWG)
          |
   Preview (read only)   ->  FlowTrace/preview-latest.json  +  browser review page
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
**restart Revit**: a **FlowTrace** tab appears with `Scan CAD · Layer mapping · Size tags · Preview · Build · Take-off`.

Don't want to build? Install a published release instead:

```cmd
update.cmd
```

That downloads the release asset matching each installed Revit year, verifies its SHA-256 and writes
the add-in manifest. See [docs/UPDATING.md](docs/UPDATING.md) for the full updater reference.

### The review loop

1. **Scan CAD** — pick the level/view where the DWG sits, read every curve.
2. **Layer mapping** — map each CAD layer to a system (`duct-supply`, `chw-return`, …) or `ignore`.
   Layers the rules do not cover are still detected where the name is unambiguous (`M-HVAC-SAD`,
   `H-P-CHW-R`) or a size tag names a system (`600x400 SAD`, `DN150 CHWS`). Every guess is flagged
   (`system guessed` / `system from tag`), shown with its source on the review page, and a rule you
   set always wins — see [docs/MAPPING.md](docs/MAPPING.md).
3. **Size tags** — the linked DWG is read directly (Revit never exposes imported CAD text, so FlowTrace
   reads the drawing file itself; a DXF or `Text,X,Y` CSV also works). Duct and pipe sizes come from
   the drawing's own tags; a tag beats a layer rule, and a tag that cannot be placed unambiguously is
   reported instead of guessed — see [docs/TAGS.md](docs/TAGS.md).
4. **Preview** — writes `FlowTrace/preview-latest.json` next to your `.rvt`.
5. **Review page** — the browser app in `web/`:

   ```cmd
   cd web
   npm install
   npm run dev
   ```

   Drag `preview-latest.json` onto the page, approve/exclude runs, fix sizes, re-map layers, then
   **Export decisions** as `preview-latest.decisions.json` in the same folder.
6. **Build** — FlowTrace re-reads the preview and the decisions file, asks for confirmation, then
   creates ducts/pipes in chunked transactions inside one transaction group.
7. **Take-off** — CSV quantities by level, system and size, plus a separate exclusions file.

---

## 2. What it actually does

| Step | Behaviour |
| --- | --- |
| CAD access | `ImportInstance` (imported **and** linked), nested block geometry, transforms applied. Geometry is already in Revit internal units — no unit guessing. |
| Layers | Read from the CAD graphics style category (`A-DUCT-SUPPLY`, `H-P-CHWS`, …). Ordered wildcard / contains / exact / regex rules decide the system. |
| Runs | Single-line centre-line layers **or** paired-edge ducts. The mode is detected per layer (`auto`) or forced in config. |
| Cleaning | Endpoint snapping, collinear merging, duplicate removal, minimum length, per-system dedupe. |
| Sizes | From the drawing's **size tags** first (`600x400`, `DN150`, `Ø200`), then `layer rule size`, then the layer name, then the paired-edge width. Every run records where its size came from (`sizeSource`). Unknown sizes are flagged, and by default **not built**. |
| Tags | Read straight from the linked DWG (or a DXF / `Text,X,Y` CSV of the same drawing), joined to the traced runs by position using the CAD link's transform. Ambiguous, far-away and shape-mismatched tags are reported, never applied. A tag that names a system (`600x400 SAD`, `DN150 CHWS`) also sets the run's system — flagged `system from tag`. |
| Systems | Ordered layer rules first; then, for unmapped layers only, an unambiguous layer name or a size tag naming a system. Ambiguous names stay unmapped; every guess is flagged and a rule always wins. |
| Levels | Level of the CAD import, else nearest level below, else the lowest level; can be forced by name. Elevation = level + per-system offset. |
| Build | `Duct.Create` / `Pipe.Create` with types and system types that already exist in the project. Sizes applied by parameter name. |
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
