/**
 * Mirrors the JSON that the Revit add-in writes to `FlowTrace/preview-latest.json`
 * (see addin/FlowTrace.Revit/Core/Model/PreviewModel.cs). Keep the two in sync.
 */

export type SystemKey =
  | "duct-supply"
  | "duct-return"
  | "duct-exhaust"
  | "chw-supply"
  | "chw-return"
  | "ignore"
  | "unknown";

export type SegmentState = "pending" | "approved" | "excluded";

export interface PreviewDocument {
  title?: string;
  number?: string;
  path?: string;
  revitVersion?: string;
  projectName?: string;
  viewName?: string;
}

export interface PreviewBounds {
  minX: number;
  minY: number;
  maxX: number;
  maxY: number;
  width: number;
  height: number;
  originX: number;
  originY: number;
}

export interface PreviewLevel {
  name: string;
  elevationMm: number;
  elementId?: number;
}

export interface PreviewSystemSummary {
  key: string;
  name: string;
  color: string;
  count: number;
  flagged: number;
  lengthM: number;
  surfaceAreaM2: number;
  elevationMm?: string;
  typeName?: string;
  systemTypeName?: string;
}

export interface PreviewLayerSummary {
  name: string;
  curves: number;
  segments: number;
  system: string;
  matchedBy?: string;
  confidence?: number;
  ignored?: boolean;
  /** True when the system came from a name guess or a tag naming a system, not a layer rule. */
  detected?: boolean;
}

export interface PreviewSegment {
  id: string;
  sourceId: string;
  layer: string;
  system: string;
  level: string;
  x1: number;
  y1: number;
  x2: number;
  y2: number;
  zMm: number;
  lengthMm: number;
  sizeLabel: string;
  widthMm?: number | null;
  heightMm?: number | null;
  diameterMm?: number | null;
  shape?: string;
  sizeText?: string;
  /** tag | rule | layer | geometry | default | review | none */
  sizeSource?: string;
  /** rule | guess | tag | none - where the system came from (schema v4). */
  systemSource?: string;
  confidence: number;
  /** Explainable 0..100 HVAC likelihood score (-1 when not computed). */
  hvacScore?: number;
  /** Human-readable breakdown behind hvacScore. */
  hvacReason?: string;
  /** Active engineering feature keys used for local self-learning. */
  hvacFeatures?: string[];
  /** Nearby CAD INSERT block names for learning custom firm blocks. */
  nearbyBlocks?: string[];
  flags: string[];
  state: SegmentState;
  elementId?: string | null;
  elementUniqueId?: string | null;
}

export interface PreviewExclusion {
  sourceId: string;
  layer: string;
  system: string;
  reason: string;
  lengthMm: number;
  x1: number;
  y1: number;
  x2: number;
  y2: number;
}

export interface PreviewSettings {
  mode?: string;
  minPairWidthMm?: number;
  maxPairWidthMm?: number;
  snapToleranceMm?: number;
  minSegmentLengthMm?: number;
  lowConfidenceThreshold?: number;
  unknownSizePolicy?: string;
  configPath?: string;
  profileName?: string;
  sizeTagsEnabled?: boolean;
  tagSource?: string;
  tagAlignment?: string;
  systemDetectionEnabled?: boolean;
  /** True when geometry + tags ran first and layer rules were secondary (schema v5). */
  geometryFirst?: boolean;
  /** True when tags seeded the runs and only tagged geometry was drawn over (schema v6). */
  tagAnchored?: boolean;
}

/** How the drawing's size tags were read and placed (schema v3–v5). */
export interface PreviewTagInfo {
  sourceFile: string;
  kind?: string;
  units?: string;
  alignment?: string;
  labelsRead?: number;
  labelsWithSize?: number;
  applied?: number;
  ambiguous?: number;
  unmatched?: number;
  conflicts?: number;
  matchRate?: number;
  /** Runs whose system was read from a tag's text ("SAD 450 x 200", "CHWP 400 dia", "DN150 CHWS"). */
  systemsFromTag?: number;
  /** Connected untagged runs that inherited system and size from a tagged neighbor. */
  propagated?: number;
  /** CHW/CHWP tags with no supply/return marker that defaulted to CHW - Supply. */
  chwSideAssumedCount?: number;
  /** Geometry-first mode: untagged paired background runs dropped (e.g. walls). */
  untaggedPairsDropped?: number;
  /** Geometry-first mode: untagged single-line background runs dropped (e.g. grids/walls). */
  untaggedLinesDropped?: number;
  /** Runs pinned directly by MLEADER, classic LEADER, or polyline-leader arrowhead tips. */
  matchedByLeaderArrow?: number;
  /** Segments enriched with DWG linetype/color semantics via DwgCompanionEngine. */
  semanticsEnriched?: number;
  /** Concentric duct elbow arc pairs detected from the CAD file. */
  concentricElbows?: number;
  /** Tapered duct reducer fittings detected between collinear paired ducts. */
  ductReducers?: number;
  /** Runs anchored by classified HVAC INSERT blocks. */
  hvacBlocksMatched?: number;
  /** Door-swing leaf lines filtered out using unpaired arcs. */
  doorLeavesRejected?: number;
  /** Isolated square paired-edge stubs flagged as suspected structural columns. */
  columnStubsFlagged?: number;
  /** Crowded-corridor tag conflicts resolved via global Hungarian assignment. */
  globalSwapsResolved?: number;
  /** Runs adjusted using the local self-learning memory (learning.json). */
  learnedMemoryHits?: number;
  /** Runs boosted by two-pass in-drawing style calibration. */
  styleCalibrationHits?: number;
  /** Candidate runs left out because their tag did not name a system. */
  droppedCandidates?: number;
  /** Tag-anchored mode: runs were seeded from drawing tags; untagged lines were not drawn. */
  tagAnchored?: boolean;
  /** Tag-anchored mode: runs drawn over directly from their tags, before propagation. */
  anchoredSeeds?: number;
  /** Layers whose system was detected without a rule. */
  detectedLayers?: PreviewLayerSummary[];
  notes?: string[];
  hasSource?: boolean;
}

export interface PreviewCadFile {
  name: string;
  isLinked?: boolean;
  levelName?: string;
  scaleFactor?: number;
  curveCount?: number;
}

export interface PreviewCounts {
  segments: number;
  excluded: number;
  flagged: number;
  unmappedLayers: number;
  layers: number;
  totalLengthM: number;
  ductSurfaceAreaM2: number;
  approved: number;
}

export interface PreviewModel {
  schemaVersion: number;
  generator?: string;
  generatedUtc?: string;
  units?: string;
  document?: PreviewDocument;
  bounds: PreviewBounds;
  levels?: PreviewLevel[];
  systems?: PreviewSystemSummary[];
  layers?: PreviewLayerSummary[];
  counts?: PreviewCounts;
  segments: PreviewSegment[];
  exclusions?: PreviewExclusion[];
  settings?: PreviewSettings;
  tags?: PreviewTagInfo;
  notes?: string[];
  cadFiles?: PreviewCadFile[];
}

/** Matches DecisionsFile in the add-in: drop this next to the preview JSON to drive Build. */
export interface DecisionsFile {
  schemaVersion: number;
  generatedUtc: string;
  previewId: string;
  decisions: DecisionEntry[];
}

export interface DecisionEntry {
  sourceId: string;
  state: SegmentState;
  system?: string;
  widthMm?: number;
  heightMm?: number;
  diameterMm?: number;
  level?: string;
  note?: string;
}

export interface SystemMeta {
  label: string;
  short: string;
  color: string;
  isDuct: boolean;
}

export const SYSTEM_META: Record<string, SystemMeta> = {
  "duct-supply": { label: "Duct — supply", short: "SUP", color: "#38bdf8", isDuct: true },
  "duct-return": { label: "Duct — return", short: "RET", color: "#6366f1", isDuct: true },
  "duct-exhaust": { label: "Duct — exhaust", short: "EXH", color: "#a855f7", isDuct: true },
  "chw-supply": { label: "CHW — supply", short: "CHWS", color: "#f97316", isDuct: false },
  "chw-return": { label: "CHW — return", short: "CHWR", color: "#ef4444", isDuct: false },
  ignore: { label: "Ignored", short: "—", color: "#475569", isDuct: false },
  unknown: { label: "Unmapped", short: "?", color: "#94a3b8", isDuct: false },
};

export const TRACEABLE_SYSTEMS: SystemKey[] = [
  "duct-supply",
  "duct-return",
  "duct-exhaust",
  "chw-supply",
  "chw-return",
];

export function systemMeta(key: string): SystemMeta {
  return SYSTEM_META[key] ?? SYSTEM_META.unknown;
}

export interface SystemSourceMeta {
  label: string;
  tone: "slate" | "amber" | "rose" | "emerald" | "sky" | "violet";
  hint: string;
}

/** Where a run's system came from (schema v4–v5). Missing = a secondary layer rule. */
export function systemSourceMeta(source?: string): SystemSourceMeta {
  switch (source) {
    case "guess":
      return { label: "name guess", tone: "amber", hint: "Guessed from the layer name - flagged, not a rule" };
    case "tag":
      return { label: "tag text", tone: "emerald", hint: "Read from a drawing tag (e.g. SAD 450 x 200, CHWP 400 dia / Ø400)" };
    case "rule":
      return { label: "layer rule", tone: "slate", hint: "Matched an optional layer rule in the config" };
    default:
      return { label: "not set", tone: "slate", hint: "No system - the run is not traced" };
  }
}

export interface SizeSourceMeta {
  label: string;
  tone: "slate" | "amber" | "rose" | "emerald" | "sky" | "violet";
  hint: string;
}

/** Where a run's size came from. Tags are the primary source; nothing here is a guess. */
export function sizeSourceMeta(source?: string): SizeSourceMeta {
  switch (source) {
    case "tag":
      return { label: "size tag", tone: "emerald", hint: "Read from the drawing's own size tag" };
    case "rule":
      return { label: "layer rule", tone: "slate", hint: "Fixed size on the layer rule" };
    case "layer":
      return { label: "layer name", tone: "slate", hint: "Size parsed from the layer name" };
    case "geometry":
      return { label: "measured", tone: "amber", hint: "Width measured between the paired CAD edges" };
    case "default":
      return { label: "system default", tone: "rose", hint: "Fallback size from the system profile - not from the drawing" };
    case "review":
      return { label: "review override", tone: "sky", hint: "Set by a reviewer on this page" };
    default:
      return { label: "not set", tone: "slate", hint: "No size - the run is flagged and skipped by Build" };
  }
}

export function isFlagged(segment: PreviewSegment): boolean {
  return Array.isArray(segment.flags) && segment.flags.length > 0;
}

export function computeCounts(preview: PreviewModel, segments: PreviewSegment[]): PreviewCounts {
  let lengthM = 0;
  let area = 0;
  let flagged = 0;
  let approved = 0;
  for (const segment of segments) {
    lengthM += segment.lengthMm / 1000;
    area += ductAreaM2(segment);
    if (isFlagged(segment)) flagged += 1;
    if (segment.state === "approved") approved += 1;
  }
  return {
    segments: segments.length,
    excluded: preview.exclusions?.length ?? 0,
    flagged,
    unmappedLayers: preview.counts?.unmappedLayers ?? 0,
    layers: preview.layers?.length ?? 0,
    totalLengthM: Math.round(lengthM * 100) / 100,
    ductSurfaceAreaM2: Math.round(area * 100) / 100,
    approved,
  };
}

/** Perimeter × length, only for ducts. Pipes are measured by linear metres. */
export function ductAreaM2(segment: PreviewSegment): number {
  const meta = systemMeta(segment.system);
  if (!meta.isDuct) return 0;
  const lengthM = segment.lengthMm / 1000;
  if (segment.diameterMm) {
    return (Math.PI * segment.diameterMm) / 1000 * lengthM;
  }
  if (segment.widthMm && segment.heightMm) {
    return ((2 * (segment.widthMm + segment.heightMm)) / 1000) * lengthM;
  }
  return 0;
}
