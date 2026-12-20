import { cn } from "../lib/cn";
import { SYSTEM_META, TRACEABLE_SYSTEMS, systemMeta, type PreviewLayerSummary, type SystemKey } from "../types";
import { Badge } from "./ui";

interface LayerPanelProps {
  layers: PreviewLayerSummary[];
  overrides: Record<string, SystemKey>;
  onOverride: (layer: string, system: SystemKey | null) => void;
  hiddenSystems: Set<string>;
  onToggleSystem: (system: string) => void;
  systemCounts: Record<string, number>;
}

const SYSTEM_OPTIONS: SystemKey[] = [...TRACEABLE_SYSTEMS, "ignore", "unknown"];

export function LayerPanel({
  layers,
  overrides,
  onOverride,
  hiddenSystems,
  onToggleSystem,
  systemCounts,
}: LayerPanelProps) {
  return (
    <div className="flex h-full min-h-0 flex-col">
      <div className="shrink-0 space-y-1 border-b border-slate-800 px-2 py-2">
        <div className="px-1 text-[10px] font-semibold uppercase tracking-wider text-slate-500">Systems</div>
        <div className="grid grid-cols-1 gap-0.5">
          {TRACEABLE_SYSTEMS.map((key) => {
            const meta = SYSTEM_META[key];
            const hidden = hiddenSystems.has(key);
            return (
              <button
                key={key}
                type="button"
                onClick={() => onToggleSystem(key)}
                className={cn(
                  "flex items-center gap-2 rounded px-1.5 py-1 text-left text-[11.5px] transition",
                  hidden ? "text-slate-600 hover:bg-slate-800/40" : "text-slate-200 hover:bg-slate-800/60",
                )}
                title={hidden ? "Show" : "Hide"}
              >
                <span
                  className="h-2.5 w-2.5 shrink-0 rounded-sm border"
                  style={{
                    background: hidden ? "transparent" : meta.color,
                    borderColor: meta.color,
                    opacity: hidden ? 0.5 : 1,
                  }}
                />
                <span className="flex-1 truncate">{meta.label}</span>
                <span className="font-mono text-[10px] text-slate-500">{systemCounts[key] ?? 0}</span>
              </button>
            );
          })}
        </div>
      </div>

      <div className="min-h-0 flex-1 overflow-y-auto">
        <div className="sticky top-0 z-10 flex items-center justify-between border-b border-slate-800 bg-slate-900/95 px-3 py-1.5 backdrop-blur">
          <span className="text-[10px] font-semibold uppercase tracking-wider text-slate-500">CAD layers (optional)</span>
          <span className="text-[10px] text-slate-500">{layers.length}</span>
        </div>
        <ul className="divide-y divide-slate-800/70">
          {layers.map((layer) => {
            const current = overrides[layer.name] ?? (layer.system as SystemKey);
            const meta = systemMeta(current);
            const isUnknown = current === "unknown";
            return (
              <li key={layer.name} className="px-2 py-1.5">
                <div className="flex items-center gap-1.5">
                  <span className="h-2 w-2 shrink-0 rounded-full" style={{ background: meta.color }} />
                  <span className="min-w-0 flex-1 truncate font-mono text-[11px] text-slate-200" title={layer.name}>
                    {layer.name}
                  </span>
                  <span className="font-mono text-[10px] text-slate-500">{layer.segments}</span>
                </div>
                <div className="mt-1 flex items-center gap-1.5">
                  <select
                    value={current}
                    onChange={(event) => {
                      const value = event.target.value as SystemKey;
                      onOverride(layer.name, value === (layer.system as SystemKey) ? null : value);
                    }}
                    className={cn(
                      "h-6 flex-1 rounded border bg-slate-950 px-1 text-[11px] text-slate-200 focus:outline-none",
                      isUnknown ? "border-amber-500/60" : "border-slate-700 focus:border-sky-500",
                    )}
                  >
                    {SYSTEM_OPTIONS.map((option) => (
                      <option key={option} value={option}>
                        {systemMeta(option).label}
                      </option>
                    ))}
                  </select>
                  {overrides[layer.name] && <Badge tone="sky">edited</Badge>}
                </div>
                {layer.matchedBy && (
                  <div className="mt-0.5 flex items-center gap-1.5 text-[10px] text-slate-600">
                    <span className="truncate" title={layer.matchedBy}>
                      {layer.detected || layer.matchedBy.startsWith("guess") ? "detected:" : "rule:"} {layer.matchedBy}
                    </span>
                    {layer.detected && <Badge tone="amber">guessed</Badge>}
                  </div>
                )}
              </li>
            );
          })}
        </ul>
      </div>
    </div>
  );
}
