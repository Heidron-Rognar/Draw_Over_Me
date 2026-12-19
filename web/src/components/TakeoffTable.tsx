import { useMemo } from "react";
import { ductAreaM2, isFlagged, systemMeta, type PreviewSegment, type SegmentState } from "../types";

export interface TakeoffRow {
  key: string;
  system: string;
  sizeLabel: string;
  count: number;
  lengthM: number;
  areaM2: number;
  flagged: number;
  approved: number;
  excluded: number;
}

export function buildTakeoffRows(
  segments: PreviewSegment[],
  states: Record<string, SegmentState>,
): TakeoffRow[] {
  const rows = new Map<string, TakeoffRow>();
  for (const segment of segments) {
    const meta = systemMeta(segment.system);
    const key = `${segment.system}|${segment.sizeLabel}`;
    let row = rows.get(key);
    if (!row) {
      row = {
        key,
        system: meta.label,
        sizeLabel: segment.sizeLabel,
        count: 0,
        lengthM: 0,
        areaM2: 0,
        flagged: 0,
        approved: 0,
        excluded: 0,
      };
      rows.set(key, row);
    }
    row.count += 1;
    row.lengthM += segment.lengthMm / 1000;
    row.areaM2 += ductAreaM2(segment);
    if (isFlagged(segment)) row.flagged += 1;
    const state = states[segment.sourceId] ?? segment.state;
    if (state === "approved") row.approved += 1;
    if (state === "excluded") row.excluded += 1;
  }
  return [...rows.values()].sort((a, b) => a.system.localeCompare(b.system) || a.sizeLabel.localeCompare(b.sizeLabel));
}

export function TakeoffTable({ rows }: { rows: TakeoffRow[] }) {
  const totals = useMemo(
    () =>
      rows.reduce(
        (accumulator, row) => ({
          count: accumulator.count + row.count,
          lengthM: accumulator.lengthM + row.lengthM,
          areaM2: accumulator.areaM2 + row.areaM2,
          flagged: accumulator.flagged + row.flagged,
          approved: accumulator.approved + row.approved,
          excluded: accumulator.excluded + row.excluded,
        }),
        { count: 0, lengthM: 0, areaM2: 0, flagged: 0, approved: 0, excluded: 0 },
      ),
    [rows],
  );

  return (
    <div className="h-full overflow-auto">
      <table className="w-full border-collapse text-[11.5px]">
        <thead className="sticky top-0 z-10 bg-slate-900/95 text-[10px] uppercase tracking-wider text-slate-500 backdrop-blur">
          <tr>
            <th className="border-b border-slate-800 px-2.5 py-1.5 text-left font-semibold">System</th>
            <th className="border-b border-slate-800 px-2.5 py-1.5 text-left font-semibold">Size</th>
            <th className="border-b border-slate-800 px-2.5 py-1.5 text-right font-semibold">Runs</th>
            <th className="border-b border-slate-800 px-2.5 py-1.5 text-right font-semibold">Length</th>
            <th className="border-b border-slate-800 px-2.5 py-1.5 text-right font-semibold">Duct area</th>
            <th className="border-b border-slate-800 px-2.5 py-1.5 text-right font-semibold">Flags</th>
            <th className="border-b border-slate-800 px-2.5 py-1.5 text-right font-semibold">Approved</th>
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => (
            <tr key={row.key} className="hover:bg-slate-800/40">
              <td className="border-b border-slate-800/60 px-2.5 py-1 text-slate-200">{row.system}</td>
              <td className="border-b border-slate-800/60 px-2.5 py-1 font-mono text-slate-300">{row.sizeLabel}</td>
              <td className="border-b border-slate-800/60 px-2.5 py-1 text-right font-mono text-slate-300">
                {row.count}
              </td>
              <td className="border-b border-slate-800/60 px-2.5 py-1 text-right font-mono text-slate-100">
                {row.lengthM.toFixed(2)} m
              </td>
              <td className="border-b border-slate-800/60 px-2.5 py-1 text-right font-mono text-slate-400">
                {row.areaM2 > 0 ? `${row.areaM2.toFixed(2)} m²` : "—"}
              </td>
              <td className="border-b border-slate-800/60 px-2.5 py-1 text-right font-mono text-amber-300/80">
                {row.flagged || "—"}
              </td>
              <td className="border-b border-slate-800/60 px-2.5 py-1 text-right font-mono text-emerald-300/80">
                {row.approved || "—"}
              </td>
            </tr>
          ))}
          {rows.length === 0 && (
            <tr>
              <td colSpan={7} className="px-3 py-6 text-center text-slate-500">
                Nothing to measure yet.
              </td>
            </tr>
          )}
        </tbody>
        <tfoot className="sticky bottom-0 bg-slate-900/95 backdrop-blur">
          <tr className="text-[11.5px] font-semibold">
            <td className="border-t border-slate-700 px-2.5 py-1.5 text-slate-300" colSpan={2}>
              Total
            </td>
            <td className="border-t border-slate-700 px-2.5 py-1.5 text-right font-mono text-slate-100">
              {totals.count}
            </td>
            <td className="border-t border-slate-700 px-2.5 py-1.5 text-right font-mono text-slate-100">
              {totals.lengthM.toFixed(2)} m
            </td>
            <td className="border-t border-slate-700 px-2.5 py-1.5 text-right font-mono text-slate-100">
              {totals.areaM2.toFixed(2)} m²
            </td>
            <td className="border-t border-slate-700 px-2.5 py-1.5 text-right font-mono text-amber-300/80">
              {totals.flagged || "—"}
            </td>
            <td className="border-t border-slate-700 px-2.5 py-1.5 text-right font-mono text-emerald-300/80">
              {totals.approved || "—"}
            </td>
          </tr>
        </tfoot>
      </table>
    </div>
  );
}
