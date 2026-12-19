import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { cn } from "../lib/cn";
import { isFlagged, systemMeta, type PreviewBounds, type PreviewExclusion, type PreviewSegment } from "../types";

interface PlanViewProps {
  bounds: PreviewBounds;
  segments: PreviewSegment[];
  exclusions: PreviewExclusion[];
  hiddenSystems: Set<string>;
  selectedId: string | null;
  onSelect: (id: string | null) => void;
  showExclusions: boolean;
}

interface View {
  x: number;
  y: number;
  k: number;
}

const MIN_ZOOM = 0.4;
const MAX_ZOOM = 40;

function clamp(value: number, min: number, max: number) {
  return Math.min(max, Math.max(min, value));
}

export function PlanView({
  bounds,
  segments,
  exclusions,
  hiddenSystems,
  selectedId,
  onSelect,
  showExclusions,
}: PlanViewProps) {
  const svgRef = useRef<SVGSVGElement | null>(null);
  const [view, setView] = useState<View>({ x: 0, y: 0, k: 1 });
  const [hovered, setHovered] = useState<string | null>(null);
  const [dragging, setDragging] = useState<{ startX: number; startY: number; originX: number; originY: number } | null>(
    null,
  );

  // Screen-style geometry: CAD Y points up, SVG Y points down.
  const geometry = useMemo(
    () =>
      segments.map((segment) => ({
        segment,
        x1: segment.x1,
        y1: bounds.height - segment.y1,
        x2: segment.x2,
        y2: bounds.height - segment.y2,
      })),
    [segments, bounds.height],
  );

  const pad = Math.max(bounds.width, bounds.height) * 0.045;
  const vb = {
    x: -pad,
    y: -pad,
    width: bounds.width + pad * 2,
    height: bounds.height + pad * 2,
  };

  const fit = useCallback(() => setView({ x: 0, y: 0, k: 1 }), []);

  const toViewCoords = useCallback((clientX: number, clientY: number) => {
    const svg = svgRef.current;
    if (!svg) return { x: 0, y: 0 };
    const ctm = svg.getScreenCTM();
    if (!ctm) return { x: 0, y: 0 };
    const point = svg.createSVGPoint();
    point.x = clientX;
    point.y = clientY;
    const transformed = point.matrixTransform(ctm.inverse());
    return { x: transformed.x, y: transformed.y };
  }, []);

  const zoomAt = useCallback((factor: number, clientX?: number, clientY?: number) => {
    const svg = svgRef.current;
    setView((current) => {
      const nextK = clamp(current.k * factor, MIN_ZOOM, MAX_ZOOM);
      if (nextK === current.k) return current;
      let px = 0;
      let py = 0;
      if (svg && clientX !== undefined && clientY !== undefined) {
        const point = toViewCoords(clientX, clientY);
        px = point.x;
        py = point.y;
      } else {
        const box = svg?.viewBox.baseVal;
        px = box ? box.x + box.width / 2 : 0;
        py = box ? box.y + box.height / 2 : 0;
      }
      const ratio = nextK / current.k;
      return {
        k: nextK,
        x: px - (px - current.x) * ratio,
        y: py - (py - current.y) * ratio,
      };
    });
  }, [toViewCoords]);

  useEffect(() => {
    const svg = svgRef.current;
    if (!svg) return;
    const handler = (event: WheelEvent) => {
      event.preventDefault();
      zoomAt(event.deltaY < 0 ? 1.12 : 1 / 1.12, event.clientX, event.clientY);
    };
    svg.addEventListener("wheel", handler, { passive: false });
    return () => svg.removeEventListener("wheel", handler);
  }, [zoomAt]);

  const startDrag = (event: React.PointerEvent<SVGSVGElement>) => {
    if (event.button !== 0) return;
    const point = toViewCoords(event.clientX, event.clientY);
    setDragging({ startX: point.x, startY: point.y, originX: view.x, originY: view.y });
    (event.target as Element).setPointerCapture?.(event.pointerId);
  };

  const onPointerMove = (event: React.PointerEvent<SVGSVGElement>) => {
    if (!dragging) return;
    const point = toViewCoords(event.clientX, event.clientY);
    setView((current) => ({
      ...current,
      x: dragging.originX + (point.x - dragging.startX),
      y: dragging.originY + (point.y - dragging.startY),
    }));
  };

  const endDrag = () => setDragging(null);

  const visible = geometry.filter((item) => !hiddenSystems.has(item.segment.system));
  return (
    <div className="relative h-full w-full overflow-hidden rounded-lg border border-slate-800 bg-[#0a1020]">
      <svg
        ref={svgRef}
        className={cn("h-full w-full touch-none select-none", dragging ? "cursor-grabbing" : "cursor-grab")}
        viewBox={`${vb.x} ${vb.y} ${vb.width} ${vb.height}`}
        preserveAspectRatio="xMidYMid meet"
        onPointerDown={startDrag}
        onPointerMove={onPointerMove}
        onPointerUp={endDrag}
        onPointerLeave={() => {
          endDrag();
          setHovered(null);
        }}
      >
        <defs>
          <pattern id="grid-small" width="1000" height="1000" patternUnits="userSpaceOnUse">
            <path d="M 1000 0 L 0 0 0 1000" fill="none" stroke="#16233c" strokeWidth="6" />
          </pattern>
          <pattern id="grid-large" width="5000" height="5000" patternUnits="userSpaceOnUse">
            <rect width="5000" height="5000" fill="url(#grid-small)" />
            <path d="M 5000 0 L 0 0 0 5000" fill="none" stroke="#1d2f4f" strokeWidth="12" />
          </pattern>
          <filter id="glow" x="-30%" y="-30%" width="160%" height="160%">
            <feGaussianBlur stdDeviation="120" result="blur" />
            <feMerge>
              <feMergeNode in="blur" />
              <feMergeNode in="SourceGraphic" />
            </feMerge>
          </filter>
        </defs>

        <rect x={vb.x} y={vb.y} width={vb.width} height={vb.height} fill="#0a1020" />
        <rect x={vb.x} y={vb.y} width={vb.width} height={vb.height} fill="url(#grid-large)" />

        {/* floor plate */}
        <rect
          x={0}
          y={0}
          width={bounds.width}
          height={bounds.height}
          fill="#0d1526"
          stroke="#22314d"
          strokeWidth={14}
          onClick={() => onSelect(null)}
        />

        <g transform={`translate(${view.x} ${view.y}) scale(${view.k})`}>
          {visible.map(({ segment, x1, y1, x2, y2 }) => {
            const meta = systemMeta(segment.system);
            const flagged = isFlagged(segment);
            const isSelected = segment.id === selectedId;
            const isHovered = segment.id === hovered;
            const strokeWidth = meta.isDuct ? 4.2 : 3.2;
            return (
              <g key={segment.id}>
                <line
                  x1={x1}
                  y1={y1}
                  x2={x2}
                  y2={y2}
                  stroke={meta.color}
                  strokeWidth={strokeWidth}
                  strokeLinecap="round"
                  strokeDasharray={flagged ? "9 6" : undefined}
                  opacity={segment.state === "excluded" ? 0.28 : isSelected || isHovered ? 1 : 0.86}
                  onPointerEnter={() => setHovered(segment.id)}
                  onPointerLeave={() => setHovered(null)}
                  onClick={(event) => {
                    event.stopPropagation();
                    onSelect(segment.id);
                  }}
                  style={{ cursor: "pointer" }}
                />
                {isSelected && (
                  <line
                    x1={x1}
                    y1={y1}
                    x2={x2}
                    y2={y2}
                    stroke="#e2e8f0"
                    strokeWidth={strokeWidth + 4}
                    strokeLinecap="round"
                    opacity={0.55}
                    pointerEvents="none"
                  />
                )}
                {(isHovered || isSelected) && (
                  <g pointerEvents="none">
                    <circle cx={x1} cy={y1} r={26} fill={meta.color} opacity={0.9} />
                    <circle cx={x2} cy={y2} r={26} fill={meta.color} opacity={0.9} />
                  </g>
                )}
              </g>
            );
          })}

          {showExclusions &&
            exclusions
              .filter((exclusion) => !hiddenSystems.has(exclusion.system))
              .map((exclusion, index) => {
                const cx = (exclusion.x1 + exclusion.x2) / 2;
                const cy = bounds.height - (exclusion.y1 + exclusion.y2) / 2;
                return (
                  <g key={`${exclusion.sourceId}-${index}`} opacity={0.55} pointerEvents="none">
                    <circle cx={cx} cy={cy} r={48} fill="#0f172a" stroke="#64748b" strokeWidth={10} />
                    <path
                      d={`M ${cx - 22} ${cy - 22} L ${cx + 22} ${cy + 22} M ${cx + 22} ${cy - 22} L ${cx - 22} ${cy + 22}`}
                      stroke="#94a3b8"
                      strokeWidth={10}
                      strokeLinecap="round"
                    />
                  </g>
                );
              })}

        </g>

        {/* scale bar, always 5 m wide in model units */}
        <g transform="translate(120, 0)" pointerEvents="none">
          <rect x={0} y={bounds.height - 360} width={5000} height={24} fill="#334155" />
          <text x={2500} y={bounds.height - 440} textAnchor="middle" fill="#94a3b8" fontSize={260}>
            5 m
          </text>
        </g>
      </svg>

      <div className="pointer-events-none absolute inset-x-0 top-0 flex items-start justify-between p-2">
        <div className="pointer-events-auto flex items-center gap-1 rounded-md border border-slate-800 bg-slate-950/80 px-1.5 py-1 backdrop-blur">
          <button
            type="button"
            className="h-6 w-6 rounded text-slate-300 hover:bg-slate-800"
            onClick={() => zoomAt(1.3)}
            title="Zoom in"
          >
            +
          </button>
          <button
            type="button"
            className="h-6 w-6 rounded text-slate-300 hover:bg-slate-800"
            onClick={() => zoomAt(1 / 1.3)}
            title="Zoom out"
          >
            −
          </button>
          <button
            type="button"
            className="h-6 rounded px-1.5 text-[11px] text-slate-300 hover:bg-slate-800"
            onClick={fit}
            title="Fit to extents"
          >
            Fit
          </button>
          <span className="ml-1 font-mono text-[10px] text-slate-500">{Math.round(view.k * 100)}%</span>
        </div>

        {hovered && (
          <div className="rounded-md border border-slate-700 bg-slate-950/90 px-2 py-1 font-mono text-[10.5px] text-slate-300 backdrop-blur">
            {(() => {
              const item = geometry.find((entry) => entry.segment.id === hovered);
              if (!item) return null;
              return `${item.segment.id} · ${item.segment.sizeLabel} · ${(item.segment.lengthMm / 1000).toFixed(2)} m`;
            })()}
          </div>
        )}
      </div>

      <div className="pointer-events-none absolute bottom-2 left-2 rounded border border-slate-800 bg-slate-950/70 px-2 py-1 font-mono text-[10px] text-slate-500">
        {Math.round(bounds.width)} × {Math.round(bounds.height)} mm · scroll to zoom, drag to pan
      </div>
    </div>
  );
}
