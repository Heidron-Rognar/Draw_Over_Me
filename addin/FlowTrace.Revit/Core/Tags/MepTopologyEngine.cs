using System;
using System.Collections.Generic;
using System.Globalization;
using FlowTrace.Core.Config;
using FlowTrace.Core.Geometry;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Tags
{
    /// <summary>Summary counters produced by MepTopologyEngine.Analyze.</summary>
    public sealed class TopologyReport
    {
        public int ConcentricElbows { get; set; }
        public int ElbowAnchoredRuns { get; set; }
        public int DuctReducers { get; set; }
        public int DuctBlockHits { get; set; }
        public int PipeBlockHits { get; set; }
        public int ArchBlockHits { get; set; }
        public int DoorSwingsFound { get; set; }
        public int DoorLeavesRejected { get; set; }
        public int ColumnStubsFlagged { get; set; }
        public int NetworkRunsBoosted { get; set; }
        public int LearnedMemoryHits { get; set; }
    }

    /// <summary>
    /// Pure-C# engineering topology, block-anchor, and explainable duct-vs-wall scoring engine.
    /// Runs offline inside Revit with zero extra packages:
    ///  1. Detects concentric duct elbow arcs, tapered duct reducers, door-swing arcs, and
    ///     column-like square stubs.
    ///  2. Uses classified INSERT block names (diffusers, VCD, VAV, FCU, valves, strainers vs
    ///     doors, toilets, furniture, columns) to anchor real HVAC runs and demote arch runs.
    ///  3. Scores every run 0..100 with a human-readable HvacReason breakdown.
    /// </summary>
    public static class MepTopologyEngine
    {
        private const double CellFeet = 2000.0 / TracePoint.MmPerFoot;

        private sealed class ScoreState
        {
            public int Score;
            public List<string> Reasons = new List<string>();
            public List<string> Features = new List<string>();
            public List<string> NearbyBlocks = new List<string>();
            public bool HasFittingOrBlock;

            public void Adjust(int delta, string reason, string featureKey = null)
            {
                Score += delta;
                if (!string.IsNullOrEmpty(reason))
                {
                    Reasons.Add((delta >= 0 ? "+" : "") + delta.ToString(CultureInfo.InvariantCulture) + " " + reason);
                }
                AddFeature(featureKey);
            }

            public void AddFeature(string featureKey)
            {
                if (!string.IsNullOrEmpty(featureKey) && !Features.Contains(featureKey))
                {
                    Features.Add(featureKey);
                }
            }

            public void AddBlock(string blockName)
            {
                if (string.IsNullOrWhiteSpace(blockName) || NearbyBlocks.Count >= 8)
                {
                    return;
                }
                string clean = blockName.Trim();
                if (!clean.StartsWith("*", StringComparison.Ordinal) && !NearbyBlocks.Contains(clean))
                {
                    NearbyBlocks.Add(clean);
                }
            }
        }

        private sealed class MappedArc
        {
            public double Cx;
            public double Cy;
            public double RadiusMm;
            public double StartDeg;
            public double EndDeg;
            public double SweepDeg;
            public string Layer;
            public bool UsedAsElbow;
        }

        private sealed class ElbowInfo
        {
            public TracePoint EndA;
            public TracePoint EndB;
            public double WidthMm;
        }

        private sealed class SlantedLine
        {
            public TracePoint A;
            public TracePoint B;
            public TracePoint Mid;
            public TracePoint Dir;
            public double LenMm;
        }

        /// <summary>
        /// Classifies a CAD INSERT block name into "duct-fitting", "pipe-fitting", "arch-block",
        /// or "" (unknown). Uses delimited whole-token matching to avoid false hits.
        /// </summary>
        public static string ClassifyBlockName(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName))
            {
                return "";
            }
            string upper = rawName.Trim().ToUpperInvariant();
            if (upper.StartsWith("*U", StringComparison.Ordinal))
            {
                // Anonymous dynamic block name carries no reliable semantic meaning.
                return "";
            }
            string[] tokens = upper.Split(new[] { '-', '_', ' ', '.', '/', '\\', '$', '|', '(', ')' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string token in tokens)
            {
                switch (token)
                {
                    case "DIFF":
                    case "DIFFUSER":
                    case "DIFFUSERS":
                    case "GRILLE":
                    case "GRILL":
                    case "REGISTER":
                    case "LOUVER":
                    case "LOUVRE":
                    case "VCD":
                    case "VD":
                    case "FD":
                    case "MSD":
                    case "SMFD":
                    case "MD":
                    case "DAMPER":
                    case "VAV":
                    case "FCU":
                    case "AHU":
                    case "FAU":
                    case "PAU":
                    case "HRV":
                    case "ERV":
                    case "RAF":
                    case "PLENUM":
                    case "ATTEN":
                    case "ATTENUATOR":
                    case "SILENCER":
                    case "DUCT":
                    case "SADDLE":
                    case "BOOT":
                        return "duct-fitting";

                    case "VALVE":
                    case "GV":
                    case "BV":
                    case "BFV":
                    case "CHV":
                    case "NRV":
                    case "PRV":
                    case "PICV":
                    case "DRV":
                    case "MOV":
                    case "STRAINER":
                    case "YSTR":
                    case "PUMP":
                    case "CHWP":
                    case "CHILLER":
                    case "GAUGE":
                    case "THERM":
                    case "THERMOMETER":
                    case "FLANGE":
                    case "PIPE":
                        return "pipe-fitting";

                    case "DOOR":
                    case "DOORS":
                    case "WINDOW":
                    case "WINDOWS":
                    case "FURN":
                    case "FURNITURE":
                    case "CHAIR":
                    case "DESK":
                    case "TABLE":
                    case "BED":
                    case "SOFA":
                    case "TOILET":
                    case "WC":
                    case "SINK":
                    case "LAV":
                    case "BASIN":
                    case "URINAL":
                    case "SHOWER":
                    case "TUB":
                    case "TREE":
                    case "PLANT":
                    case "CAR":
                    case "STAIR":
                    case "STAIRS":
                    case "ELEVATOR":
                    case "LIFT":
                    case "COL":
                    case "COLUMN":
                    case "GRID":
                    case "TITLE":
                    case "TITLEBLOCK":
                    case "STAMP":
                    case "LOGO":
                    case "NORTH":
                        return "arch-block";
                }
            }
            if (upper.IndexOf("DIFFUSER", StringComparison.Ordinal) >= 0
                || upper.IndexOf("DAMPER", StringComparison.Ordinal) >= 0
                || upper.IndexOf("GRILLE", StringComparison.Ordinal) >= 0)
            {
                return "duct-fitting";
            }
            if (upper.IndexOf("VALVE", StringComparison.Ordinal) >= 0
                || upper.IndexOf("STRAINER", StringComparison.Ordinal) >= 0
                || upper.IndexOf("CHWP", StringComparison.Ordinal) >= 0)
            {
                return "pipe-fitting";
            }
            return "";
        }

        /// <summary>
        /// Pre-tag analysis pass: detects concentric duct elbows, door-swing arcs, tapered duct
        /// reducers, HVAC/arch block anchors, column-like stubs, and connected run networks.
        /// Updates CadSegment.IsArchBackground, HvacScore, and HvacReason.
        /// </summary>
        public static TopologyReport Analyze(
            IList<CadSegment> segments,
            LabelSet labels,
            Func<double, double, TracePoint> pointMapper,
            FlowTraceConfig config,
            LearningMemory memory = null)
        {
            TopologyReport report = new TopologyReport();
            if (segments == null || segments.Count == 0)
            {
                return report;
            }

            if (memory == null)
            {
                memory = LearningStore.Load();
            }

            ToleranceOptions tol = (config == null ? null : config.Tolerances) ?? new ToleranceOptions();
            ScoreState[] states = new ScoreState[segments.Count];
            for (int i = 0; i < segments.Count; i++)
            {
                CadSegment seg = segments[i];
                ScoreState st = new ScoreState();
                if (seg != null)
                {
                    bool isPaired = string.Equals(seg.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase);
                    st.Score = isPaired ? 50 : 45;
                    st.Reasons.Add(isPaired ? "50 paired edges" : "45 single line");
                    st.AddFeature(isPaired ? "paired_edges" : "single_line");
                    if (seg.IsArchBackground)
                    {
                        st.Adjust(-35, "hatch/halftone bg", "arch_bg");
                    }
                    if (CenterlineBuilder.ContainsHvacHint((seg.Layer ?? "").ToUpperInvariant()))
                    {
                        st.Adjust(15, "HVAC layer cue", "hvac_layer_cue");
                    }
                    if (!isPaired && DwgCompanionEngine.IsCenterLineType(seg.LineTypeName))
                    {
                        st.Adjust(15, "CENTER linetype", "center_linetype");
                    }
                    if (isPaired && seg.WidthMm.HasValue && seg.WidthMm.Value >= 100.0
                        && Math.Abs(seg.WidthMm.Value % 50.0) <= 5.0)
                    {
                        st.Adjust(5, "std width", "std_width");
                    }
                }
                states[i] = st;
            }

            // Build endpoint/segment spatial grid once for fast neighborhood checks.
            Dictionary<long, List<int>> segGrid = BuildSegmentGrid(segments);

            // 1. Arcs -> concentric duct elbows & door-swing leaf rejection.
            if (labels != null && labels.Arcs != null && labels.Arcs.Count > 0 && pointMapper != null)
            {
                AnalyzeArcs(segments, segGrid, labels.Arcs, pointMapper, tol, states, report);
            }

            // 2. Tapered duct reducers (two collinear paired ducts of different width + 2 slanted lines).
            if (labels != null && labels.LineSemantics != null && labels.LineSemantics.Count > 0 && pointMapper != null)
            {
                AnalyzeReducers(segments, segGrid, labels.LineSemantics, pointMapper, states, report);
            }

            // 3. Classified HVAC / architectural INSERT block anchors.
            if (labels != null && labels.BlockRefs != null && labels.BlockRefs.Count > 0 && pointMapper != null)
            {
                AnalyzeBlocks(segments, segGrid, labels.BlockRefs, pointMapper, states, report);
            }

            // 4. Connected run-network length & isolated stub / square-column rejection.
            AnalyzeConnectivityAndStubs(segments, states, report);

            // Write initial scores back to segments (with learned layer/block/feature adjustments).
            for (int i = 0; i < segments.Count; i++)
            {
                CadSegment seg = segments[i];
                if (seg == null)
                {
                    continue;
                }
                ScoreState st = states[i];
                bool appliedMemory = false;

                int layerDelta = LearningStore.ComputeLayerDelta(memory, seg.Layer);
                if (layerDelta != 0)
                {
                    st.Adjust(layerDelta, "learned layer");
                    appliedMemory = true;
                }

                int bestBlockDelta = 0;
                string bestBlockName = "";
                foreach (string bName in st.NearbyBlocks)
                {
                    int bDelta = LearningStore.ComputeBlockDelta(memory, bName);
                    if (Math.Abs(bDelta) > Math.Abs(bestBlockDelta))
                    {
                        bestBlockDelta = bDelta;
                        bestBlockName = bName;
                    }
                }
                if (bestBlockDelta != 0)
                {
                    st.Adjust(bestBlockDelta, "learned block '" + ShortName(bestBlockName) + "'");
                    appliedMemory = true;
                }

                int weightDelta = LearningStore.ComputeFeatureDelta(memory, st.Features);
                if (weightDelta != 0)
                {
                    st.Adjust(weightDelta, "learned weights");
                    appliedMemory = true;
                }

                if (appliedMemory)
                {
                    report.LearnedMemoryHits++;
                }

                seg.HvacFeatures = st.Features;
                seg.NearbyBlocks = st.NearbyBlocks;
                seg.HvacScore = ClampScore(st.Score);
                seg.HvacReason = string.Join(" | ", st.Reasons.ToArray());
            }

            return report;
        }

        /// <summary>
        /// Adds post-tag evidence (leader arrow pin, system from tag, propagated tag) and runs
        /// two-pass in-drawing style calibration. Returns count of runs boosted by drawing style.
        /// </summary>
        public static int FinalizeTagScores(IList<CadSegment> segments)
        {
            if (segments == null)
            {
                return 0;
            }
            foreach (CadSegment seg in segments)
            {
                if (seg == null)
                {
                    continue;
                }
                int score = seg.HvacScore >= 0 ? seg.HvacScore : (string.Equals(seg.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase) ? 50 : 45);
                List<string> notes = new List<string>();
                if (!string.IsNullOrEmpty(seg.HvacReason))
                {
                    notes.Add(seg.HvacReason);
                }

                if (seg.HasFlag(SegmentFlags.SizeByLeaderArrow))
                {
                    score += 35;
                    notes.Add("+35 leader arrow");
                    seg.IsArchBackground = false;
                }
                else if (seg.HasFlag(SegmentFlags.SizeFromTag) || seg.HasFlag(SegmentFlags.SizeByLeader))
                {
                    score += 20;
                    notes.Add("+20 size tag");
                }

                if (seg.HasFlag(SegmentFlags.SystemFromTag))
                {
                    score += 30;
                    notes.Add("+30 system from tag");
                    seg.IsArchBackground = false;
                }
                else if (seg.HasFlag(SegmentFlags.TagPropagated))
                {
                    score += 15;
                    notes.Add("+15 propagated tag");
                }

                seg.HvacScore = ClampScore(score);
                seg.HvacReason = string.Join(" | ", notes.ToArray());
            }

            return LearningStore.CalibrateDrawingStyle(segments);
        }

        // ------------------------------------------------------------------ 1. Arcs (elbows vs doors)

        private static void AnalyzeArcs(
            IList<CadSegment> segments,
            Dictionary<long, List<int>> segGrid,
            List<CadArcMeta> rawArcs,
            Func<double, double, TracePoint> pointMapper,
            ToleranceOptions tol,
            ScoreState[] states,
            TopologyReport report)
        {
            List<MappedArc> arcs = new List<MappedArc>(rawArcs.Count);
            Dictionary<long, List<int>> arcGrid = new Dictionary<long, List<int>>();

            foreach (CadArcMeta raw in rawArcs)
            {
                if (raw == null || raw.RadiusMm < 40.0 || raw.RadiusMm > 4000.0)
                {
                    continue;
                }
                TracePoint c = pointMapper(raw.CenterXMm, raw.CenterYMm);
                TracePoint edge = pointMapper(raw.CenterXMm + raw.RadiusMm, raw.CenterYMm);
                double rMm = GeometryMath.LengthMm2D(c, edge);
                if (rMm < 40.0 || rMm > 4000.0)
                {
                    continue;
                }
                double sweep = NormalizeSweepDeg(raw.StartAngleDeg, raw.EndAngleDeg);
                if (sweep < 25.0 || sweep > 160.0)
                {
                    continue;
                }
                int idx = arcs.Count;
                arcs.Add(new MappedArc
                {
                    Cx = c.X,
                    Cy = c.Y,
                    RadiusMm = rMm,
                    StartDeg = NormalizeAngle360(raw.StartAngleDeg),
                    EndDeg = NormalizeAngle360(raw.EndAngleDeg),
                    SweepDeg = sweep,
                    Layer = raw.Layer ?? ""
                });
                AddInt(arcGrid, CellKeyFeet(c.X, c.Y), idx);
            }

            // Detect concentric duct elbow pairs.
            List<ElbowInfo> elbows = new List<ElbowInfo>();
            for (int i = 0; i < arcs.Count; i++)
            {
                MappedArc a = arcs[i];
                if (a.UsedAsElbow)
                {
                    continue;
                }
                int cx = CellCoordFeet(a.Cx);
                int cy = CellCoordFeet(a.Cy);
                for (int dx = -1; dx <= 1 && !a.UsedAsElbow; dx++)
                {
                    for (int dy = -1; dy <= 1 && !a.UsedAsElbow; dy++)
                    {
                        List<int> bucket;
                        if (!arcGrid.TryGetValue(Pack(cx + dx, cy + dy), out bucket))
                        {
                            continue;
                        }
                        foreach (int j in bucket)
                        {
                            if (j <= i)
                            {
                                continue;
                            }
                            MappedArc b = arcs[j];
                            if (b.UsedAsElbow)
                            {
                                continue;
                            }
                            double rOuter = Math.Max(a.RadiusMm, b.RadiusMm);
                            double rInner = Math.Min(a.RadiusMm, b.RadiusMm);
                            double gapMm = rOuter - rInner;
                            if (gapMm < tol.MinPairWidthMm || gapMm > tol.MaxPairWidthMm)
                            {
                                continue;
                            }
                            double centerDistMm = Math.Sqrt((a.Cx - b.Cx) * (a.Cx - b.Cx) + (a.Cy - b.Cy) * (a.Cy - b.Cy)) * TracePoint.MmPerFoot;
                            if (centerDistMm > Math.Max(60.0, rOuter * 0.12))
                            {
                                continue;
                            }
                            if (Math.Abs(a.SweepDeg - b.SweepDeg) > 20.0)
                            {
                                continue;
                            }
                            double angleDiffStart = CircularDiffDeg(a.StartDeg, b.StartDeg);
                            double angleDiffEnd = CircularDiffDeg(a.EndDeg, b.EndDeg);
                            if (angleDiffStart > 20.0 && angleDiffEnd > 20.0)
                            {
                                continue;
                            }

                            a.UsedAsElbow = true;
                            b.UsedAsElbow = true;
                            double rMidFt = TracePoint.MmToFeet((rOuter + rInner) * 0.5);
                            double mx = (a.Cx + b.Cx) * 0.5;
                            double my = (a.Cy + b.Cy) * 0.5;
                            double sRad = a.StartDeg * Math.PI / 180.0;
                            double eRad = a.EndDeg * Math.PI / 180.0;
                            elbows.Add(new ElbowInfo
                            {
                                EndA = new TracePoint(mx + Math.Cos(sRad) * rMidFt, my + Math.Sin(sRad) * rMidFt, 0),
                                EndB = new TracePoint(mx + Math.Cos(eRad) * rMidFt, my + Math.Sin(eRad) * rMidFt, 0),
                                WidthMm = gapMm
                            });
                            break;
                        }
                    }
                }
            }

            report.ConcentricElbows = elbows.Count;
            HashSet<int> elbowBoosted = new HashSet<int>();
            foreach (ElbowInfo elbow in elbows)
            {
                BoostSegmentsNearElbow(segments, segGrid, elbow.EndA, elbow.WidthMm, states, elbowBoosted);
                BoostSegmentsNearElbow(segments, segGrid, elbow.EndB, elbow.WidthMm, states, elbowBoosted);
            }
            report.ElbowAnchoredRuns = elbowBoosted.Count;

            // Unpaired single arcs of door radius (500..1350 mm, 65..115 deg sweep) -> reject door leaves.
            foreach (MappedArc arc in arcs)
            {
                if (arc.UsedAsElbow)
                {
                    continue;
                }
                if (arc.RadiusMm < 500.0 || arc.RadiusMm > 1350.0 || arc.SweepDeg < 65.0 || arc.SweepDeg > 115.0)
                {
                    continue;
                }
                double rFt = TracePoint.MmToFeet(arc.RadiusMm);
                TracePoint center = new TracePoint(arc.Cx, arc.Cy, 0);
                double sRad = arc.StartDeg * Math.PI / 180.0;
                double eRad = arc.EndDeg * Math.PI / 180.0;
                TracePoint pStart = new TracePoint(arc.Cx + Math.Cos(sRad) * rFt, arc.Cy + Math.Sin(sRad) * rFt, 0);
                TracePoint pEnd = new TracePoint(arc.Cx + Math.Cos(eRad) * rFt, arc.Cy + Math.Sin(eRad) * rFt, 0);

                bool foundLeaf = false;
                foreach (int sIdx in QuerySegments(segGrid, center.X, center.Y, 1))
                {
                    CadSegment seg = segments[sIdx];
                    if (seg == null || !string.Equals(seg.Origin, "centre-line", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (CenterlineBuilder.ContainsHvacHint((seg.Layer ?? "").ToUpperInvariant()))
                    {
                        continue;
                    }
                    double len = seg.LengthMm;
                    if (len < arc.RadiusMm * 0.70 || len > arc.RadiusMm * 1.35)
                    {
                        continue;
                    }
                    bool hingesAtCenter = seg.Start.DistanceMm2D(center) <= 120.0 || seg.End.DistanceMm2D(center) <= 120.0;
                    bool tipsAtArc = seg.Start.DistanceMm2D(pStart) <= 150.0 || seg.End.DistanceMm2D(pStart) <= 150.0
                        || seg.Start.DistanceMm2D(pEnd) <= 150.0 || seg.End.DistanceMm2D(pEnd) <= 150.0;
                    if (hingesAtCenter && tipsAtArc)
                    {
                        if (!seg.IsArchBackground)
                        {
                            seg.IsArchBackground = true;
                            states[sIdx].Adjust(-40, "door-swing leaf", "door_leaf");
                            report.DoorLeavesRejected++;
                        }
                        foundLeaf = true;
                    }
                }
                if (foundLeaf)
                {
                    report.DoorSwingsFound++;
                }
            }
        }

        private static void BoostSegmentsNearElbow(
            IList<CadSegment> segments,
            Dictionary<long, List<int>> segGrid,
            TracePoint pt,
            double elbowWidthMm,
            ScoreState[] states,
            HashSet<int> boosted)
        {
            foreach (int idx in QuerySegments(segGrid, pt.X, pt.Y, 1))
            {
                if (boosted.Contains(idx))
                {
                    continue;
                }
                CadSegment seg = segments[idx];
                if (seg == null || !string.Equals(seg.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                double tolMm = Math.Max(260.0, elbowWidthMm * 0.6);
                if (seg.Start.DistanceMm2D(pt) > tolMm && seg.End.DistanceMm2D(pt) > tolMm)
                {
                    continue;
                }
                if (seg.WidthMm.HasValue && Math.Abs(seg.WidthMm.Value - elbowWidthMm) > Math.Max(60.0, elbowWidthMm * 0.25))
                {
                    continue;
                }
                states[idx].Adjust(25, "concentric elbow", "concentric_elbow");
                states[idx].HasFittingOrBlock = true;
                boosted.Add(idx);
            }
        }

        // ------------------------------------------------------------------ 2. Reducers

        private static void AnalyzeReducers(
            IList<CadSegment> segments,
            Dictionary<long, List<int>> segGrid,
            List<CadLineMeta> rawLines,
            Func<double, double, TracePoint> pointMapper,
            ScoreState[] states,
            TopologyReport report)
        {
            // Keep short slanted connector lines (100..2200 mm) in a spatial grid.
            Dictionary<long, List<SlantedLine>> slantedGrid = new Dictionary<long, List<SlantedLine>>();
            int slantedCount = 0;
            foreach (CadLineMeta raw in rawLines)
            {
                if (raw == null || slantedCount >= 50000)
                {
                    continue;
                }
                TracePoint p1 = pointMapper(raw.X1Mm, raw.Y1Mm);
                TracePoint p2 = pointMapper(raw.X2Mm, raw.Y2Mm);
                double lenMm = GeometryMath.LengthMm2D(p1, p2);
                if (lenMm < 80.0 || lenMm > 2200.0)
                {
                    continue;
                }
                SlantedLine sl = new SlantedLine
                {
                    A = p1,
                    B = p2,
                    Mid = GeometryMath.Midpoint(p1, p2),
                    Dir = GeometryMath.Direction(p1, p2),
                    LenMm = lenMm
                };
                List<SlantedLine> bucket;
                long key = CellKeyFeet(sl.Mid.X, sl.Mid.Y);
                if (!slantedGrid.TryGetValue(key, out bucket))
                {
                    bucket = new List<SlantedLine>();
                    slantedGrid[key] = bucket;
                }
                bucket.Add(sl);
                slantedCount++;
            }

            if (slantedCount < 2)
            {
                return;
            }

            HashSet<long> checkedPairs = new HashSet<long>();
            for (int i = 0; i < segments.Count; i++)
            {
                CadSegment a = segments[i];
                if (a == null || !string.Equals(a.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase)
                    || !a.WidthMm.HasValue || a.WidthMm.Value <= 0)
                {
                    continue;
                }
                TracePoint dirA = GeometryMath.Direction(a.Start, a.End);
                foreach (int j in QuerySegments(segGrid, (a.Start.X + a.End.X) * 0.5, (a.Start.Y + a.End.Y) * 0.5, 1))
                {
                    if (j <= i)
                    {
                        continue;
                    }
                    long key = ((long)i << 32) | (uint)j;
                    if (!checkedPairs.Add(key))
                    {
                        continue;
                    }
                    CadSegment b = segments[j];
                    if (b == null || !string.Equals(b.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase)
                        || !b.WidthMm.HasValue || b.WidthMm.Value <= 0)
                    {
                        continue;
                    }
                    double dw = Math.Abs(a.WidthMm.Value - b.WidthMm.Value);
                    double maxW = Math.Max(a.WidthMm.Value, b.WidthMm.Value);
                    double minW = Math.Min(a.WidthMm.Value, b.WidthMm.Value);
                    if (dw < 50.0 || maxW / Math.Max(minW, 1.0) > 3.5)
                    {
                        continue;
                    }
                    TracePoint dirB = GeometryMath.Direction(b.Start, b.End);
                    if (GeometryMath.AngleBetweenLinesDeg(dirA, dirB) > 12.0)
                    {
                        continue;
                    }

                    // Closest pair of facing endpoints.
                    TracePoint endA;
                    TracePoint endB;
                    double gapMm = ClosestEndpoints(a, b, out endA, out endB);
                    if (gapMm < 80.0 || gapMm > 1600.0)
                    {
                        continue;
                    }
                    double lateralMm = Math.Abs(GeometryMath.SignedDistance(endA, dirA, endB)) * TracePoint.MmPerFoot;
                    if (lateralMm > Math.Max(150.0, dw * 0.6))
                    {
                        continue;
                    }

                    // Count slanted transition sides sitting inside the gap corridor.
                    TracePoint gapMid = GeometryMath.Midpoint(endA, endB);
                    int sideCount = CountReducerSides(slantedGrid, gapMid, dirA, gapMm, maxW);
                    if (sideCount >= 2)
                    {
                        report.DuctReducers++;
                        states[i].Adjust(20, "duct reducer", "duct_reducer");
                        states[j].Adjust(20, "duct reducer", "duct_reducer");
                        states[i].HasFittingOrBlock = true;
                        states[j].HasFittingOrBlock = true;
                    }
                }
            }
        }

        private static int CountReducerSides(
            Dictionary<long, List<SlantedLine>> slantedGrid,
            TracePoint gapMid,
            TracePoint axisDir,
            double gapMm,
            double maxW)
        {
            int posSide = 0;
            int negSide = 0;
            double radMm = Math.Max(gapMm * 0.7, maxW * 0.8);
            int cx = CellCoordFeet(gapMid.X);
            int cy = CellCoordFeet(gapMid.Y);
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    List<SlantedLine> bucket;
                    if (!slantedGrid.TryGetValue(Pack(cx + dx, cy + dy), out bucket))
                    {
                        continue;
                    }
                    foreach (SlantedLine sl in bucket)
                    {
                        if (sl.Mid.DistanceMm2D(gapMid) > radMm)
                        {
                            continue;
                        }
                        double ang = GeometryMath.AngleBetweenLinesDeg(axisDir, sl.Dir);
                        if (ang < 8.0 || ang > 70.0)
                        {
                            continue;
                        }
                        double signed = GeometryMath.SignedDistance(gapMid, axisDir, sl.Mid);
                        if (signed > 0) posSide++;
                        else negSide++;
                    }
                }
            }
            return (posSide > 0 && negSide > 0) ? 2 : 0;
        }

        // ------------------------------------------------------------------ 3. Block anchors

        private static void AnalyzeBlocks(
            IList<CadSegment> segments,
            Dictionary<long, List<int>> segGrid,
            List<CadBlockRef> blocks,
            Func<double, double, TracePoint> pointMapper,
            ScoreState[] states,
            TopologyReport report)
        {
            HashSet<int> ductHit = new HashSet<int>();
            HashSet<int> pipeHit = new HashSet<int>();
            HashSet<int> archHit = new HashSet<int>();

            foreach (CadBlockRef block in blocks)
            {
                if (block == null || string.IsNullOrEmpty(block.Kind))
                {
                    continue;
                }
                TracePoint pt = pointMapper(block.XMm, block.YMm);
                foreach (int idx in QuerySegments(segGrid, pt.X, pt.Y, 1))
                {
                    CadSegment seg = segments[idx];
                    if (seg == null)
                    {
                        continue;
                    }
                    bool isPaired = string.Equals(seg.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase);
                    double distMm = TracePoint.FeetToMm(GeometryMath.PointToSegmentDistance(pt, seg.Start, seg.End));

                    if (block.Kind == "duct-fitting" && isPaired)
                    {
                        double limit = Math.Max(450.0, (seg.WidthMm ?? 400.0) * 0.5 + 250.0);
                        if (distMm <= limit && ductHit.Add(idx))
                        {
                            states[idx].Adjust(25, "duct block '" + ShortName(block.Name) + "'", "duct_block");
                            states[idx].AddBlock(block.Name);
                            states[idx].HasFittingOrBlock = true;
                            report.DuctBlockHits++;
                        }
                    }
                    else if (block.Kind == "pipe-fitting" && !isPaired)
                    {
                        if (distMm <= 350.0 && pipeHit.Add(idx))
                        {
                            states[idx].Adjust(25, "pipe block '" + ShortName(block.Name) + "'", "pipe_block");
                            states[idx].AddBlock(block.Name);
                            states[idx].HasFittingOrBlock = true;
                            report.PipeBlockHits++;
                        }
                    }
                    else if (block.Kind == "arch-block")
                    {
                        if (!CenterlineBuilder.ContainsHvacHint((seg.Layer ?? "").ToUpperInvariant())
                            && distMm <= 260.0 && archHit.Add(idx))
                        {
                            states[idx].Adjust(-35, "arch block '" + ShortName(block.Name) + "'", "arch_block");
                            states[idx].AddBlock(block.Name);
                            seg.IsArchBackground = true;
                            report.ArchBlockHits++;
                        }
                    }
                    else if (block.Kind == "unknown")
                    {
                        double limit = isPaired ? Math.Max(450.0, (seg.WidthMm ?? 400.0) * 0.5 + 250.0) : 320.0;
                        if (distMm <= limit)
                        {
                            states[idx].AddBlock(block.Name);
                        }
                    }
                }
            }
        }

        // ------------------------------------------------------------------ 4. Connectivity & stubs

        private static void AnalyzeConnectivityAndStubs(
            IList<CadSegment> segments,
            ScoreState[] states,
            TopologyReport report)
        {
            const double snapFt = 50.0 / TracePoint.MmPerFoot;
            Dictionary<long, List<int>> nodeGrid = new Dictionary<long, List<int>>();
            int[] startNode = new int[segments.Count];
            int[] endNode = new int[segments.Count];
            List<TracePoint> nodes = new List<TracePoint>();
            List<List<int>> nodeSegs = new List<List<int>>();

            for (int i = 0; i < segments.Count; i++)
            {
                CadSegment seg = segments[i];
                if (seg == null)
                {
                    startNode[i] = -1;
                    endNode[i] = -1;
                    continue;
                }
                int a = GetNode(seg.Start, nodes, nodeGrid, nodeSegs, snapFt);
                int b = GetNode(seg.End, nodes, nodeGrid, nodeSegs, snapFt);
                startNode[i] = a;
                endNode[i] = b;
                nodeSegs[a].Add(i);
                if (b != a)
                {
                    nodeSegs[b].Add(i);
                }
            }

            bool[] visited = new bool[segments.Count];
            for (int i = 0; i < segments.Count; i++)
            {
                if (visited[i] || segments[i] == null)
                {
                    continue;
                }
                List<int> comp = new List<int>();
                Queue<int> q = new Queue<int>();
                visited[i] = true;
                q.Enqueue(i);
                double totalLenMm = 0;
                string origin = segments[i].Origin ?? "";

                while (q.Count > 0)
                {
                    int cur = q.Dequeue();
                    comp.Add(cur);
                    totalLenMm += segments[cur].LengthMm;
                    foreach (int node in new[] { startNode[cur], endNode[cur] })
                    {
                        if (node < 0)
                        {
                            continue;
                        }
                        foreach (int nb in nodeSegs[node])
                        {
                            if (!visited[nb] && segments[nb] != null
                                && string.Equals(segments[nb].Origin ?? "", origin, StringComparison.OrdinalIgnoreCase))
                            {
                                visited[nb] = true;
                                q.Enqueue(nb);
                            }
                        }
                    }
                }

                if (comp.Count >= 3 || totalLenMm >= 4000.0)
                {
                    foreach (int idx in comp)
                    {
                        if (!segments[idx].IsArchBackground)
                        {
                            states[idx].Adjust(15, "connected run network", "connected_network");
                            report.NetworkRunsBoosted++;
                        }
                    }
                }
                else if (comp.Count == 1)
                {
                    CadSegment single = segments[comp[0]];
                    ScoreState st = states[comp[0]];
                    bool isPaired = string.Equals(single.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase);
                    if (isPaired && !st.HasFittingOrBlock && single.WidthMm.HasValue
                        && single.WidthMm.Value >= 150.0 && single.WidthMm.Value <= 1200.0
                        && single.LengthMm <= single.WidthMm.Value * 1.35)
                    {
                        st.Adjust(-30, "column-like stub", "column_stub");
                        single.IsArchBackground = true;
                        report.ColumnStubsFlagged++;
                    }
                    else if (!st.HasFittingOrBlock && single.LengthMm < 1200.0)
                    {
                        st.Adjust(-15, "isolated short stub", "short_stub");
                    }
                }
            }
        }

        // ------------------------------------------------------------------ helpers

        private static Dictionary<long, List<int>> BuildSegmentGrid(IList<CadSegment> segments)
        {
            Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>();
            for (int i = 0; i < segments.Count; i++)
            {
                CadSegment seg = segments[i];
                if (seg == null)
                {
                    continue;
                }
                int cx0 = CellCoordFeet(Math.Min(seg.Start.X, seg.End.X));
                int cx1 = CellCoordFeet(Math.Max(seg.Start.X, seg.End.X));
                int cy0 = CellCoordFeet(Math.Min(seg.Start.Y, seg.End.Y));
                int cy1 = CellCoordFeet(Math.Max(seg.Start.Y, seg.End.Y));
                if ((long)(cx1 - cx0 + 1) * (long)(cy1 - cy0 + 1) > 64)
                {
                    AddInt(grid, CellKeyFeet(seg.Start.X, seg.Start.Y), i);
                    AddInt(grid, CellKeyFeet(seg.End.X, seg.End.Y), i);
                    AddInt(grid, CellKeyFeet((seg.Start.X + seg.End.X) * 0.5, (seg.Start.Y + seg.End.Y) * 0.5), i);
                    continue;
                }
                for (int cx = cx0; cx <= cx1; cx++)
                {
                    for (int cy = cy0; cy <= cy1; cy++)
                    {
                        AddInt(grid, Pack(cx, cy), i);
                    }
                }
            }
            return grid;
        }

        private static IEnumerable<int> QuerySegments(Dictionary<long, List<int>> grid, double xFt, double yFt, int span)
        {
            HashSet<int> seen = new HashSet<int>();
            int cx = CellCoordFeet(xFt);
            int cy = CellCoordFeet(yFt);
            for (int dx = -span; dx <= span; dx++)
            {
                for (int dy = -span; dy <= span; dy++)
                {
                    List<int> bucket;
                    if (!grid.TryGetValue(Pack(cx + dx, cy + dy), out bucket))
                    {
                        continue;
                    }
                    foreach (int idx in bucket)
                    {
                        if (seen.Add(idx))
                        {
                            yield return idx;
                        }
                    }
                }
            }
        }

        private static int GetNode(
            TracePoint pt,
            List<TracePoint> nodes,
            Dictionary<long, List<int>> grid,
            List<List<int>> nodeSegs,
            double snapFt)
        {
            int cx = (int)Math.Floor(pt.X / (snapFt * 2.0));
            int cy = (int)Math.Floor(pt.Y / (snapFt * 2.0));
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    List<int> bucket;
                    if (!grid.TryGetValue(Pack(cx + dx, cy + dy), out bucket))
                    {
                        continue;
                    }
                    foreach (int id in bucket)
                    {
                        if (GeometryMath.Length2D(pt, nodes[id]) <= snapFt)
                        {
                            return id;
                        }
                    }
                }
            }
            int newId = nodes.Count;
            nodes.Add(pt);
            nodeSegs.Add(new List<int>());
            AddInt(grid, Pack(cx, cy), newId);
            return newId;
        }

        private static double ClosestEndpoints(CadSegment a, CadSegment b, out TracePoint bestA, out TracePoint bestB)
        {
            TracePoint[] pa = { a.Start, a.End };
            TracePoint[] pb = { b.Start, b.End };
            bestA = a.Start;
            bestB = b.Start;
            double best = double.MaxValue;
            foreach (TracePoint x in pa)
            {
                foreach (TracePoint y in pb)
                {
                    double d = x.DistanceMm2D(y);
                    if (d < best)
                    {
                        best = d;
                        bestA = x;
                        bestB = y;
                    }
                }
            }
            return best;
        }

        private static int ClampScore(int score)
        {
            if (score < 0) return 0;
            if (score > 100) return 100;
            return score;
        }

        private static string ShortName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            return name.Length > 20 ? name.Substring(0, 20) : name;
        }

        private static double NormalizeAngle360(double deg)
        {
            double a = deg % 360.0;
            if (a < 0) a += 360.0;
            return a;
        }

        private static double NormalizeSweepDeg(double startDeg, double endDeg)
        {
            double sweep = (endDeg - startDeg) % 360.0;
            if (sweep < 0) sweep += 360.0;
            return sweep;
        }

        private static double CircularDiffDeg(double a, double b)
        {
            double d = Math.Abs(a - b) % 360.0;
            return d > 180.0 ? 360.0 - d : d;
        }

        private static int CellCoordFeet(double vFt)
        {
            return (int)Math.Floor(vFt / CellFeet);
        }

        private static long CellKeyFeet(double xFt, double yFt)
        {
            return Pack(CellCoordFeet(xFt), CellCoordFeet(yFt));
        }

        private static long Pack(int cx, int cy)
        {
            return ((long)cx << 32) ^ (uint)cy;
        }

        private static void AddInt(Dictionary<long, List<int>> map, long key, int value)
        {
            List<int> list;
            if (!map.TryGetValue(key, out list))
            {
                list = new List<int>();
                map[key] = list;
            }
            list.Add(value);
        }
    }
}
