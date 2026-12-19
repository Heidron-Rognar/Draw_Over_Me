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

        /// <summary>Greedy nearest-first pairing of parallel edges. Returns the number of edges that found a partner.</summary>
        private static int AssignPartners(List<Edge> edges, ToleranceOptions tol, List<int> partner)
        {
            int n = edges.Count;
            if (n < 2)
            {
                return 0;
            }
            if (n > 4000)
            {
                // O(n^2) sweep is too slow past this size; fall back to centre-line interpretation.
                return 0;
            }

            List<Candidate> candidates = new List<Candidate>();
            for (int i = 0; i < n; i++)
            {
                Edge a = edges[i];
                TracePoint dirA = a.Direction;
                double lenAFeet = a.LengthFeet;
                if (lenAFeet <= 0)
                {
                    continue;
                }
                for (int j = i + 1; j < n; j++)
                {
                    Edge b = edges[j];
                    if (GeometryMath.AngleBetweenLinesDeg(dirA, b.Direction) > tol.ParallelAngleDeg)
                    {
                        continue;
                    }

                    double dA = GeometryMath.SignedDistance(a.A, dirA, b.A);
                    double dB = GeometryMath.SignedDistance(a.A, dirA, b.B);
                    double distMm = Math.Abs(dA) * TracePoint.MmPerFoot;
                    if (distMm < tol.MinPairWidthMm || distMm > tol.MaxPairWidthMm)
                    {
                        continue;
                    }

                    // Both ends of b must sit the same distance from a: parallel, not converging.
                    double skewMm = Math.Abs(Math.Abs(dA) - Math.Abs(dB)) * TracePoint.MmPerFoot;
                    double allowedSkewMm = Math.Max(50.0, lenAFeet * TracePoint.MmPerFoot * 0.08);
                    if (skewMm > allowedSkewMm)
                    {
                        continue;
                    }

                    double lenBMm = GeometryMath.LengthMm2D(b.A, b.B);
                    double minLengthFeet = Math.Min(lenAFeet, lenBMm / TracePoint.MmPerFoot);
                    if (minLengthFeet <= 0)
                    {
                        continue;
                    }
                    double overlapFeet = GeometryMath.Overlap(a.A, a.B, b.A, b.B, dirA);
                    double overlapRatio = overlapFeet / minLengthFeet;
                    if (overlapRatio < tol.MinPairOverlapRatio)
                    {
                        continue;
                    }

                    candidates.Add(new Candidate { I = i, J = j, DistanceMm = distMm, OverlapRatio = overlapRatio });
                }
            }

            candidates.Sort(delegate(Candidate x, Candidate y)
            {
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

        private static RawRun CreatePairedRun(Edge a, Edge b, FlowTraceConfig config)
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
                Confidence = Math.Min(0.9, 0.55 + 0.35 * overlapRatio)
            };

            double roundedWidth = Math.Round(widthMm / 5.0) * 5.0;
            run.WidthMm = roundedWidth;
            run.Shape = DuctShape.Rectangular;
            run.SizeText = "paired edges";
            run.SizeSource = SizeSources.Geometry;

            CopyEdgeFlags(run, a);
            ApplySize(run, string.IsNullOrEmpty(a.FixedSize) ? b.FixedSize : a.FixedSize, roundedWidth);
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
        }
    }
}
