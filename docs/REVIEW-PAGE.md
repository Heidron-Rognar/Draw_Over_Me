# Review page (`web/`)

A single-page React app for reviewing what FlowTrace traced before anything is built in Revit.
It is deliberately dumb: no CAD parsing, no Revit access, no network calls. It reads one JSON file and
writes one JSON file.

## Run it

```cmd
cd web
npm install
npm run dev        :: http://localhost:5173
npm run build      :: single-file dist/index.html you can email or host anywhere
```

`npm run build` inlines everything into one `dist/index.html` (via `vite-plugin-singlefile`), so you can
drop it on a share, a GitHub Pages site or open it from disk.

## The loop

1. In Revit: **Preview** writes `FlowTrace\preview-latest.json` next to the `.rvt`.
2. Drag that file onto the page (or use *Load preview.json*).
3. Review:
   * solid lines are traced runs, dashed lines are flagged;
   * `×` markers are exclusions (things FlowTrace refused to build);
   * left panel: hide systems, re-map CAD layers live;
   * click a run for size, **where the size came from**, length, elevation, confidence, layer,
     SourceId and flags;
   * **Approve** / **Exclude**, override width/height/diameter (the override is tagged
     `review override` and exported with the decisions).
4. **Export decisions** → `preview-latest.decisions.json`. Save it next to `preview-latest.json`.
5. In Revit: **Build**. The add-in loads the decisions file automatically, applies it to both the
   preview and the buildable segments, and then asks for confirmation.

Approvals and overrides are also kept in `localStorage` per preview, so a refresh does not lose work.

## Size provenance

Every run carries `sizeSource`, and the inspector shows it as a badge:

| `sizeSource` | Badge | Meaning |
| --- | --- | --- |
| `tag` | **size tag** (green) | read from the drawing's own size tag — the primary source |
| `rule` | **layer rule** (grey) | fixed `size` on the matching layer rule |
| `layer` | **layer name** (grey) | parsed out of the layer name |
| `geometry` | **measured** (amber) | width between paired CAD edges |
| `default` | **system default** (red) | fallback from the system profile — not in the drawing |
| `review` | **review override** (blue) | set on this page |
| `none` | **not set** (grey) | no size; the run stays flagged and Build skips it |

The footer shows `tags 118/131` when the preview has a `tags` block: how many size labels were applied
out of the ones that contained a size. The preview's `tags.notes` explain what was skipped
(`ambiguous`, `unmatched`, `conflicts`), and those notes also appear in the **notes** tab.

## What the page computes

* **Lengths** — plan length of each run, summed per system and size.
* **Duct area** — perimeter × length (`2 × (w + h) × L`, or `π × ⌀ × L` for round). Pipes report zero
  duct area on purpose; they are linear items.
* **Flags / approvals** — counts per group, and totals in the footer.

It does **not** price anything, add waste, or invent fittings. Those belong to the estimate, with the
estimator's own rates.

## Decisions contract

```jsonc
{
  "schemaVersion": 1,
  "generatedUtc": "2026-12-19T10:02:00Z",
  "previewId": "Level 1 - HVAC coordination|2026-12-19T09:12:00Z",
  "decisions": [
    { "sourceId": "ft-1a2b3c4d", "state": "approved" },
    { "sourceId": "ft-9f8e7d6c", "state": "excluded" },
    { "sourceId": "ft-4c3b2a19", "state": "approved", "widthMm": 700, "heightMm": 400 }
  ]
}
```

Matching is by `sourceId`, which is stable across sessions and machines. Unknown ids are reported and
ignored. `previewId` is informational — if it does not match the current preview, the add-in still
applies decisions by `sourceId` but adds a note.

With `policies.buildSelection = "approved-only"`, only approved runs are built; with the default
`"all-resolved"`, everything that is not explicitly excluded, is above the confidence threshold and has
a size gets built. Use `approved-only` when you want an explicit sign-off per run.

## Other exports

| Button | File | Use |
| --- | --- | --- |
| Take-off CSV | `flowtrace-takeoff.csv` | quick check in Excel before the Revit take-off exists |
| Layer rules | `flowtrace-layer-rules.json` | paste the `layers` array into `flowtrace.config.json` |

## Design notes

* Dark, dense, keyboard-free: it is a review tool for one estimator on a big screen.
* Colours match the add-in's system colours (`TraceSystems.Color`) so a run keeps its identity.
* Y is flipped once (`bounds.height - y`) so CAD coordinates display the right way up in SVG.
* Everything is client-side; no telemetry, no uploads, no fonts from a CDN.
