using System;
using System.Collections.Generic;
using FlowTrace.Core.Cad;
using FlowTrace.Core.Config;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Geometry
{
    /// <summary>A straight run before cleaning. Either a genuine centre line or a paired-edge midpoint.</summary>
    public sealed class RawRun
    {
        public TracePoint A { get; set; }
        public TracePoint B { get; set; }
        public string Layer { get; set; }
        public TraceSystem System { get; set; }
        public double? WidthMm { get; set; }
        public double? HeightMm { get; set; }
        public double? DiameterMm { get; set; }
        public DuctShape Shape { get; set; }
        public string SizeText { get; set; }
        public string SizeSource { get; set; } = SizeSources.None;
        public double Confidence { get; set; }
        public List<string> Flags { get; set; } = new List<string>();
        public string Origin { get; set; }

        /// <summary>Raw CAD edge lines that formed a paired-edge run (kept for unpairing parallel pipes).</summary>
        internal List<RawEdgePair> SourceEdges { get; set; }

        public double LengthMm
        {
            get { return GeometryMath.LengthMm2D(A, B); }
        }

        public void AddFlag(string flag)
        {
            if (Flags == null)
            {
                Flags = new List<string>();
            }
            if (!string.IsNullOrEmpty(flag) && !Flags.Contains(flag))
            {
                Flags.Add(flag);
            }
        }

        public bool HasFlag(string flag)
        {
            return Flags != null && Flags.Contains(flag);
        }
    }

    public sealed class Edge
    {
        public TracePoint A { get; set; }
        public TracePoint B { get; set; }
        public string Layer { get; set; }
        public TraceSystem System { get; set; }
        public int CurveIndex { get; set; }
        public bool ClosedLoop { get; set; }
        public string FixedSize { get; set; }
        public List<string> Flags { get; set; } = new List<string>();

        public double LengthFeet
        {
            get { return GeometryMath.Length2D(A, B); }
        }

        public TracePoint Direction
        {
            get { return GeometryMath.Direction(A, B); }
        }
    }

    public sealed class PairOutcome
    {
        public List<RawRun> Runs { get; set; } = new List<RawRun>();
        public int PairedEdgeCount { get; set; }
        public int UnpairedEdgeCount { get; set; }
        public int EdgeCount { get; set; }
        public bool PairedModeUsed { get; set; }
    }

    /// <summary>
    /// Turns CAD curves into straight centre-line runs.
    /// Supports both common drawing styles: one line per run ("centre-line layers") and two parallel
    /// lines per run ("paired edges"). The style is detected per layer and can be forced in config.
    /// Crossings are never joined here; only shared endpoints are merged by <see cref="RunCleaner"/>.
    /// </summary>
    public static class CenterlineBuilder
    {
        /// <summary>
        /// Curves -> edges. Layers matched by a rule are traced as configured; layers the rules do
        /// not cover are guessed from their name (flagged 'system guessed') or traced as candidates
        /// for size tags that name a system ('system candidate'). An ignored layer is never traced.
        /// </summary>
        public static List<Edge> BuildEdges(IList<CadCurve> curves, LayerMatcher matcher, FlowTraceConfig config)
        {
            return BuildEdges(curves, matcher, config, null);
        }

        public static List<Edge> BuildEdges(IList<CadCurve> curves, LayerMatcher matcher, FlowTraceConfig config, IDictionary<string, LayerHint> hints)
        {
            List<Edge> edges = new List<Edge>();
            if (curves == null)
            {
                return edges;
            }
            if (matcher == null)
            {
                matcher = new LayerMatcher(config);
            }
            bool guessNames = config != null && config.Detection != null
                && config.Detection.Enabled && config.Detection.GuessLayersFromName;

            for (int i = 0; i < curves.Count; i++)
            {
                CadCurve curve = curves[i];
                bool closed = curve.IsClosed;
                LayerMatch match = matcher.Match(curve.Layer);
                TraceSystem system = match.System;
                string addedFlag = null;
                if (!match.Ignored && !TraceSystems.IsTraceable(system))
                {
                    LayerHint hint;
                    if (hints != null && hints.TryGetValue(curve.Layer ?? "", out hint) && TraceSystems.IsTraceable(hint.System))
                    {
                        // Only a candidate: the tag pass decides each run. No system is assumed yet,
                        // but the run is traced so the tag that names the system has something to land on.
                        system = hint.System;
                        addedFlag = SegmentFlags.SystemHinted;
                    }
                    else if (guessNames)
                    {
                        TraceSystem guess;
                        if (SystemDetector.TryFromLayerName(curve.Layer, out guess) && TraceSystems.IsTraceable(guess))
                        {
                            system = guess;
                            addedFlag = SegmentFlags.SystemGuessed;
                        }
                    }
                }
                if (match.Ignored || !TraceSystems.IsTraceable(system))
                {
                    continue;
                }

                for (int p = 0; p + 1 < curve.Points.Count; p++)
                {
                    TracePoint a = curve.Points[p];
                    TracePoint b = curve.Points[p + 1];
                    if (GeometryMath.LengthMm2D(a, b) < 1.0)
                    {
                        continue;
                    }
                    Edge edge = new Edge
                    {
                        A = a,
                        B = b,
                        Layer = curve.Layer,
                        System = system,
                        CurveIndex = i,
                        ClosedLoop = closed,
                        FixedSize = match.FixedSize
                    };
                    if (addedFlag != null)
                    {
                        edge.Flags.Add(addedFlag);
                    }
                    edges.Add(edge);
                }
            }
            return edges;
        }

        /// <summary>
        /// Geometry-first edge extraction: collects curves from ALL layers regardless of layer rules,
        /// skipping only layers explicitly ignored by a user-saved exact rule. Elongated 4-sided
        /// closed rectangles (sometimes used to draw duct sections) contribute their two long edges.
        /// </summary>
        public static List<Edge> BuildAllEdges(IList<CadCurve> curves, LayerMatcher matcher, FlowTraceConfig config)
        {
            List<Edge> edges = new List<Edge>();
            if (curves == null)
            {
                return edges;
            }
            if (matcher == null)
            {
                matcher = new LayerMatcher(config);
            }
            ToleranceOptions tol = (config == null ? null : config.Tolerances) ?? new ToleranceOptions();

            for (int i = 0; i < curves.Count; i++)
            {
                CadCurve curve = curves[i];
                if (curve == null || curve.Points == null || curve.Points.Count < 2)
                {
                    continue;
                }
                LayerMatch match = matcher.Match(curve.Layer);
                // Explicit exact ignore rules written by the user always skip the layer.
                if (match.Ignored && match.IsExplicitRule)
                {
                    continue;
                }
                // Even without user layer mapping, skip unmistakably architectural / structural /
                // annotation layers (A-WALL, A-DOOR, S-GRID, S-COL, DEFPOINTS, *HATCH*, *FURN*, ...)
                // unless the layer carries an HVAC hint or an explicit rule maps it to a system.
                // Layer "0" and generic layers are NEVER skipped here.
                bool explicitlyMappedHvac = match.IsExplicitRule && !match.Ignored && TraceSystems.IsTraceable(match.System);
                if (!explicitlyMappedHvac && IsNonHvacLayer(curve.Layer))
                {
                    continue;
                }

                bool closed = curve.IsClosed;
                if (closed && TryAddElongatedRectEdges(curve, i, match.FixedSize, tol, edges))
                {
                    continue;
                }

                for (int p = 0; p + 1 < curve.Points.Count; p++)
                {
                    TracePoint a = curve.Points[p];
                    TracePoint b = curve.Points[p + 1];
                    if (GeometryMath.LengthMm2D(a, b) < 1.0)
                    {
                        continue;
                    }
                    edges.Add(new Edge
                    {
                        A = a,
                        B = b,
                        Layer = curve.Layer,
                        System = TraceSystem.Unknown,
                        CurveIndex = i,
                        ClosedLoop = closed,
                        FixedSize = match.FixedSize
                    });
                }
            }
            return edges;
        }

        /// <summary>
        /// True when a CAD layer name unmistakably belongs to architecture, structure, furniture,
        /// site, grids, hatches, dimensions, or titleblocks — and contains NO HVAC hint.
        /// Layer "0" and generic consultant layers always return false so valid HVAC geometry on
        /// layer 0 is never filtered out.
        /// </summary>
        public static bool IsNonHvacLayer(string layer)
        {
            if (string.IsNullOrWhiteSpace(layer))
            {
                return false;
            }
            string upper = layer.Trim().ToUpperInvariant();
            if (upper == "0")
            {
                return false;
            }
            // Any HVAC cue keeps the layer alive (e.g. "A-WALL-DUCT-OPENING", "M-HVAC-WALL").
            if (ContainsHvacHint(upper))
            {
                return false;
            }
            if (upper == "DEFPOINTS")
            {
                return true;
            }
            // Standard AIA/ISO architectural, structural, interior, landscape, civil prefixes.
            if (upper.StartsWith("A-WALL", StringComparison.Ordinal)
                || upper.StartsWith("A-DOOR", StringComparison.Ordinal)
                || upper.StartsWith("A-WIND", StringComparison.Ordinal)
                || upper.StartsWith("A-GLAZ", StringComparison.Ordinal)
                || upper.StartsWith("A-FURN", StringComparison.Ordinal)
                || upper.StartsWith("A-FLOR", StringComparison.Ordinal)
                || upper.StartsWith("A-STRS", StringComparison.Ordinal)
                || upper.StartsWith("A-STAIR", StringComparison.Ordinal)
                || upper.StartsWith("A-COLS", StringComparison.Ordinal)
                || upper.StartsWith("A-CEIL", StringComparison.Ordinal)
                || upper.StartsWith("A-ROOM", StringComparison.Ordinal)
                || upper.StartsWith("A-AREA", StringComparison.Ordinal)
                || upper.StartsWith("A-GRID", StringComparison.Ordinal)
                || upper.StartsWith("A-ANNO", StringComparison.Ordinal)
                || upper.StartsWith("A-TEXT", StringComparison.Ordinal)
                || upper.StartsWith("A-DIM", StringComparison.Ordinal)
                || upper.StartsWith("A-ELEV", StringComparison.Ordinal)
                || upper.StartsWith("A-SECT", StringComparison.Ordinal)
                || upper.StartsWith("A-MILL", StringComparison.Ordinal)
                || upper.StartsWith("A-SAN", StringComparison.Ordinal)
                || upper.StartsWith("A-FIXT", StringComparison.Ordinal)
                || upper.StartsWith("S-GRID", StringComparison.Ordinal)
                || upper.StartsWith("S-COL", StringComparison.Ordinal)
                || upper.StartsWith("S-BEAM", StringComparison.Ordinal)
                || upper.StartsWith("S-SLAB", StringComparison.Ordinal)
                || upper.StartsWith("S-WALL", StringComparison.Ordinal)
                || upper.StartsWith("S-FNDN", StringComparison.Ordinal)
                || upper.StartsWith("S-STRS", StringComparison.Ordinal)
                || upper.StartsWith("S-FRAM", StringComparison.Ordinal)
                || upper.StartsWith("S-REIN", StringComparison.Ordinal)
                || upper.StartsWith("I-FURN", StringComparison.Ordinal)
                || upper.StartsWith("I-WALL", StringComparison.Ordinal)
                || upper.StartsWith("L-PLNT", StringComparison.Ordinal)
                || upper.StartsWith("C-SITE", StringComparison.Ordinal)
                || upper.StartsWith("C-TOPO", StringComparison.Ordinal)
                || upper.StartsWith("G-ANNO", StringComparison.Ordinal)
                || upper.StartsWith("G-TTLB", StringComparison.Ordinal))
            {
                return true;
            }
            // Substring architectural/annotation tokens (checked as whole-ish tokens to avoid false hits).
            string[] tokens = upper.Split(new[] { '-', '_', ' ', '.', '/', '\\', '$', '|' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string token in tokens)
            {
                switch (token)
                {
                    case "WALL":
                    case "WALLS":
                    case "PART":
                    case "PARTITION":
                    case "PARTITIONS":
                    case "DRYWALL":
                    case "CHB":
                    case "DOOR":
                    case "DOORS":
                    case "WINDOW":
                    case "WINDOWS":
                    case "GLAZ":
                    case "GLAZING":
                    case "CURTAINWALL":
                    case "FURN":
                    case "FURNITURE":
                    case "CASEWORK":
                    case "MILLWORK":
                    case "STAIR":
                    case "STAIRS":
                    case "STAIRCASE":
                    case "HANDRAIL":
                    case "RAIL":
                    case "RAILING":
                    case "COLS":
                    case "COLUMN":
                    case "COLUMNS":
                    case "BEAM":
                    case "BEAMS":
                    case "SLAB":
                    case "FOOTING":
                    case "FOUNDATION":
                    case "REBAR":
                    case "HATCH":
                    case "HATCHING":
                    case "POCHE":
                    case "TITLE":
                    case "TITLEBLOCK":
                    case "TTLB":
                    case "BORDER":
                    case "GRID":
                    case "GRIDS":
                    case "GRIDLINE":
                    case "DIM":
                    case "DIMS":
                    case "DIMENSION":
                    case "DIMENSIONS":
                    case "TEXT":
                    case "ANNO":
                    case "ANNOTATION":
                    case "LEADER":
                    case "VIEWPORT":
                    case "VPORT":
                    case "PARKING":
                    case "LANDSCAPE":
                    case "TOPO":
                    case "SANITARY":
                    case "PLUMBFIX":
                        return true;
                }
            }
            return false;
        }

        /// <summary>True when a layer name carries an HVAC / ductwork / chilled-water pipe cue.</summary>
        public static bool ContainsHvacHint(string layerUpper)
        {
            if (string.IsNullOrEmpty(layerUpper))
            {
                return false;
            }
            return layerUpper.IndexOf("DUCT", StringComparison.Ordinal) >= 0
                || layerUpper.IndexOf("HVAC", StringComparison.Ordinal) >= 0
                || layerUpper.IndexOf("CHW", StringComparison.Ordinal) >= 0
                || layerUpper.IndexOf("MECH", StringComparison.Ordinal) >= 0
                || layerUpper.IndexOf("PIPE", StringComparison.Ordinal) >= 0
                || layerUpper.IndexOf("PIPING", StringComparison.Ordinal) >= 0
                || layerUpper.IndexOf("SAD", StringComparison.Ordinal) >= 0
                || layerUpper.IndexOf("RAD", StringComparison.Ordinal) >= 0
                || layerUpper.IndexOf("EAD", StringComparison.Ordinal) >= 0
                || layerUpper.IndexOf("AHU", StringComparison.Ordinal) >= 0
                || layerUpper.IndexOf("FCU", StringComparison.Ordinal) >= 0
                || layerUpper.IndexOf("VAV", StringComparison.Ordinal) >= 0
                || layerUpper.IndexOf("EXH", StringComparison.Ordinal) >= 0
                || layerUpper.IndexOf("SUPPLY", StringComparison.Ordinal) >= 0
                || layerUpper.IndexOf("MEP", StringComparison.Ordinal) >= 0
                || layerUpper.IndexOf("COOLING", StringComparison.Ordinal) >= 0;
        }

        /// <summary>
        /// Joins paired-edge duct centrelines at mitred elbows. Two edges trimmed to the overlap
        /// interval produce centrelines that stop short of the corner - the horizontal centreline
        /// ends at the inner edge, the vertical one starts at the outer edge - so they never share
        /// an endpoint and a tag seeded on one leg cannot propagate around the bend. Where the two
        /// centreline extensions intersect within a duct width or so of both endpoints (a real
        /// elbow corner, not a distant crossing), both endpoints are extended to that corner point.
        /// Returns how many elbows were joined.
        /// </summary>
        public static int JoinPairedElbows(IList<CadSegment> segments, FlowTraceConfig config)
        {
            if (segments == null || segments.Count < 2)
            {
                return 0;
            }
            List<CadSegment> paired = new List<CadSegment>();
            double maxWidthMm = 0;
            foreach (CadSegment seg in segments)
            {
                if (seg != null
                    && string.Equals(seg.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase)
                    && seg.WidthMm.HasValue && seg.WidthMm.Value > 0)
                {
                    paired.Add(seg);
                    maxWidthMm = Math.Max(maxWidthMm, seg.WidthMm.Value);
                }
            }
            if (paired.Count < 2 || maxWidthMm <= 0)
            {
                return 0;
            }

            double snapMm = config != null && config.Tolerances != null ? config.Tolerances.SnapToleranceMm : 25;
            // A corner can be at most ~1.5 widths beyond either centreline end, and two such
            // ends can be up to twice that far apart, so bucket endpoints on that spacing.
            double cellFeet = Math.Max(0.5, TracePoint.MmToFeet(Math.Max(500.0, maxWidthMm * 3.0)));
            Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>();
            for (int i = 0; i < paired.Count; i++)
            {
                AddElbowEndpoint(paired[i].Start, i, grid, cellFeet);
                AddElbowEndpoint(paired[i].End, i, grid, cellFeet);
            }

            HashSet<long> tried = new HashSet<long>();
            int joined = 0;
            for (int i = 0; i < paired.Count; i++)
            {
                TracePoint[] ends = { paired[i].Start, paired[i].End };
                foreach (TracePoint end in ends)
                {
                    long cx = (long)Math.Floor(end.X / cellFeet);
                    long cy = (long)Math.Floor(end.Y / cellFeet);
                    for (long dx = -1; dx <= 1; dx++)
                    {
                        for (long dy = -1; dy <= 1; dy++)
                        {
                            List<int> bucket;
                            if (!grid.TryGetValue(ElbowCellKey(cx + dx, cy + dy), out bucket))
                            {
                                continue;
                            }
                            foreach (int j in bucket)
                            {
                                if (j <= i)
                                {
                                    continue;
                                }
                                long pairKey = ((long)i << 32) | (uint)j;
                                if (!tried.Add(pairKey))
                                {
                                    continue;
                                }
                                if (TryJoinElbow(paired[i], paired[j], snapMm))
                                {
                                    joined++;
                                }
                            }
                        }
                    }
                }
            }
            return joined;
        }

        private static void AddElbowEndpoint(TracePoint point, int index, Dictionary<long, List<int>> grid, double cellFeet)
        {
            long key = ElbowCellKey((long)Math.Floor(point.X / cellFeet), (long)Math.Floor(point.Y / cellFeet));
            List<int> bucket;
            if (!grid.TryGetValue(key, out bucket))
            {
                bucket = new List<int>();
                grid.Add(key, bucket);
            }
            bucket.Add(index);
        }

        private static long ElbowCellKey(long cx, long cy)
        {
            return (cx * 73856093L) ^ (cy * 19349663L);
        }

        private static bool TryJoinElbow(CadSegment a, CadSegment b, double snapMm)
        {
            if (!a.WidthMm.HasValue || !b.WidthMm.HasValue)
            {
                return false;
            }
            double wA = a.WidthMm.Value;
            double wB = b.WidthMm.Value;
            double maxW = Math.Max(wA, wB);
            if (Math.Abs(wA - wB) > Math.Max(60.0, maxW * 0.35))
            {
                return false;
            }
            TracePoint dirA = GeometryMath.Direction(a.Start, a.End);
            TracePoint dirB = GeometryMath.Direction(b.Start, b.End);
            if ((dirA.X == 0 && dirA.Y == 0) || (dirB.X == 0 && dirB.Y == 0))
            {
                return false;
            }
            if (GeometryMath.AngleBetweenLinesDeg(dirA, dirB) < 55.0)
            {
                return false;
            }

            double det = -dirA.X * dirB.Y + dirB.X * dirA.Y;
            if (Math.Abs(det) < 1e-9)
            {
                return false;
            }
            double rx = b.Start.X - a.Start.X;
            double ry = b.Start.Y - a.Start.Y;
            double t = (-rx * dirB.Y + dirB.X * ry) / det;
            TracePoint corner = a.Start + dirA * t;

            double tolMm = maxW * 1.5;
            double aStartDist = corner.DistanceMm2D(a.Start);
            double aEndDist = corner.DistanceMm2D(a.End);
            double bStartDist = corner.DistanceMm2D(b.Start);
            double bEndDist = corner.DistanceMm2D(b.End);
            double aNear = Math.Min(aStartDist, aEndDist);
            double bNear = Math.Min(bStartDist, bEndDist);
            if (aNear > tolMm || bNear > tolMm)
            {
                return false;
            }
            if (aNear <= snapMm && bNear <= snapMm)
            {
                // Already sharing the corner (within snap tolerance): nothing to extend.
                return false;
            }

            if (aEndDist <= aStartDist)
            {
                // Move only when extending, never pull a long leg back to a mid-run crossing.
                if (aNear > snapMm) a.End = corner;
            }
            else if (aNear > snapMm)
            {
                a.Start = corner;
            }
            if (bEndDist <= bStartDist)
            {
                if (bNear > snapMm) b.End = corner;
            }
            else if (bNear > snapMm)
            {
                b.Start = corner;
            }
            return true;
        }

        /// <summary>
        /// Recognizes a closed 4-sided rectangle shaped like a straight duct section (long side >=
        /// max(minRun, 2 x short side), short side within duct width bounds) and emits its two long
        /// edges so pairing turns it into a duct centerline. Columns, risers and rooms stay excluded.
        /// </summary>
        private static bool TryAddElongatedRectEdges(
            CadCurve curve,
            int curveIndex,
            string fixedSize,
            ToleranceOptions tol,
            List<Edge> output)
        {
            if (curve.Points == null || curve.Points.Count != 5)
            {
                return false;
            }
            TracePoint p0 = curve.Points[0];
            TracePoint p1 = curve.Points[1];
            TracePoint p2 = curve.Points[2];
            TracePoint p3 = curve.Points[3];

            double l0 = GeometryMath.LengthMm2D(p0, p1);
            double l1 = GeometryMath.LengthMm2D(p1, p2);
            double l2 = GeometryMath.LengthMm2D(p2, p3);
            double l3 = GeometryMath.LengthMm2D(p3, p0);

            if (l0 < 1.0 || l1 < 1.0 || l2 < 1.0 || l3 < 1.0)
            {
                return false;
            }

            if (Math.Abs(l0 - l2) > Math.Max(20.0, Math.Max(l0, l2) * 0.10))
            {
                return false;
            }
            if (Math.Abs(l1 - l3) > Math.Max(20.0, Math.Max(l1, l3) * 0.10))
            {
                return false;
            }

            TracePoint d0 = GeometryMath.Direction(p0, p1);
            TracePoint d1 = GeometryMath.Direction(p1, p2);
            TracePoint d2 = GeometryMath.Direction(p2, p3);
            TracePoint d3 = GeometryMath.Direction(p3, p0);

            double parTol = Math.Max(tol.ParallelAngleDeg, 3.0);
            if (GeometryMath.AngleBetweenLinesDeg(d0, d2) > parTol
                || GeometryMath.AngleBetweenLinesDeg(d1, d3) > parTol)
            {
                return false;
            }
            if (Math.Abs(GeometryMath.AngleBetweenLinesDeg(d0, d1) - 90.0) > 10.0)
            {
                return false;
            }

            bool firstPairLong = (l0 + l2) >= (l1 + l3);
            double longSide = firstPairLong ? (l0 + l2) * 0.5 : (l1 + l3) * 0.5;
            double shortSide = firstPairLong ? (l1 + l3) * 0.5 : (l0 + l2) * 0.5;

            if (shortSide < tol.MinPairWidthMm || shortSide > tol.MaxPairWidthMm)
            {
                return false;
            }
            if (longSide < Math.Max(tol.MinSegmentLengthMm, shortSide * 2.0))
            {
                return false;
            }

            if (firstPairLong)
            {
                output.Add(new Edge { A = p0, B = p1, Layer = curve.Layer, System = TraceSystem.Unknown, CurveIndex = curveIndex, ClosedLoop = false, FixedSize = fixedSize });
                output.Add(new Edge { A = p2, B = p3, Layer = curve.Layer, System = TraceSystem.Unknown, CurveIndex = curveIndex, ClosedLoop = false, FixedSize = fixedSize });
            }
            else
            {
                output.Add(new Edge { A = p1, B = p2, Layer = curve.Layer, System = TraceSystem.Unknown, CurveIndex = curveIndex, ClosedLoop = false, FixedSize = fixedSize });
                output.Add(new Edge { A = p3, B = p0, Layer = curve.Layer, System = TraceSystem.Unknown, CurveIndex = curveIndex, ClosedLoop = false, FixedSize = fixedSize });
            }
            return true;
        }

        /// <summary>
        /// Geometry-first pairing across ALL layers together. Unlike layer-first Pair(), unpaired
        /// lines are NOT penalized as broken ducts ("no mating edge") because CHW pipes and round
        /// ducts are normally drawn as single straight lines on the same layer as paired ducts.
        /// </summary>
        public static PairOutcome PairGeometryFirst(List<Edge> edges, FlowTraceConfig config)
        {
            PairOutcome outcome = new PairOutcome { EdgeCount = edges == null ? 0 : edges.Count };
            if (edges == null || edges.Count == 0)
            {
                return outcome;
            }

            ToleranceOptions tol = (config == null ? null : config.Tolerances) ?? new ToleranceOptions();
            string mode = (config == null || config.Geometry == null ? "auto" : (config.Geometry.Mode ?? "auto")).Trim().ToLowerInvariant();

            List<int> partner = new List<int>(edges.Count);
            for (int i = 0; i < edges.Count; i++)
            {
                partner.Add(-1);
            }

            int pairedCount = 0;
            if (mode != "centerline")
            {
                pairedCount = AssignPartners(edges, tol, partner);
            }

            if (pairedCount > 0)
            {
                outcome.PairedModeUsed = true;
            }

            List<RawRun> runs = new List<RawRun>();
            HashSet<int> used = new HashSet<int>();
            int totalPaired = 0;
            int totalUnpaired = 0;

            for (int i = 0; i < edges.Count; i++)
            {
                if (used.Contains(i))
                {
                    continue;
                }
                int j = partner[i];
                if (j >= 0 && !used.Contains(j))
                {
                    RawRun centre = CreatePairedRun(edges[i], edges[j], config, false);
                    if (centre != null)
                    {
                        runs.Add(centre);
                        used.Add(i);
                        used.Add(j);
                        totalPaired += 2;
                        continue;
                    }
                }

                // Single line: legitimate pipe / round duct / single-line duct candidate.
                RawRun single = new RawRun
                {
                    A = edges[i].A,
                    B = edges[i].B,
                    Layer = edges[i].Layer,
                    System = TraceSystem.Unknown,
                    Origin = "centre-line",
                    Confidence = 0.85
                };
                if (edges[i].ClosedLoop)
                {
                    single.AddFlag("closed outline");
                }
                CopyEdgeFlags(single, edges[i]);
                runs.Add(single);
                used.Add(i);
                totalUnpaired++;
            }

            outcome.Runs = runs;
            outcome.PairedEdgeCount = totalPaired;
            outcome.UnpairedEdgeCount = totalUnpaired;
            return outcome;
        }

        public static PairOutcome Pair(List<Edge> edges, FlowTraceConfig config)
        {
            PairOutcome outcome = new PairOutcome { EdgeCount = edges == null ? 0 : edges.Count };
            if (edges == null || edges.Count == 0)
            {
                return outcome;
            }

            ToleranceOptions tol = config.Tolerances;
            string mode = (config.Geometry.Mode ?? "auto").Trim().ToLowerInvariant();

            // Layer is the draughtsman's own statement of what is what, so pair inside a layer only.
            Dictionary<string, List<Edge>> byLayer = new Dictionary<string, List<Edge>>(StringComparer.OrdinalIgnoreCase);
            foreach (Edge edge in edges)
            {
                List<Edge> bucket;
                if (!byLayer.TryGetValue(edge.Layer, out bucket))
                {
                    bucket = new List<Edge>();
                    byLayer.Add(edge.Layer, bucket);
                }
                bucket.Add(edge);
            }

            List<RawRun> runs = new List<RawRun>();
            int totalPaired = 0;
            int totalUnpaired = 0;

            foreach (KeyValuePair<string, List<Edge>> layer in byLayer)
            {
                List<Edge> layerEdges = layer.Value;
                List<int> partner = new List<int>(layerEdges.Count);
                for (int i = 0; i < layerEdges.Count; i++)
                {
                    partner.Add(-1);
                }

                int pairedCount = 0;
                if (mode != "centerline")
                {
                    pairedCount = AssignPartners(layerEdges, tol, partner);
                }

                double pairedRatio = layerEdges.Count == 0 ? 0 : (double)pairedCount / layerEdges.Count;
                bool usePaired = mode == "paired-edges" || (mode == "auto" && pairedRatio >= 0.4);

                if (!usePaired)
                {
                    foreach (Edge edge in layerEdges)
                    {
                        runs.Add(CreateSingleLineRun(edge, config));
                    }
                    totalUnpaired += layerEdges.Count;
                    continue;
                }

                outcome.PairedModeUsed = true;
                HashSet<int> used = new HashSet<int>();
                for (int i = 0; i < layerEdges.Count; i++)
                {
                    if (used.Contains(i))
                    {
                        continue;
                    }
                    int j = partner[i];
                    if (j < 0 || used.Contains(j))
                    {
                        RawRun lonely = CreateSingleLineRun(layerEdges[i], config);
                        lonely.Confidence = Math.Min(lonely.Confidence, 0.35);
                        lonely.AddFlag(SegmentFlags.NoMatingEdge);
                        lonely.AddFlag(SegmentFlags.LowConfidence);
                        CopyEdgeFlags(lonely, layerEdges[i]);
                        runs.Add(lonely);
                        used.Add(i);
                        totalUnpaired++;
                        continue;
                    }

                    RawRun centre = CreatePairedRun(layerEdges[i], layerEdges[j], config);
                    if (centre == null)
                    {
                        RawRun fallback = CreateSingleLineRun(layerEdges[i], config);
                        fallback.Confidence = Math.Min(fallback.Confidence, 0.4);
                        fallback.AddFlag(SegmentFlags.NoMatingEdge);
                        CopyEdgeFlags(fallback, layerEdges[i]);
                        runs.Add(fallback);
                    }
                    else
                    {
                        runs.Add(centre);
                        totalPaired += 2;
                    }
                    used.Add(i);
                    used.Add(j);
                }
            }

            outcome.Runs = runs;
            outcome.PairedEdgeCount = totalPaired;
            outcome.UnpairedEdgeCount = totalUnpaired;
            return outcome;
        }

        /// <summary>
        /// Angle-bucketed sweep-and-prune pairing of parallel edges (greedy nearest-first).
        /// Scales cleanly past 4 000 edges so whole-DWG geometry-first detection works without
        /// hitting an O(n^2) wall. Returns the number of edges that found a partner.
        /// </summary>
        private static int AssignPartners(List<Edge> edges, ToleranceOptions tol, List<int> partner)
        {
            const int MaxCandidates = 250000;
            const double MinEdgeToPairMm = 50.0;

            int n = edges.Count;
            if (n < 2)
            {
                return 0;
            }

            double maxPairWidthFeet = TracePoint.MmToFeet(tol.MaxPairWidthMm);
            double cushionFeet = maxPairWidthFeet * 0.05;
            double minBucketDeg = Math.Max(1.5, tol.ParallelAngleDeg);
            int numBuckets = Math.Max(1, Math.Min(60, (int)Math.Floor(180.0 / minBucketDeg)));
            double bucketDeg = 180.0 / numBuckets;

            List<BucketEntry>[] buckets = new List<BucketEntry>[numBuckets];
            double[] cosB = new double[numBuckets];
            double[] sinB = new double[numBuckets];
            for (int b = 0; b < numBuckets; b++)
            {
                buckets[b] = new List<BucketEntry>();
                double rad = (b + 0.5) * bucketDeg * Math.PI / 180.0;
                cosB[b] = Math.Cos(rad);
                sinB[b] = Math.Sin(rad);
            }

            TracePoint[] dirs = new TracePoint[n];
            double[] lensFeet = new double[n];
            for (int i = 0; i < n; i++)
            {
                Edge e = edges[i];
                if (e.ClosedLoop)
                {
                    continue;
                }
                double lenFeet = e.LengthFeet;
                if (lenFeet * TracePoint.MmPerFoot < MinEdgeToPairMm)
                {
                    continue;
                }
                TracePoint dir = e.Direction;
                if (dir.X == 0 && dir.Y == 0)
                {
                    continue;
                }
                dirs[i] = dir;
                lensFeet[i] = lenFeet;

                double angleDeg = Math.Atan2(dir.Y, dir.X) * 180.0 / Math.PI;
                if (angleDeg < 0) angleDeg += 180.0;
                if (angleDeg >= 180.0) angleDeg -= 180.0;

                int primary = (int)Math.Floor(angleDeg / bucketDeg);
                if (primary < 0) primary = 0;
                if (primary >= numBuckets) primary = numBuckets - 1;

                AddToBucket(buckets[primary], i, e, cosB[primary], sinB[primary]);
                if (numBuckets > 1)
                {
                    int next = (primary + 1) % numBuckets;
                    AddToBucket(buckets[next], i, e, cosB[next], sinB[next]);
                }
            }

            List<Candidate> candidates = new List<Candidate>();
            HashSet<long> seenPairs = new HashSet<long>();
            bool hitCap = false;

            for (int b = 0; b < numBuckets && !hitCap; b++)
            {
                List<BucketEntry> list = buckets[b];
                if (list.Count < 2)
                {
                    continue;
                }
                list.Sort(delegate(BucketEntry x, BucketEntry y) { return x.PMin.CompareTo(y.PMin); });

                for (int ii = 0; ii < list.Count && !hitCap; ii++)
                {
                    BucketEntry ea = list[ii];
                    int i = ea.Index;
                    Edge a = edges[i];
                    TracePoint dirA = dirs[i];
                    double lenAFeet = lensFeet[i];
                    double pLimit = ea.PMax + maxPairWidthFeet;

                    for (int jj = ii + 1; jj < list.Count; jj++)
                    {
                        BucketEntry eb = list[jj];
                        if (eb.PMin > pLimit)
                        {
                            break;
                        }
                        if (Math.Min(ea.TMax, eb.TMax) + cushionFeet < Math.Max(ea.TMin, eb.TMin))
                        {
                            continue;
                        }

                        int j = eb.Index;
                        if (i == j)
                        {
                            continue;
                        }
                        int lo = i < j ? i : j;
                        int hi = i < j ? j : i;
                        long pairKey = ((long)lo << 32) | (uint)hi;
                        if (!seenPairs.Add(pairKey))
                        {
                            continue;
                        }

                        Edge edgeB = edges[j];
                        TracePoint dirB = dirs[j];
                        if (GeometryMath.AngleBetweenLinesDeg(dirA, dirB) > tol.ParallelAngleDeg)
                        {
                            continue;
                        }

                        double dA = GeometryMath.SignedDistance(a.A, dirA, edgeB.A);
                        double dB = GeometryMath.SignedDistance(a.A, dirA, edgeB.B);
                        double distMm = Math.Abs(dA) * TracePoint.MmPerFoot;
                        if (distMm < tol.MinPairWidthMm || distMm > tol.MaxPairWidthMm)
                        {
                            continue;
                        }

                        double minLengthFeet = Math.Min(lenAFeet, lensFeet[j]);
                        if (minLengthFeet <= 0)
                        {
                            continue;
                        }

                        // Both ends of b must sit the same distance from a: parallel, not converging.
                        double skewMm = Math.Abs(Math.Abs(dA) - Math.Abs(dB)) * TracePoint.MmPerFoot;
                        double allowedSkewMm = Math.Max(50.0, minLengthFeet * TracePoint.MmPerFoot * 0.08);
                        if (skewMm > allowedSkewMm)
                        {
                            continue;
                        }

                        double overlapFeet = GeometryMath.Overlap(a.A, a.B, edgeB.A, edgeB.B, dirA);
                        double overlapRatio = overlapFeet / minLengthFeet;
                        if (overlapRatio < tol.MinPairOverlapRatio)
                        {
                            continue;
                        }

                        bool sameLayer = string.Equals(a.Layer ?? "", edgeB.Layer ?? "", StringComparison.OrdinalIgnoreCase);
                        candidates.Add(new Candidate { I = lo, J = hi, DistanceMm = distMm, OverlapRatio = overlapRatio, SameLayer = sameLayer });
                        if (candidates.Count >= MaxCandidates)
                        {
                            hitCap = true;
                            break;
                        }
                    }
                }
            }

            candidates.Sort(delegate(Candidate x, Candidate y)
            {
                // Prefer same-layer pairs over cross-layer pairs when widths are close, so a duct
                // edge on one layer never accidentally pairs with an adjacent wall edge on another.
                if (x.SameLayer != y.SameLayer && Math.Abs(x.DistanceMm - y.DistanceMm) <= 60.0)
                {
                    return x.SameLayer ? -1 : 1;
                }
                int byDistance = x.DistanceMm.CompareTo(y.DistanceMm);
                if (byDistance != 0)
                {
                    return byDistance;
                }
                return y.OverlapRatio.CompareTo(x.OverlapRatio);
            });

            HashSet<int> taken = new HashSet<int>();
            int paired = 0;
            foreach (Candidate candidate in candidates)
            {
                if (taken.Contains(candidate.I) || taken.Contains(candidate.J))
                {
                    continue;
                }
                taken.Add(candidate.I);
                taken.Add(candidate.J);
                partner[candidate.I] = candidate.J;
                partner[candidate.J] = candidate.I;
                paired += 2;
            }
            return paired;
        }

        private static void AddToBucket(List<BucketEntry> bucket, int index, Edge edge, double cos, double sin)
        {
            double nx = -sin;
            double ny = cos;
            double p0 = edge.A.X * nx + edge.A.Y * ny;
            double p1 = edge.B.X * nx + edge.B.Y * ny;
            double t0 = edge.A.X * cos + edge.A.Y * sin;
            double t1 = edge.B.X * cos + edge.B.Y * sin;
            bucket.Add(new BucketEntry
            {
                Index = index,
                PMin = p0 < p1 ? p0 : p1,
                PMax = p0 > p1 ? p0 : p1,
                TMin = t0 < t1 ? t0 : t1,
                TMax = t0 > t1 ? t0 : t1
            });
        }

        private struct BucketEntry
        {
            public int Index;
            public double PMin;
            public double PMax;
            public double TMin;
            public double TMax;
        }

        private static RawRun CreatePairedRun(Edge a, Edge b, FlowTraceConfig config)
        {
            return CreatePairedRun(a, b, config, true);
        }

        private static RawRun CreatePairedRun(Edge a, Edge b, FlowTraceConfig config, bool applyLayerSize)
        {
            TracePoint dir = a.Direction;
            if (dir.X == 0 && dir.Y == 0)
            {
                return null;
            }
            TracePoint normal = GeometryMath.Perpendicular(dir);
            double signed = (GeometryMath.SignedDistance(a.A, dir, b.A) + GeometryMath.SignedDistance(a.A, dir, b.B)) / 2.0;
            double widthMm = Math.Abs(signed) * TracePoint.MmPerFoot;

            double lenA = a.LengthFeet;
            double tB0 = GeometryMath.Projection(a.A, dir, b.A);
            double tB1 = GeometryMath.Projection(a.A, dir, b.B);
            double tMin = Math.Max(0, Math.Min(tB0, tB1));
            double tMax = Math.Min(lenA, Math.Max(tB0, tB1));
            if (tMax - tMin <= 0)
            {
                return null;
            }

            double offset = signed / 2.0;
            TracePoint shift = new TracePoint(dir.X * tMin + normal.X * offset, dir.Y * tMin + normal.Y * offset, 0);
            TracePoint endShift = new TracePoint(dir.X * tMax + normal.X * offset, dir.Y * tMax + normal.Y * offset, 0);

            double lenBMm = GeometryMath.LengthMm2D(b.A, b.B);
            double minLengthFeet = Math.Min(lenA, lenBMm / TracePoint.MmPerFoot);
            double overlapRatio = minLengthFeet <= 0 ? 0 : GeometryMath.Overlap(a.A, a.B, b.A, b.B, dir) / minLengthFeet;

            RawRun run = new RawRun
            {
                A = a.A + shift,
                B = a.A + endShift,
                Layer = a.Layer,
                System = a.System,
                Origin = "paired-edges",
                Confidence = Math.Min(0.9, 0.55 + 0.35 * overlapRatio),
                SourceEdges = new List<RawEdgePair>
                {
                    new RawEdgePair
                    {
                        A0 = a.A,
                        A1 = a.B,
                        LayerA = a.Layer,
                        B0 = b.A,
                        B1 = b.B,
                        LayerB = b.Layer
                    }
                }
            };

            double roundedWidth = Math.Round(widthMm / 5.0) * 5.0;
            run.WidthMm = roundedWidth;
            run.Shape = DuctShape.Rectangular;
            run.SizeText = "paired edges";
            run.SizeSource = SizeSources.Geometry;

            CopyEdgeFlags(run, a);
            if (applyLayerSize)
            {
                ApplySize(run, string.IsNullOrEmpty(a.FixedSize) ? b.FixedSize : a.FixedSize, roundedWidth);
            }
            return run;
        }

        private static void CopyEdgeFlags(RawRun run, Edge edge)
        {
            if (run == null || edge == null || edge.Flags == null)
            {
                return;
            }
            foreach (string flag in edge.Flags)
            {
                run.AddFlag(flag);
            }
        }

        private static RawRun CreateSingleLineRun(Edge edge, FlowTraceConfig config)
        {
            RawRun run = new RawRun
            {
                A = edge.A,
                B = edge.B,
                Layer = edge.Layer,
                System = edge.System,
                Origin = "centre-line",
                Confidence = 0.85
            };
            if (edge.ClosedLoop)
            {
                run.AddFlag("closed outline");
            }
            CopyEdgeFlags(run, edge);
            ApplySize(run, edge.FixedSize, null);
            return run;
        }

        /// <summary>Size comes from the fixed layer size, else from a size embedded in the layer name.</summary>
        private static void ApplySize(RawRun run, string fixedSize, double? pairedWidthMm)
        {
            string text = string.IsNullOrWhiteSpace(fixedSize) ? run.Layer : fixedSize;
            string source = string.IsNullOrWhiteSpace(fixedSize) ? SizeSources.Layer : SizeSources.Rule;
            SizeParser.SizeResult size = SizeParser.Parse(text, run.System.IsPipe());
            if (size.IsEmpty)
            {
                return;
            }

            if (run.System.IsPipe())
            {
                run.Shape = DuctShape.Round;
                run.DiameterMm = size.DiameterMm ?? size.WidthMm;
                run.SizeText = size.Text;
                run.SizeSource = source;
                return;
            }

            if (pairedWidthMm.HasValue)
            {
                // Geometry wins for ducts drawn as paired edges; only flag a disagreement.
                if (size.WidthMm.HasValue && Math.Abs(size.WidthMm.Value - pairedWidthMm.Value) > 60)
                {
                    run.AddFlag(SegmentFlags.SizeConflict);
                    run.SizeText = "paired edges (" + size.WidthMm.Value + "x" + size.HeightMm.Value + " on layer)";
                }
                if (size.HeightMm.HasValue)
                {
                    run.HeightMm = size.HeightMm;
                }
                return;
            }

            if (size.WidthMm.HasValue && size.HeightMm.HasValue)
            {
                run.WidthMm = size.WidthMm;
                run.HeightMm = size.HeightMm;
                run.Shape = DuctShape.Rectangular;
                run.SizeText = size.Text;
                run.SizeSource = source;
                return;
            }
            if (size.DiameterMm.HasValue)
            {
                run.Shape = DuctShape.Round;
                run.DiameterMm = size.DiameterMm;
                run.SizeText = size.Text;
                run.SizeSource = source;
            }
        }

        private sealed class Candidate
        {
            public int I;
            public int J;
            public double DistanceMm;
            public double OverlapRatio;
            public bool SameLayer;
        }
    }
}
