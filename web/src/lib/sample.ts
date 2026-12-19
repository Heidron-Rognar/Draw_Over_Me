import {
  TRACEABLE_SYSTEMS,
  computeCounts,
  ductAreaM2,
  systemMeta,
  type PreviewExclusion,
  type PreviewLevel,
  type PreviewModel,
  type PreviewSegment,
  type PreviewSystemSummary,
  type SystemKey,
} from "../types";

/**
 * A synthetic single-storey HVAC plan that behaves like a real FlowTrace preview:
 * paired-edge ducts on their own layers, CHW supply/return as centre lines, a few
 * ambiguous runs and a couple of exclusions. Used for the demo and for smoke tests.
 */

const LAYER = {
  supply: "A-DUCT-SUPPLY",
  ret: "A-DUCT-RETURN",
  exh: "A-DUCT-EXHAUST",
  chws: "H-P-CHWS",
  chwr: "H-P-CHWR",
  anno: "A-ANNO-TEXT",
  cols: "S-COLS-STRUCT",
} as const;

interface RunSpec {
  system: SystemKey;
  layer: string;
  points: [number, number][];
  widthMm?: number | null;
  heightMm?: number | null;
  diameterMm?: number | null;
  confidence?: number;
  flags?: string[];
  /** tag | layer | geometry | none - the sample shows all three so the review page can be checked. */
  sizeSource?: string;
  /** rule | guess | tag - the sample shows a name-guessed layer and a tag-named run. */
  systemSource?: string;
  systemFlags?: string[];
}

const SUPPLY_Y = 9000;
const RETURN_Y = 20000;
const CHW_Y = 5400;
const CHW_RETURN_Y = 6000;

function ductBranches(ys: number, from: [number, number][], width: number, height: number) {
  return from.map<RunSpec>(([x, tip]) => ({
    system: "duct-supply",
    layer: LAYER.supply,
    points: [
      [x, ys],
      [x, tip],
    ],
    widthMm: width,
    heightMm: height,
    confidence: 0.86,
  }));
}

function returnBranches(xs: number[], top: number): RunSpec[] {
  return xs.map<RunSpec>((x) => ({
    system: "duct-return",
    layer: LAYER.ret,
    points: [
      [x, RETURN_Y],
      [x, top],
    ],
    widthMm: 700,
    heightMm: 400,
    confidence: 0.84,
  }));
}

const RUNS: RunSpec[] = [
  // Supply trunk, drawn as a chain so the cleaner can merge collinear runs.
  {
    system: "duct-supply",
    layer: LAYER.supply,
    points: [
      [3000, SUPPLY_Y],
      [6000, SUPPLY_Y],
      [12000, SUPPLY_Y],
      [18000, SUPPLY_Y],
      [24000, SUPPLY_Y],
      [30000, SUPPLY_Y],
      [36000, SUPPLY_Y],
      [39000, SUPPLY_Y],
    ],
    widthMm: 900,
    heightMm: 500,
    confidence: 0.9,
  },
  ...ductBranches(
    SUPPLY_Y,
    [
      [6000, 17000],
      [12000, 16200],
      [18000, 17200],
      [24000, 16400],
      [30000, 17400],
      [36000, 16600],
    ],
    600,
    400,
  ),
  {
    system: "duct-supply",
    layer: LAYER.supply,
    points: [
      [6000, SUPPLY_Y],
      [6000, 3800],
    ],
    widthMm: 500,
    heightMm: 300,
    confidence: 0.65,
    flags: ["no mating edge"],
  },
  {
    system: "duct-supply",
    layer: LAYER.supply,
    points: [
      [18000, SUPPLY_Y],
      [18000, 3600],
    ],
    widthMm: null,
    heightMm: null,
    confidence: 0.42,
    flags: ["size unknown", "low confidence"],
  },

  // Return air, own corridor at the other side of the plate.
  {
    system: "duct-return",
    layer: LAYER.ret,
    points: [
      [4000, RETURN_Y],
      [9000, RETURN_Y],
      [15000, RETURN_Y],
      [21000, RETURN_Y],
      [27000, RETURN_Y],
      [33000, RETURN_Y],
      [38000, RETURN_Y],
    ],
    widthMm: 800,
    heightMm: 450,
    confidence: 0.88,
  },
  ...returnBranches([9000, 15000, 21000, 27000, 33000], 14200),

  // Exhaust in the two plantrooms.
  {
    system: "duct-exhaust",
    layer: LAYER.exh,
    points: [
      [2200, 24500],
      [7400, 24500],
    ],
    widthMm: 400,
    heightMm: 300,
    confidence: 0.8,
  },
  {
    system: "duct-exhaust",
    layer: LAYER.exh,
    points: [
      [7400, 24500],
      [7400, 21400],
    ],
    widthMm: 400,
    heightMm: 300,
    confidence: 0.8,
  },
  {
    system: "duct-exhaust",
    layer: LAYER.exh,
    points: [
      [34600, 24500],
      [39200, 24500],
    ],
    widthMm: 400,
    heightMm: 300,
    confidence: 0.78,
  },

  // Chilled water: parallel supply / return mains with two risers.
  {
    system: "chw-supply",
    layer: LAYER.chws,
    points: [
      [3000, CHW_Y],
      [15000, CHW_Y],
      [27000, CHW_Y],
      [39000, CHW_Y],
    ],
    diameterMm: 150,
    confidence: 0.92,
  },
  {
    system: "chw-return",
    layer: LAYER.chwr,
    points: [
      [3000, CHW_RETURN_Y],
      [15600, CHW_RETURN_Y],
      [27600, CHW_RETURN_Y],
      [39000, CHW_RETURN_Y],
    ],
    diameterMm: 150,
    confidence: 0.92,
  },
  {
    system: "chw-supply",
    layer: LAYER.chws,
    points: [
      [15000, CHW_Y],
      [15000, 18200],
    ],
    diameterMm: 100,
    confidence: 0.88,
  },
  {
    system: "chw-return",
    layer: LAYER.chwr,
    points: [
      [15600, CHW_RETURN_Y],
      [15600, 18200],
    ],
    diameterMm: 100,
    confidence: 0.88,
  },
  {
    system: "chw-supply",
    layer: LAYER.chws,
    points: [
      [27000, CHW_Y],
      [27000, 17800],
    ],
    diameterMm: 80,
    confidence: 0.86,
  },
  {
    system: "chw-return",
    layer: LAYER.chwr,
    points: [
      [27600, CHW_RETURN_Y],
      [27600, 17800],
    ],
    diameterMm: 80,
    confidence: 0.86,
  },

  // FCU connections: short flexible runs off the risers.
  {
    system: "chw-supply",
    layer: LAYER.chws,
    points: [
      [15000, 18200],
      [18200, 18200],
    ],
    diameterMm: 50,
    confidence: 0.74,
  },
  {
    system: "chw-return",
    layer: LAYER.chwr,
    points: [
      [15600, 18200],
      [18200, 18200],
    ],
    diameterMm: 50,
    confidence: 0.74,
  },
  {
    system: "chw-supply",
    layer: LAYER.chws,
    points: [
      [27000, 17800],
      [24200, 17800],
    ],
    diameterMm: 50,
    confidence: 0.72,
  },
  {
    system: "chw-return",
    layer: LAYER.chwr,
    points: [
      [27600, 17800],
      [24200, 17800],
    ],
    diameterMm: 50,
    confidence: 0.72,
  },

  // Room spurs off the supply branches.
  {
    system: "duct-supply",
    layer: LAYER.supply,
    points: [
      [12000, 16200],
      [14600, 16200],
    ],
    widthMm: 300,
    heightMm: 200,
    confidence: 0.8,
  },
  {
    system: "duct-supply",
    layer: LAYER.supply,
    points: [
      [24000, 16400],
      [21400, 16400],
    ],
    widthMm: 300,
    heightMm: 200,
    confidence: 0.8,
  },
  {
    system: "duct-return",
    layer: LAYER.ret,
    points: [
      [21000, 14200],
      [21000, 11800],
    ],
    widthMm: 400,
    heightMm: 300,
    confidence: 0.76,
  },
  {
    system: "duct-exhaust",
    layer: LAYER.exh,
    points: [
      [36000, 16600],
      [36000, 21200],
    ],
    widthMm: 350,
    heightMm: 250,
    confidence: 0.7,
    flags: ["low confidence"],
  },
  // A layer the rules do not cover, guessed from its name (flagged 'system guessed').
  {
    system: "duct-supply",
    layer: "M-HVAC-SAD",
    points: [
      [4200, 13800],
      [4200, 18200],
    ],
    widthMm: 450,
    heightMm: 300,
    confidence: 0.86,
    systemSource: "guess",
    systemFlags: ["system guessed"],
  },
  // Traced as a candidate; the tag's own text ("450x300 RAD") settled the system.
  {
    system: "duct-return",
    layer: "M-HVAC-TAGS",
    points: [
      [9000, 13800],
      [9000, 18200],
    ],
    widthMm: 450,
    heightMm: 300,
    confidence: 0.86,
    systemSource: "tag",
    systemFlags: ["system from tag"],
  },
];

function hash(value: string): string {
  let h = 0x811c9dc5;
  for (let i = 0; i < value.length; i += 1) {
    h ^= value.charCodeAt(i);
    h = Math.imul(h, 0x01000193) >>> 0;
  }
  return h.toString(16).padStart(8, "0");
}

function buildSegments(): PreviewSegment[] {
  const segments: PreviewSegment[] = [];
  let index = 0;

  for (const run of RUNS) {
    for (let i = 0; i < run.points.length - 1; i += 1) {
      const [x1, y1] = run.points[i];
      const [x2, y2] = run.points[i + 1];
      const lengthMm = Math.round(Math.hypot(x2 - x1, y2 - y1));
      if (lengthMm < 1) continue;
      index += 1;

      const sourceId = `ft-${hash(`${run.layer}|${run.system}|${x1}|${y1}|${x2}|${y2}`)}`;
      const diameterMm = run.diameterMm ?? null;
      const widthMm = run.widthMm ?? null;
      const heightMm = run.heightMm ?? null;

      let sizeLabel = "unknown size";
      if (diameterMm) sizeLabel = `DN${diameterMm}`;
      else if (widthMm && heightMm) sizeLabel = `${widthMm}x${heightMm}`;

      // Mostly tags, like a real drawing: the exhaust run is only sized by its layer and the
      // flagged supply spur keeps its measured width so the differences are visible.
      const sizeSource =
        run.sizeSource ??
        (!widthMm && !diameterMm
          ? "none"
          : run.flags?.some((flag) => flag.includes("conflict"))
            ? "geometry"
            : run.system === "duct-exhaust"
              ? "layer"
              : "tag");

      segments.push({
        id: `S${String(index).padStart(4, "0")}`,
        sourceId,
        layer: run.layer,
        system: run.system,
        systemSource: run.systemSource ?? "rule",
        level: "Level 1",
        x1,
        y1,
        x2,
        y2,
        zMm: systemMeta(run.system).isDuct ? 3200 : 3600,
        lengthMm,
        sizeLabel,
        widthMm,
        heightMm,
        diameterMm,
        shape: diameterMm ? "round" : "rectangular",
        sizeText: widthMm && heightMm ? `${widthMm}x${heightMm}` : diameterMm ? `DN${diameterMm}` : "",
        sizeSource,
        confidence: run.confidence ?? 0.8,
        flags: [...(run.flags ?? []), ...(run.systemFlags ?? [])],
        state: "pending",
      });
    }
  }

  return segments;
}

function buildSystems(segments: PreviewSegment[]): PreviewSystemSummary[] {
  const systems: PreviewSystemSummary[] = TRACEABLE_SYSTEMS.map((key) => ({
    key,
    name: systemMeta(key).label,
    color: systemMeta(key).color,
    count: 0,
    flagged: 0,
    lengthM: 0,
    surfaceAreaM2: 0,
    elevationMm: systemMeta(key).isDuct ? "3200" : "3600",
  }));

  for (const segment of segments) {
    const summary = systems.find((item) => item.key === segment.system);
    if (!summary) continue;
    summary.count += 1;
    summary.lengthM += segment.lengthMm / 1000;
    summary.surfaceAreaM2 += ductAreaM2(segment);
    if (segment.flags.length > 0) summary.flagged += 1;
  }

  for (const summary of systems) {
    summary.lengthM = Math.round(summary.lengthM * 100) / 100;
    summary.surfaceAreaM2 = Math.round(summary.surfaceAreaM2 * 100) / 100;
  }
  return systems;
}

const EXCLUSIONS: PreviewExclusion[] = [
  {
    sourceId: "ft-a1c93f01",
    layer: LAYER.anno,
    system: "unknown",
    reason: "closed outline (riser / boundary), not a straight run",
    lengthMm: 1840,
    x1: 34400,
    y1: 24400,
    x2: 36240,
    y2: 24400,
  },
  {
    sourceId: "ft-a1c93f02",
    layer: LAYER.cols,
    system: "unknown",
    reason: "closed outline (riser / boundary), not a straight run",
    lengthMm: 0,
    x1: 12000,
    y1: 11000,
    x2: 12000,
    y2: 11000,
  },
  {
    sourceId: "ft-a1c93f03",
    layer: LAYER.supply,
    system: "duct-supply",
    reason: "shorter than 150 mm",
    lengthMm: 88,
    x1: 39000,
    y1: SUPPLY_Y,
    x2: 39088,
    y2: SUPPLY_Y,
  },
];

const LAYERS = [
  { name: LAYER.supply, system: "duct-supply", matchedBy: "exact", curves: 812, segments: 0 },
  { name: LAYER.ret, system: "duct-return", matchedBy: "exact", curves: 604, segments: 0 },
  { name: LAYER.exh, system: "duct-exhaust", matchedBy: "exact", curves: 208, segments: 0 },
  { name: LAYER.chws, system: "chw-supply", matchedBy: "exact", curves: 96, segments: 0 },
  { name: LAYER.chwr, system: "chw-return", matchedBy: "exact", curves: 94, segments: 0 },
  { name: LAYER.anno, system: "ignore", matchedBy: "wildcard:*A-ANNO*", curves: 421, segments: 0, ignored: true },
  { name: LAYER.cols, system: "unknown", matchedBy: "", curves: 36, segments: 0 },
  { name: "M-HVAC-SAD", system: "duct-supply", matchedBy: "guess: layer name", confidence: 0.5, detected: true, curves: 264, segments: 0 },
  { name: "M-HVAC-RAD", system: "duct-return", matchedBy: "guess: layer name", confidence: 0.5, detected: true, curves: 188, segments: 0 },
];

export function buildSamplePreview(): PreviewModel {
  const segments = buildSegments();
  const systems = buildSystems(segments);
  const levels: PreviewLevel[] = [
    { name: "Level 1", elevationMm: 0, elementId: 312 },
    { name: "Level 2", elevationMm: 4000, elementId: 313 },
    { name: "Roof", elevationMm: 8000, elementId: 314 },
  ];

  const layers = LAYERS.map((layer) => ({
    ...layer,
    segments: segments.filter((segment) => segment.layer === layer.name).length,
  }));

  const preview: PreviewModel = {
    schemaVersion: 3,
    generator: "FlowTrace 0.2.0 (sample data)",
    generatedUtc: new Date("2026-12-18T09:12:00Z").toISOString(),
    units: "mm",
    document: {
      title: "Level 1 - HVAC coordination",
      number: "M-101",
      projectName: "Sample tower",
      revitVersion: "2024",
      viewName: "Level 1 - HVAC Plan",
    },
    bounds: {
      minX: 0,
      minY: 0,
      maxX: 42000,
      maxY: 28000,
      width: 42000,
      height: 28000,
      originX: 40200,
      originY: 100400,
    },
    levels,
    systems,
    layers,
    segments,
    exclusions: EXCLUSIONS,
    settings: {
      mode: "auto",
      minPairWidthMm: 80,
      maxPairWidthMm: 3000,
      snapToleranceMm: 25,
      minSegmentLengthMm: 150,
      lowConfidenceThreshold: 0.5,
      unknownSizePolicy: "skip",
      profileName: "sample",
      sizeTagsEnabled: true,
      tagSource: "M-101_HVAC_Level1.dwg",
      tagAlignment: "import-transform",
    },
    tags: {
      sourceFile: "C:\\Projects\\Sample tower\\CAD\\M-101_HVAC_Level1.dwg",
      kind: "dwg",
      units: "mm",
      alignment: "import-transform",
      labelsRead: 214,
      labelsWithSize: 131,
      applied: 118,
      ambiguous: 4,
      unmatched: 9,
      conflicts: 2,
      matchRate: 0.9,
      systemsFromTag: 2,
      notes: [
        "Read directly from the linked DWG: M-101_HVAC_Level1.dwg",
        "Tags placed with the 'import-transform' alignment.",
        "9 size labels did not land within 500 mm of a traced run.",
      ],
      hasSource: true,
    },
    cadFiles: [
      {
        name: "M-101_HVAC_Level1.dwg",
        isLinked: true,
        levelName: "Level 1",
        scaleFactor: 1,
        curveCount: 2271,
      },
    ],
    notes: [
      "Synthetic sample - no project data. Load a real preview.json from the add-in to review your own drawing.",
      "Paired-edge detection used: 268 edges paired, 12 unpaired.",
      "118 of 131 size tag(s) applied from M-101_HVAC_Level1.dwg (DWG, import-transform). 4 ambiguous, 9 unmatched, 2 conflict(s).",
    ],
    counts: {
      segments: 0,
      excluded: 0,
      flagged: 0,
      unmappedLayers: 0,
      layers: 0,
      totalLengthM: 0,
      ductSurfaceAreaM2: 0,
      approved: 0,
    },
  };

  preview.counts = {
    ...computeCounts(preview, segments),
    unmappedLayers: layers.filter((layer) => layer.system === "unknown").length,
    layers: layers.length,
  };
  return preview;
}
