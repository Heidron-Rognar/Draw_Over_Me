import { Badge, Button } from "./ui";
import { mm } from "../lib/format";
import { sizeSourceMeta, systemMeta, systemSourceMeta, type PreviewSegment, type SegmentState } from "../types";

export interface SizePatch {
  widthMm?: number | null;
  heightMm?: number | null;
  diameterMm?: number | null;
}

interface InspectorProps {
  segment: PreviewSegment | null;
  state: SegmentState;
  onState: (state: SegmentState) => void;
  onSize: (patch: SizePatch) => void;
  onClose: () => void;
}

export function Inspector({ segment, state, onState, onSize, onClose }: InspectorProps) {
  if (!segment) {
    return (
      <div className="flex h-full flex-col items-center justify-center gap-2 px-6 text-center">
        <div className="text-2xl">⌖</div>
        <p className="text-xs text-slate-400">Select a run on the plan to review it.</p>
        <p className="max-w-[220px] text-[11px] leading-relaxed text-slate-500">
          Dashed runs are flagged: no mating edge, unknown size, low confidence or a size conflict.
          Sizes come from the drawing's tags first, then layer rules.
        </p>
      </div>
    );
  }

  const meta = systemMeta(segment.system);
  const source = sizeSourceMeta(segment.sizeSource);
  const systemSource = systemSourceMeta(segment.systemSource);
  const systemGuessed = segment.systemSource === "guess" || segment.systemSource === "tag";
  const confidence = Math.round(segment.confidence * 100);

  return (
    <div className="flex h-full flex-col">
      <div className="flex items-start justify-between gap-2 border-b border-slate-800 px-3 py-2">
        <div className="min-w-0">
          <div className="flex items-center gap-2">
            <span className="font-mono text-sm text-slate-100">{segment.id}</span>
            <Badge tone={state === "approved" ? "emerald" : state === "excluded" ? "rose" : "slate"}>
              {state}
            </Badge>
          </div>
          <div className="mt-1 flex items-center gap-1.5 text-[11px] text-slate-400">
            <span className="inline-block h-2 w-2 rounded-full" style={{ background: meta.color }} />
            {meta.label}
            {systemGuessed && (
              <span title={systemSource.hint}>
                <Badge tone={systemSource.tone}>{systemSource.label}</Badge>
              </span>
            )}
          </div>
        </div>
        <Button variant="ghost" size="sm" onClick={onClose} title="Close">
          ✕
        </Button>
      </div>

      <div className="min-h-0 flex-1 space-y-3 overflow-y-auto px-3 py-3">
        <dl className="grid grid-cols-2 gap-x-3 gap-y-2 text-[11.5px]">
          <Field label="Size" value={segment.sizeLabel} mono />
          <div>
            <dt className="text-[10px] uppercase tracking-wider text-slate-500">Size from</dt>
            <dd className="mt-0.5" title={source.hint}>
              <Badge tone={source.tone}>{source.label}</Badge>
            </dd>
          </div>
          <Field label="Length" value={`${(segment.lengthMm / 1000).toFixed(2)} m`} mono />
          <Field label="Level" value={segment.level || "—"} />
          <Field label="Elevation" value={mm(segment.zMm)} mono />
          <Field label="Layer" value={segment.layer} mono />
          <div>
            <dt className="text-[10px] uppercase tracking-wider text-slate-500">System from</dt>
            <dd className="mt-0.5" title={systemSource.hint}>
              <Badge tone={systemSource.tone}>{systemSource.label}</Badge>
            </dd>
          </div>
          <Field label="Shape" value={segment.shape || "—"} />
        </dl>

        <div>
          <div className="mb-1 flex items-center justify-between text-[10px] uppercase tracking-wider text-slate-500">
            <span>Confidence</span>
            <span className="font-mono text-slate-400">{confidence}%</span>
          </div>
          <div className="h-1.5 overflow-hidden rounded-full bg-slate-800">
            <div
              className="h-full rounded-full"
              style={{
                width: `${confidence}%`,
                background: confidence >= 70 ? "#34d399" : confidence >= 50 ? "#fbbf24" : "#fb7185",
              }}
            />
          </div>
        </div>

        {typeof segment.hvacScore === "number" && segment.hvacScore >= 0 && (
          <div className="rounded-md border border-slate-800 bg-slate-900/60 p-2">
            <div className="mb-1 flex items-center justify-between text-[10px] uppercase tracking-wider text-slate-500">
              <span>HVAC score</span>
              <span className="font-mono text-slate-300">{segment.hvacScore}/100</span>
            </div>
            <div className="h-1.5 overflow-hidden rounded-full bg-slate-800">
              <div
                className="h-full rounded-full"
                style={{
                  width: `${Math.min(100, Math.max(0, segment.hvacScore))}%`,
                  background: segment.hvacScore >= 70 ? "#38bdf8" : segment.hvacScore >= 45 ? "#fbbf24" : "#fb7185",
                }}
              />
            </div>
            {segment.hvacReason && (
              <p className="mt-1.5 text-[10.5px] leading-snug text-slate-400">{segment.hvacReason}</p>
            )}
          </div>
        )}

        {segment.flags.length > 0 && (
          <div className="rounded-md border border-amber-500/30 bg-amber-500/5 p-2">
            <div className="mb-1 text-[10px] font-semibold uppercase tracking-wider text-amber-300/90">Flags</div>
            <ul className="space-y-0.5 text-[11px] text-amber-100/90">
              {segment.flags.map((flag) => (
                <li key={flag}>· {flag}</li>
              ))}
            </ul>
          </div>
        )}

        <div className="rounded-md border border-slate-800 bg-slate-900/60 p-2">
          <div className="mb-1.5 text-[10px] font-semibold uppercase tracking-wider text-slate-500">
            Size override
          </div>
          <div className="grid grid-cols-3 gap-1.5">
            <SizeInput label="W" value={segment.widthMm ?? null} onChange={(value) => onSize({ widthMm: value })} />
            <SizeInput label="H" value={segment.heightMm ?? null} onChange={(value) => onSize({ heightMm: value })} />
            <SizeInput
              label="⌀"
              value={segment.diameterMm ?? null}
              onChange={(value) => onSize({ diameterMm: value })}
            />
          </div>
          <p className="mt-1.5 text-[10px] leading-snug text-slate-500">
            Overrides are exported with the decisions file and applied by the add-in before Build.
          </p>
        </div>

        <dl className="space-y-1 text-[10.5px]">
          <div className="flex items-baseline justify-between gap-2">
            <dt className="text-slate-500">Source id</dt>
            <dd className="truncate font-mono text-slate-300">{segment.sourceId}</dd>
          </div>
          <div className="flex items-baseline justify-between gap-2">
            <dt className="text-slate-500">Revit element</dt>
            <dd className="font-mono text-slate-300">{segment.elementId || "not built yet"}</dd>
          </div>
          {segment.sizeText && (
            <div className="flex items-baseline justify-between gap-2">
              <dt className="text-slate-500">Size text</dt>
              <dd className="truncate font-mono text-slate-400">{segment.sizeText}</dd>
            </div>
          )}
        </dl>
      </div>

      <div className="grid shrink-0 grid-cols-2 gap-1.5 border-t border-slate-800 p-2">
        <Button variant="primary" size="sm" onClick={() => onState("approved")}>
          Approve
        </Button>
        <Button variant="danger" size="sm" onClick={() => onState("excluded")}>
          Exclude
        </Button>
        <Button variant="subtle" size="sm" className="col-span-2" onClick={() => onState("pending")}>
          Reset to pending
        </Button>
      </div>
    </div>
  );
}

function Field({ label, value, mono, wide }: { label: string; value: string; mono?: boolean; wide?: boolean }) {
  return (
    <div className={wide ? "col-span-2" : undefined}>
      <dt className="text-[10px] uppercase tracking-wider text-slate-500">{label}</dt>
      <dd className={`truncate text-slate-200 ${mono ? "font-mono text-[11px]" : ""}`} title={value}>
        {value}
      </dd>
    </div>
  );
}

function SizeInput({
  label,
  value,
  onChange,
}: {
  label: string;
  value: number | null;
  onChange: (value: number | null) => void;
}) {
  return (
    <label className="block">
      <span className="mb-0.5 block text-[10px] text-slate-500">{label}</span>
      <input
        type="number"
        inputMode="numeric"
        value={value ?? ""}
        placeholder="—"
        onChange={(event) => {
          const raw = event.target.value;
          onChange(raw === "" ? null : Number(raw));
        }}
        className="h-7 w-full rounded border border-slate-700 bg-slate-950 px-1.5 font-mono text-[11px] text-slate-100 focus:border-sky-500 focus:outline-none"
      />
    </label>
  );
}
