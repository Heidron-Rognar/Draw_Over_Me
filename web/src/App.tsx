import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { Inspector, type SizePatch } from "./components/Inspector";
import { LayerPanel } from "./components/LayerPanel";
import { PlanView } from "./components/PlanView";
import { TakeoffTable, buildTakeoffRows } from "./components/TakeoffTable";
import { Badge, Button, Panel, Stat } from "./components/ui";
import { downloadText, toCsv } from "./lib/download";
import { formatDate } from "./lib/format";
import { buildSamplePreview } from "./lib/sample";
import {
  TRACEABLE_SYSTEMS,
  computeCounts,
  isFlagged,
  systemMeta,
  type DecisionsFile,
  type PreviewModel,
  type PreviewSegment,
  type SegmentState,
  type SystemKey,
} from "./types";

interface Decision {
  state: SegmentState;
  widthMm?: number | null;
  heightMm?: number | null;
  diameterMm?: number | null;
}

type DecisionMap = Record<string, Decision>;

const STORAGE_PREFIX = "flowtrace.review.";

function storageKey(preview: PreviewModel | null): string | null {
  if (!preview) return null;
  return `${STORAGE_PREFIX}${preview.document?.title ?? "untitled"}|${preview.generatedUtc ?? ""}`;
}

function normalizePreview(raw: unknown): PreviewModel {
  const data = raw as Partial<PreviewModel>;
  if (!data || !Array.isArray(data.segments)) {
    throw new Error("This file has no 'segments' array - it does not look like a FlowTrace preview.json.");
  }
  const segments = data.segments.map((segment, index) => ({
    ...segment,
    id: segment.id ?? `S${String(index + 1).padStart(4, "0")}`,
    flags: Array.isArray(segment.flags) ? segment.flags : [],
    state: (segment.state ?? "pending") as SegmentState,
    confidence: typeof segment.confidence === "number" ? segment.confidence : 0.5,
    lengthMm:
      typeof segment.lengthMm === "number"
        ? segment.lengthMm
        : Math.hypot(segment.x2 - segment.x1, segment.y2 - segment.y1),
  }));

  let bounds = data.bounds;
  if (!bounds) {
    const xs = segments.flatMap((segment) => [segment.x1, segment.x2]);
    const ys = segments.flatMap((segment) => [segment.y1, segment.y2]);
    const minX = Math.min(...xs, 0);
    const minY = Math.min(...ys, 0);
    const maxX = Math.max(...xs, 1000);
    const maxY = Math.max(...ys, 1000);
    bounds = {
      minX: 0,
      minY: 0,
      maxX: maxX - minX,
      maxY: maxY - minY,
      width: maxX - minX,
      height: maxY - minY,
      originX: minX,
      originY: minY,
    };
  }

  return {
    schemaVersion: data.schemaVersion ?? 3,
    generator: data.generator,
    generatedUtc: data.generatedUtc,
    units: data.units ?? "mm",
    document: data.document,
    bounds,
    levels: data.levels ?? [],
    systems: data.systems ?? [],
    layers: data.layers ?? [],
    exclusions: data.exclusions ?? [],
    settings: data.settings,
    tags: data.tags,
    notes: data.notes ?? [],
    cadFiles: data.cadFiles ?? [],
    segments,
  };
}

export default function App() {
  const [preview, setPreview] = useState<PreviewModel | null>(null);
  const [sourceLabel, setSourceLabel] = useState<string>("");
  const [decisions, setDecisions] = useState<DecisionMap>({});
  const [layerOverrides, setLayerOverrides] = useState<Record<string, SystemKey>>({});
  const [hiddenSystems, setHiddenSystems] = useState<Set<string>>(new Set());
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [levelFilter, setLevelFilter] = useState<string>("all");
  const [flaggedOnly, setFlaggedOnly] = useState(false);
  const [showExclusions, setShowExclusions] = useState(true);
  const [tab, setTab] = useState<"takeoff" | "exclusions" | "notes">("takeoff");
  const [error, setError] = useState<string | null>(null);
  const [toast, setToast] = useState<string | null>(null);
  const [helpOpen, setHelpOpen] = useState(false);
  const [dragging, setDragging] = useState(false);
  const fileInput = useRef<HTMLInputElement | null>(null);

  const key = storageKey(preview);

  const applyPreview = useCallback((model: PreviewModel, label: string) => {
    setPreview(model);
    setSourceLabel(label);
    setSelectedId(null);
    setLevelFilter("all");
    setHiddenSystems(new Set());
    setLayerOverrides({});
    setError(null);

    const storedKey = storageKey(model);
    let restored: DecisionMap = {};
    if (storedKey) {
      try {
        const raw = window.localStorage.getItem(storedKey);
        if (raw) {
          const parsed = JSON.parse(raw) as { decisions?: DecisionMap; layerOverrides?: Record<string, SystemKey> };
          restored = parsed.decisions ?? {};
          setLayerOverrides(parsed.layerOverrides ?? {});
        }
      } catch {
        restored = {};
      }
    }
    setDecisions(restored);
  }, []);

  useEffect(() => {
    if (!key) return;
    try {
      window.localStorage.setItem(key, JSON.stringify({ decisions, layerOverrides }));
    } catch {
      /* storage is a convenience, not a requirement */
    }
  }, [key, decisions, layerOverrides]);

  useEffect(() => {
    if (!toast) return;
    const timer = window.setTimeout(() => setToast(null), 3200);
    return () => window.clearTimeout(timer);
  }, [toast]);

  const loadFile = useCallback(
    async (file: File) => {
      try {
        const text = await file.text();
        const model = normalizePreview(JSON.parse(text));
        applyPreview(model, file.name);
        setToast(`Loaded ${file.name} - ${model.segments.length} runs`);
      } catch (loadError) {
        setError(loadError instanceof Error ? loadError.message : "Could not read that file.");
      }
    },
    [applyPreview],
  );

  useEffect(() => {
    const onDragOver = (event: DragEvent) => {
      event.preventDefault();
      setDragging(true);
    };
    const onDragLeave = (event: DragEvent) => {
      if (event.relatedTarget === null) setDragging(false);
    };
    const onDrop = (event: DragEvent) => {
      event.preventDefault();
      setDragging(false);
      const file = event.dataTransfer?.files?.[0];
      if (file) void loadFile(file);
    };
    window.addEventListener("dragover", onDragOver);
    window.addEventListener("dragleave", onDragLeave);
    window.addEventListener("drop", onDrop);
    return () => {
      window.removeEventListener("dragover", onDragOver);
      window.removeEventListener("dragleave", onDragLeave);
      window.removeEventListener("drop", onDrop);
    };
  }, [loadFile]);

  /** Optional browser layer override (secondary to tags and geometry detection). */
  const effectiveSegments = useMemo<PreviewSegment[]>(() => {
    if (!preview) return [];
    return preview.segments.map((segment) => {
      const decision = decisions[segment.sourceId];
      const system = layerOverrides[segment.layer] ?? segment.system;
      const widthMm = decision?.widthMm ?? segment.widthMm ?? null;
      const heightMm = decision?.heightMm ?? segment.heightMm ?? null;
      const diameterMm = decision?.diameterMm ?? segment.diameterMm ?? null;
      // Keep the label in step with an override so the take-off groups correctly.
      const sizeLabel = diameterMm
        ? `DN${Math.round(diameterMm)}`
        : widthMm && heightMm
          ? `${Math.round(widthMm)}x${Math.round(heightMm)}`
          : segment.sizeLabel;
      return {
        ...segment,
        system,
        state: decision?.state ?? segment.state,
        widthMm,
        heightMm,
        diameterMm,
        sizeLabel,
      };
    });
  }, [preview, decisions, layerOverrides]);

  const stateById = useMemo(() => {
    const map: Record<string, SegmentState> = {};
    for (const segment of effectiveSegments) {
      map[segment.sourceId] = segment.state;
    }
    return map;
  }, [effectiveSegments]);

  const filteredSegments = useMemo(
    () =>
      effectiveSegments.filter((segment) => {
        if (levelFilter !== "all" && segment.level !== levelFilter) return false;
        if (flaggedOnly && !isFlagged(segment)) return false;
        return true;
      }),
    [effectiveSegments, levelFilter, flaggedOnly],
  );

  const systemCounts = useMemo(() => {
    const counts: Record<string, number> = {};
    for (const segment of effectiveSegments) {
      counts[segment.system] = (counts[segment.system] ?? 0) + 1;
    }
    return counts;
  }, [effectiveSegments]);

  const counts = useMemo(() => (preview ? computeCounts(preview, effectiveSegments) : null), [preview, effectiveSegments]);
  const takeoffRows = useMemo(() => buildTakeoffRows(filteredSegments, stateById), [filteredSegments, stateById]);
  const selected = useMemo(
    () => effectiveSegments.find((segment) => segment.id === selectedId) ?? null,
    [effectiveSegments, selectedId],
  );

  const setSegmentState = (segment: PreviewSegment, state: SegmentState) => {
    setDecisions((current) => {
      const existing = current[segment.sourceId] ?? { state: segment.state };
      return { ...current, [segment.sourceId]: { ...existing, state } };
    });
  };

  const setSegmentSize = (segment: PreviewSegment, patch: SizePatch) => {
    setDecisions((current) => {
      const existing = current[segment.sourceId] ?? { state: segment.state };
      return { ...current, [segment.sourceId]: { ...existing, ...patch } };
    });
  };

  const overrideLayer = (layer: string, system: SystemKey | null) => {
    setLayerOverrides((current) => {
      const next = { ...current };
      if (system === null) delete next[layer];
      else next[layer] = system;
      return next;
    });
  };

  const toggleSystem = (system: string) => {
    setHiddenSystems((current) => {
      const next = new Set(current);
      if (next.has(system)) next.delete(system);
      else next.add(system);
      return next;
    });
  };

  const exportDecisions = () => {
    if (!preview) return;
    const entries = Object.entries(decisions)
      .filter(([sourceId]) => effectiveSegments.some((segment) => segment.sourceId === sourceId))
      .map(([sourceId, decision]) => ({
        sourceId,
        state: decision.state,
        widthMm: decision.widthMm ?? undefined,
        heightMm: decision.heightMm ?? undefined,
        diameterMm: decision.diameterMm ?? undefined,
      }));

    const file: DecisionsFile = {
      schemaVersion: 1,
      generatedUtc: new Date().toISOString(),
      previewId: `${preview.document?.title ?? "untitled"}|${preview.generatedUtc ?? ""}`,
      decisions: entries,
    };
    downloadText("preview-latest.decisions.json", JSON.stringify(file, null, 2), "application/json");
    setToast(`${entries.length} decision(s) exported - save next to preview-latest.json, then Build in Revit.`);
  };

  const exportCsv = () => {
    const header = ["System", "Size", "Runs", "Length (m)", "Duct area (m2)", "Flagged", "Approved"];
    const rows: (string | number)[][] = [
      ["FlowTrace review export"],
      ["Document", preview?.document?.title ?? ""],
      ["Generated", preview?.generatedUtc ?? ""],
      [],
      header,
      ...takeoffRows.map((row) => [
        row.system,
        row.sizeLabel,
        row.count,
        row.lengthM.toFixed(2),
        row.areaM2.toFixed(2),
        row.flagged,
        row.approved,
      ]),
    ];
    downloadText("flowtrace-takeoff.csv", toCsv(rows), "text/csv;charset=utf-8");
    setToast("Take-off CSV downloaded.");
  };

  const exportMapping = () => {
    if (!preview) return;
    const layers = (preview.layers ?? []).map((layer) => ({
      match: "exact",
      pattern: layer.name,
      system: layerOverrides[layer.name] ?? layer.system,
      size: "",
      enabled: true,
    }));
    downloadText(
      "flowtrace-layer-rules.json",
      JSON.stringify({ profileName: preview.settings?.profileName ?? "review-page", layers }, null, 2),
      "application/json",
    );
    setToast("Layer rules exported - paste into the 'layers' array of your FlowTrace config.");
  };

  const approveVisible = () => {
    setDecisions((current) => {
      const next = { ...current };
      for (const segment of filteredSegments) {
        if (segment.confidence < 0.5) continue;
        next[segment.sourceId] = { ...(next[segment.sourceId] ?? { state: segment.state }), state: "approved" };
      }
      return next;
    });
    setToast("Approved every visible run above 50% confidence.");
  };

  const levels = preview?.levels ?? [];
  const notes = preview?.notes ?? [];

  return (
    <div className="flex h-screen flex-col bg-[#060b16] text-slate-200">
      <header className="flex shrink-0 flex-wrap items-center gap-3 border-b border-slate-800 bg-slate-950/80 px-4 py-2">
        <div className="flex items-center gap-2.5">
          <div className="flex h-8 w-8 items-center justify-center rounded-md border border-sky-500/40 bg-sky-500/10 text-sky-300">
            <svg viewBox="0 0 24 24" className="h-4 w-4" fill="none" stroke="currentColor" strokeWidth="1.8">
              <path d="M3 17h6l3-10h6" strokeLinecap="round" strokeLinejoin="round" />
              <circle cx="3" cy="17" r="1.4" fill="currentColor" stroke="none" />
              <circle cx="21" cy="7" r="1.4" fill="currentColor" stroke="none" />
            </svg>
          </div>
          <div>
            <h1 className="text-[13.5px] font-semibold leading-tight text-slate-100">FlowTrace review</h1>
            <p className="text-[10.5px] leading-tight text-slate-500">
              CAD trace review · ducts and chilled water · nothing here writes to Revit
            </p>
          </div>
        </div>

        <div className="hidden min-w-0 flex-1 items-center gap-2 text-[11px] text-slate-500 md:flex">
          {preview ? (
            <>
              <span className="truncate text-slate-300">{preview.document?.title ?? "untitled"}</span>
              {preview.document?.number && <Badge tone="slate">{preview.document.number}</Badge>}
              <span className="truncate">· {formatDate(preview.generatedUtc)}</span>
              {sourceLabel && <span className="truncate text-slate-600">· {sourceLabel}</span>}
            </>
          ) : (
            <span>Load the preview.json written by the add-in, or explore the sample plan.</span>
          )}
        </div>

        <div className="ml-auto flex items-center gap-1.5">
          <input
            ref={fileInput}
            type="file"
            accept="application/json,.json"
            className="hidden"
            onChange={(event) => {
              const file = event.target.files?.[0];
              if (file) void loadFile(file);
              event.target.value = "";
            }}
          />
          <Button onClick={() => fileInput.current?.click()}>Load preview.json</Button>
          <Button
            variant="subtle"
            onClick={() => {
              applyPreview(buildSamplePreview(), "sample data");
              setToast("Loaded the synthetic sample plan.");
            }}
          >
            Sample
          </Button>
          <Button variant="ghost" onClick={() => setHelpOpen((open) => !open)} title="How this page fits the add-in">
            ?
          </Button>
        </div>
      </header>

      {helpOpen && (
        <div className="shrink-0 border-b border-slate-800 bg-slate-900/60 px-4 py-2 text-[11.5px] leading-relaxed text-slate-400">
          <strong className="text-slate-200">The loop:</strong> in Revit run <em>Scan &amp; Detect</em> (geometry + tags first;{" "}
          <em>Layer mapping</em> is optional fallback) → <em>Preview</em>. That writes{" "}
          <code className="rounded bg-slate-800 px-1 font-mono">FlowTrace/preview-latest.json</code> next to your .rvt — drop
          it here, review the runs, then export decisions and save the file as{" "}
          <code className="rounded bg-slate-800 px-1 font-mono">preview-latest.decisions.json</code> in the same folder.{" "}
          <em>Build</em> in Revit picks the decisions up before creating anything.
        </div>
      )}

      {!preview ? (
        <main className="flex min-h-0 flex-1 items-center justify-center p-6">
          <div className="w-full max-w-2xl">
            <div
              className={`rounded-xl border-2 border-dashed px-8 py-12 text-center transition ${
                dragging ? "border-sky-400 bg-sky-500/5" : "border-slate-700 bg-slate-900/40"
              }`}
            >
              <div className="mx-auto mb-3 flex h-12 w-12 items-center justify-center rounded-lg border border-slate-700 bg-slate-900 text-slate-400">
                <svg viewBox="0 0 24 24" className="h-6 w-6" fill="none" stroke="currentColor" strokeWidth="1.6">
                  <path d="M12 16V4m0 0L8 8m4-4 4 4" strokeLinecap="round" strokeLinejoin="round" />
                  <path d="M4 16v3a1 1 0 0 0 1 1h14a1 1 0 0 0 1-1v-3" strokeLinecap="round" />
                </svg>
              </div>
              <h2 className="text-sm font-semibold text-slate-100">Drop preview-latest.json here</h2>
              <p className="mx-auto mt-1 max-w-md text-[11.5px] leading-relaxed text-slate-500">
                The file is written next to your .rvt in the <span className="font-mono">FlowTrace</span> folder. Include the
                decisions file with the same name and Build will honour every approve / exclude / size override.
              </p>
              <div className="mt-4 flex items-center justify-center gap-2">
                <Button variant="primary" onClick={() => fileInput.current?.click()}>
                  Choose file
                </Button>
                <Button
                  onClick={() => {
                    applyPreview(buildSamplePreview(), "sample data");
                  }}
                >
                  Explore sample plan
                </Button>
              </div>
              {error && <p className="mt-4 text-[11.5px] text-rose-300">{error}</p>}
            </div>

            <div className="mt-4 grid grid-cols-3 gap-2">
              <Stat label="Ducts" value="paired edges" hint="or centre lines" />
              <Stat label="CHW" value="supply + return" hint="separate systems" />
              <Stat label="Build" value="native ducts" hint="only validated types" />
            </div>
          </div>
        </main>
      ) : (
        <main className="grid min-h-0 flex-1 grid-cols-1 gap-2.5 p-2.5 lg:grid-cols-[272px_minmax(0,1fr)_320px]">
          <Panel
            title="Mapping"
            subtitle={`${preview.layers?.length ?? 0} layers · ${counts?.unmappedLayers ?? 0} unmapped`}
            className="hidden min-h-0 lg:flex"
            bodyClassName="min-h-0"
          >
            <LayerPanel
              layers={preview.layers ?? []}
              overrides={layerOverrides}
              onOverride={overrideLayer}
              hiddenSystems={hiddenSystems}
              onToggleSystem={toggleSystem}
              systemCounts={systemCounts}
            />
          </Panel>

          <div className="flex min-h-0 flex-col gap-2.5">
            <div className="flex shrink-0 flex-wrap items-center gap-1.5 rounded-lg border border-slate-800 bg-slate-900/50 px-2 py-1.5">
              <select
                value={levelFilter}
                onChange={(event) => setLevelFilter(event.target.value)}
                className="h-7 rounded border border-slate-700 bg-slate-950 px-1.5 text-[11.5px] text-slate-200 focus:border-sky-500 focus:outline-none"
              >
                <option value="all">All levels</option>
                {levels.map((level) => (
                  <option key={level.name} value={level.name}>
                    {level.name}
                  </option>
                ))}
              </select>
              <Toggle active={flaggedOnly} onClick={() => setFlaggedOnly((value) => !value)}>
                Flagged only
              </Toggle>
              <Toggle active={showExclusions} onClick={() => setShowExclusions((value) => !value)}>
                Exclusions
              </Toggle>
              <span className="mx-1 h-4 w-px bg-slate-800" />
              <Button size="sm" variant="primary" onClick={approveVisible}>
                Approve visible
              </Button>
              <Button size="sm" variant="subtle" onClick={exportDecisions}>
                Export decisions
              </Button>
              <Button size="sm" variant="subtle" onClick={exportCsv}>
                Take-off CSV
              </Button>
              <Button size="sm" variant="subtle" onClick={exportMapping} className="hidden xl:inline-flex">
                Layer rules
              </Button>
              <div className="ml-auto flex items-center gap-1.5 pr-1 font-mono text-[10.5px] text-slate-500">
                <span className="text-slate-300">{filteredSegments.length}</span> shown / {effectiveSegments.length}
              </div>
            </div>

            <div className="min-h-0 flex-1">
              <PlanView
                bounds={preview.bounds}
                segments={filteredSegments}
                exclusions={preview.exclusions ?? []}
                hiddenSystems={hiddenSystems}
                selectedId={selectedId}
                onSelect={setSelectedId}
                showExclusions={showExclusions}
              />
            </div>

            <Panel
              className="h-[236px] shrink-0"
              title={
                <div className="flex items-center gap-3">
                  {(["takeoff", "exclusions", "notes"] as const).map((value) => (
                    <button
                      key={value}
                      type="button"
                      onClick={() => setTab(value)}
                      className={`text-[12px] font-semibold capitalize transition ${
                        tab === value ? "text-sky-300" : "text-slate-500 hover:text-slate-300"
                      }`}
                    >
                      {value}
                      {value === "exclusions" && <span className="ml-1 text-slate-600">{preview.exclusions?.length ?? 0}</span>}
                      {value === "notes" && <span className="ml-1 text-slate-600">{notes.length}</span>}
                    </button>
                  ))}
                </div>
              }
              subtitle={
                tab === "takeoff"
                  ? "grouped by system and size · duct area is perimeter × length"
                  : tab === "exclusions"
                    ? "what FlowTrace deliberately did not build"
                    : "what the trace found while running"
              }
              bodyClassName="min-h-0 overflow-hidden"
            >
              {tab === "takeoff" && <TakeoffTable rows={takeoffRows} />}
              {tab === "exclusions" && (
                <div className="h-full overflow-auto">
                  <table className="w-full border-collapse text-[11.5px]">
                    <thead className="sticky top-0 bg-slate-900/95 text-[10px] uppercase tracking-wider text-slate-500">
                      <tr>
                        <th className="border-b border-slate-800 px-2.5 py-1.5 text-left font-semibold">Layer</th>
                        <th className="border-b border-slate-800 px-2.5 py-1.5 text-left font-semibold">System</th>
                        <th className="border-b border-slate-800 px-2.5 py-1.5 text-left font-semibold">Reason</th>
                        <th className="border-b border-slate-800 px-2.5 py-1.5 text-right font-semibold">Length</th>
                      </tr>
                    </thead>
                    <tbody>
                      {(preview.exclusions ?? []).map((exclusion, index) => (
                        <tr key={`${exclusion.sourceId}-${index}`} className="hover:bg-slate-800/40">
                          <td className="border-b border-slate-800/60 px-2.5 py-1 font-mono text-slate-300">
                            {exclusion.layer}
                          </td>
                          <td className="border-b border-slate-800/60 px-2.5 py-1 text-slate-400">
                            {systemMeta(exclusion.system).label}
                          </td>
                          <td className="border-b border-slate-800/60 px-2.5 py-1 text-slate-300">{exclusion.reason}</td>
                          <td className="border-b border-slate-800/60 px-2.5 py-1 text-right font-mono text-slate-400">
                            {exclusion.lengthMm ? `${(exclusion.lengthMm / 1000).toFixed(2)} m` : "—"}
                          </td>
                        </tr>
                      ))}
                      {(preview.exclusions ?? []).length === 0 && (
                        <tr>
                          <td colSpan={4} className="px-3 py-6 text-center text-slate-500">
                            Nothing was excluded.
                          </td>
                        </tr>
                      )}
                    </tbody>
                  </table>
                </div>
              )}
              {tab === "notes" && (
                <ul className="h-full space-y-1.5 overflow-auto px-3 py-2 text-[11.5px] leading-relaxed text-slate-400">
                  {notes.map((note, index) => (
                    <li key={index} className="flex gap-2">
                      <span className="text-slate-600">·</span>
                      <span>{note}</span>
                    </li>
                  ))}
                  {notes.length === 0 && <li className="text-slate-500">No notes.</li>}
                </ul>
              )}
            </Panel>
          </div>

          <Panel className="hidden min-h-0 lg:flex" title="Run detail" bodyClassName="min-h-0">
            <Inspector
              segment={selected}
              state={selected ? (stateById[selected.sourceId] ?? selected.state) : "pending"}
              onState={(state) => {
                if (selected) setSegmentState(selected, state);
              }}
              onSize={(patch) => {
                if (selected) setSegmentSize(selected, patch);
              }}
              onClose={() => setSelectedId(null)}
            />
          </Panel>
        </main>
      )}

      <footer className="flex shrink-0 flex-wrap items-center gap-x-4 gap-y-1 border-t border-slate-800 bg-slate-950/80 px-4 py-1.5 text-[10.5px] text-slate-500">
        {counts && (
          <>
            <span>
              <span className="text-slate-300">{counts.segments}</span> runs
            </span>
            <span>
              <span className="text-slate-300">{counts.totalLengthM.toFixed(2)} m</span> linear
            </span>
            <span>
              <span className="text-slate-300">{counts.ductSurfaceAreaM2.toFixed(2)} m²</span> duct
            </span>
            <span className={counts.flagged > 0 ? "text-amber-300/90" : ""}>{counts.flagged} flagged</span>
            <span className="text-emerald-300/80">{counts.approved} approved</span>
            <span>{counts.excluded} excluded</span>
            {counts.unmappedLayers > 0 && <span className="text-amber-300/90">{counts.unmappedLayers} unmapped layers</span>}
            {(preview?.layers ?? []).some((layer) => layer.detected) && (
              <span
                className="text-amber-300/90"
                title="Layers resolved from geometry + tags or layer-name guessing. Tags override secondary layer rules."
              >
                {(preview?.layers ?? []).filter((layer) => layer.detected).length} detected
              </span>
            )}
          </>
        )}
        <span className="ml-auto flex items-center gap-2">
          {preview?.settings?.tagAnchored && preview ? (
            <Badge tone="sky">tags first — tagged runs only</Badge>
          ) : preview?.settings?.geometryFirst !== false && preview ? (
            <Badge tone="sky">geometry + tags</Badge>
          ) : null}
          {preview?.tags?.hasSource && (
            <span
              className="text-emerald-300/80"
              title={`${preview.tags.kind?.toUpperCase() ?? "tags"} · ${preview.tags.alignment || "auto"} · ${
                preview.tags.ambiguous ?? 0
              } ambiguous, ${preview.tags.conflicts ?? 0} conflict(s)${
                (preview.tags.untaggedPairsDropped ?? 0) + (preview.tags.untaggedLinesDropped ?? 0) > 0
                  ? `, ${preview.tags.untaggedPairsDropped ?? 0} untagged pair(s) & ${preview.tags.untaggedLinesDropped ?? 0} line(s) skipped`
                  : ""
              }${
                (preview.tags.concentricElbows ?? 0) + (preview.tags.ductReducers ?? 0) + (preview.tags.hvacBlocksMatched ?? 0) > 0
                  ? `, ${preview.tags.concentricElbows ?? 0} elbow(s), ${preview.tags.ductReducers ?? 0} reducer(s), ${preview.tags.hvacBlocksMatched ?? 0} HVAC block(s)`
                  : ""
              }${
                (preview.tags.doorLeavesRejected ?? 0) + (preview.tags.columnStubsFlagged ?? 0) > 0
                  ? `, ${preview.tags.doorLeavesRejected ?? 0} door leaf(s) & ${preview.tags.columnStubsFlagged ?? 0} column stub(s) filtered`
                  : ""
              }`}
            >
              tags {preview.tags.applied ?? 0}/{preview.tags.labelsWithSize ?? 0}
              {(preview.tags.matchedByLeaderArrow ?? 0) > 0 && ` · arrows ${preview.tags.matchedByLeaderArrow}`}
              {(preview.tags.concentricElbows ?? 0) > 0 && ` · elbows ${preview.tags.concentricElbows}`}
              {(preview.tags.hvacBlocksMatched ?? 0) > 0 && ` · blk ${preview.tags.hvacBlocksMatched}`}
              {(preview.tags.globalSwapsResolved ?? 0) > 0 && ` · swaps ${preview.tags.globalSwapsResolved}`}
              {(preview.tags.learnedMemoryHits ?? 0) > 0 && ` · mem ${preview.tags.learnedMemoryHits}`}
              {(preview.tags.styleCalibrationHits ?? 0) > 0 && ` · style ${preview.tags.styleCalibrationHits}`}
              {(preview.tags.systemsFromTag ?? 0) > 0 && ` · systems ${preview.tags.systemsFromTag}`}
              {(preview.tags.propagated ?? 0) > 0 && ` · prop ${preview.tags.propagated}`}
            </span>
          )}
          {preview?.settings?.mode && <Badge tone="slate">mode: {preview.settings.mode}</Badge>}
          <span>{TRACEABLE_SYSTEMS.length} systems</span>
          <span>schema v{preview?.schemaVersion ?? 5}</span>
        </span>
      </footer>

      {toast && (
        <div className="pointer-events-none fixed bottom-12 left-1/2 z-50 -translate-x-1/2 rounded-md border border-sky-500/40 bg-slate-900/95 px-3 py-1.5 text-[11.5px] text-sky-100 shadow-lg">
          {toast}
        </div>
      )}
      {error && preview && (
        <div className="fixed bottom-12 left-1/2 z-50 flex -translate-x-1/2 items-center gap-3 rounded-md border border-rose-500/40 bg-slate-900/95 px-3 py-1.5 text-[11.5px] text-rose-100 shadow-lg">
          {error}
          <button type="button" className="text-rose-300 hover:text-white" onClick={() => setError(null)}>
            dismiss
          </button>
        </div>
      )}
    </div>
  );
}

function Toggle({ active, onClick, children }: { active: boolean; onClick: () => void; children: React.ReactNode }) {
  return (
    <button
      type="button"
      onClick={onClick}
      className={`h-7 rounded border px-2 text-[11.5px] transition ${
        active
          ? "border-sky-500/50 bg-sky-500/15 text-sky-200"
          : "border-slate-700 bg-slate-900/60 text-slate-400 hover:bg-slate-800"
      }`}
    >
      {children}
    </button>
  );
}
