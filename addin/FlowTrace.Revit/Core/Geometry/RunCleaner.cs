using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FlowTrace.Core.Config;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Geometry
{
    public sealed class CleanOutcome
    {
        public List<CadSegment> Segments { get; set; } = new List<CadSegment>();
        public List<TraceExclusion> Exclusions { get; set; } = new List<TraceExclusion>();
        public List<string> Notes { get; set; } = new List<string>();
    }

    /// <summary>
    /// Snaps endpoints, merges collinear continuations, removes duplicates and drops noise.
    /// Deliberately does NOT join runs that merely cross: a crossing is not a connection.
    /// </summary>
    public static class RunCleaner
    {
        public static CleanOutcome Clean(IList<RawRun> rawRuns, FlowTraceConfig config)
        {
            return Clean(rawRuns, config, false);
        }

        public static CleanOutcome Clean(IList<RawRun> rawRuns, FlowTraceConfig config, bool geometryFirst)
        {
            CleanOutcome outcome = new CleanOutcome();
            if (rawRuns == null || rawRuns.Count == 0)
            {
                return outcome;
            }

            ToleranceOptions tol = config.Tolerances;

            // 1. Drop closed outlines (risers, equipment, room boundaries) - they are not runs.
            List<RawRun> openRuns = new List<RawRun>();
            foreach (RawRun run in rawRuns)
            {
                if (run.HasFlag("closed outline"))
                {
                    outcome.Exclusions.Add(ToExclusion(run, "closed outline (riser / boundary), not a straight run"));
                    continue;
                }
                openRuns.Add(run);
            }

            if (openRuns.Count == 0)
            {
                return outcome;
            }

            // 2. Snap endpoints to a shared node grid so touching runs really do touch.
            NodeRegistry nodes = new NodeRegistry(TracePoint.MmToFeet(tol.SnapToleranceMm));
            List<SnappedRun> snapped = new List<SnappedRun>(openRuns.Count);
            foreach (RawRun run in openRuns)
            {
                int a = nodes.GetOrAdd(run.A);
                int b = nodes.GetOrAdd(run.B);
                if (a == b)
                {
                    outcome.Exclusions.Add(ToExclusion(run, "zero length after snapping"));
                    continue;
                }
                // Use the shared node position so touching runs are exactly coincident in Revit too.
                RawRun snappedRun = CopyForMerge(run);
                snappedRun.A = nodes.GetPoint(a);
                snappedRun.B = nodes.GetPoint(b);
                snapped.Add(new SnappedRun { Run = snappedRun, NodeA = a, NodeB = b });
            }

            // 3. Merge collinear continuations that share a node (a polyline run becomes one straight run).
            List<SnappedRun> merged = MergeCollinear(snapped, nodes, config, geometryFirst);

            // 4. Deduplicate identical runs (same two nodes, same system).
            List<SnappedRun> unique = Deduplicate(merged, config, geometryFirst, outcome);

            // 5. Emit segments.
            foreach (SnappedRun snappedRun in unique)
            {
                CadSegment segment = ToSegment(snappedRun, config);
                if (segment.LengthMm < tol.MinSegmentLengthMm)
                {
                    outcome.Exclusions.Add(new TraceExclusion
                    {
                        SourceId = segment.SourceId,
                        Layer = segment.Layer,
                        System = segment.System,
                        Reason = string.Format(CultureInfo.InvariantCulture, "shorter than {0:0} mm", tol.MinSegmentLengthMm),
                        LengthMm = segment.LengthMm,
                        A = segment.Start,
                        B = segment.End
                    });
                    continue;
                }
                outcome.Segments.Add(segment);
            }

            outcome.Segments.Sort(delegate(CadSegment x, CadSegment y)
            {
                int bySystem = x.System.CompareTo(y.System);
                if (bySystem != 0)
                {
                    return bySystem;
                }
                return string.Compare(x.Layer, y.Layer, StringComparison.OrdinalIgnoreCase);
            });
            return outcome;
        }

        private static List<SnappedRun> MergeCollinear(List<SnappedRun> runs, NodeRegistry nodes, FlowTraceConfig config, bool geometryFirst)
        {
            List<SnappedRun> result = new List<SnappedRun>();
            if (runs.Count == 0)
            {
                return result;
            }

            Dictionary<int, List<int>> byNode = new Dictionary<int, List<int>>();
            for (int i = 0; i < runs.Count; i++)
            {
                AddToNode(byNode, runs[i].NodeA, i);
                AddToNode(byNode, runs[i].NodeB, i);
            }

            bool[] consumed = new bool[runs.Count];
            for (int i = 0; i < runs.Count; i++)
            {
                if (consumed[i])
                {
                    continue;
                }
                consumed[i] = true;
                SnappedRun head = runs[i];

                // Walk forward from NodeB, then backward from NodeA.
                int forwardCount = 0;
                while (forwardCount < 200)
                {
                    int next = FindContinuation(head, head.NodeB, runs, consumed, byNode, config, geometryFirst);
                    if (next < 0)
                    {
                        break;
                    }
                    consumed[next] = true;
                    head = JoinForward(head, runs[next]);
                    forwardCount++;
                }

                int backwardCount = 0;
                while (backwardCount < 200)
                {
                    int next = FindContinuation(head, head.NodeA, runs, consumed, byNode, config, geometryFirst);
                    if (next < 0)
                    {
                        break;
                    }
                    consumed[next] = true;
                    head = JoinBackward(head, runs[next]);
                    backwardCount++;
                }

                result.Add(head);
            }
            return result;
        }

        private static void AddToNode(Dictionary<int, List<int>> map, int node, int index)
        {
            List<int> list;
            if (!map.TryGetValue(node, out list))
            {
                list = new List<int>();
                map.Add(node, list);
            }
            list.Add(index);
        }

        private static int FindContinuation(
            SnappedRun head,
            int node,
            List<SnappedRun> runs,
            bool[] consumed,
            Dictionary<int, List<int>> byNode,
            FlowTraceConfig config,
            bool geometryFirst)
        {
            List<int> candidates;
            if (!byNode.TryGetValue(node, out candidates))
            {
                return -1;
            }

            int found = -1;
            int count = 0;
            foreach (int index in candidates)
            {
                if (consumed[index])
                {
                    continue;
                }
                SnappedRun other = runs[index];
                if (other.Run.System != head.Run.System)
                {
                    continue;
                }
                if (geometryFirst)
                {
                    if (!string.Equals(other.Run.Origin ?? "", head.Run.Origin ?? "", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    bool isPaired = string.Equals(head.Run.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase);
                    if (!isPaired && !string.Equals(other.Run.Layer, head.Run.Layer, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }
                else if (!string.Equals(other.Run.Layer, head.Run.Layer, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!SizesCompatible(head.Run, other.Run, config.Tolerances.DuplicateToleranceMm))
                {
                    continue;
                }

                // Both directions point away from the shared node; a collinear continuation is ~180°.
                TracePoint headDirection = node == head.NodeA
                    ? GeometryMath.Direction(head.Run.A, head.Run.B)
                    : GeometryMath.Direction(head.Run.B, head.Run.A);
                TracePoint otherStart = other.NodeA == node ? other.Run.A : other.Run.B;
                TracePoint otherEnd = other.NodeA == node ? other.Run.B : other.Run.A;
                TracePoint otherDirection = GeometryMath.Direction(otherStart, otherEnd);
                if (headDirection.X == 0 && headDirection.Y == 0)
                {
                    continue;
                }
                if (otherDirection.X == 0 && otherDirection.Y == 0)
                {
                    continue;
                }
                double angle = GeometryMath.AngleDeg(headDirection, otherDirection);
                if (Math.Abs(180.0 - angle) > config.Tolerances.CollinearAngleDeg)
                {
                    continue;
                }

                found = index;
                count++;
                if (count > 1)
                {
                    // Ambiguous: more than one collinear continuation. Do not guess.
                    return -1;
                }
            }
            return count == 1 ? found : -1;
        }

        private static bool SizesCompatible(RawRun a, RawRun b, double toleranceMm)
        {
            if (a.WidthMm.HasValue && b.WidthMm.HasValue && Math.Abs(a.WidthMm.Value - b.WidthMm.Value) > Math.Max(50, toleranceMm * 4))
            {
                return false;
            }
            if (a.DiameterMm.HasValue && b.DiameterMm.HasValue && Math.Abs(a.DiameterMm.Value - b.DiameterMm.Value) > Math.Max(50, toleranceMm * 4))
            {
                return false;
            }
            return true;
        }

        private static SnappedRun JoinForward(SnappedRun head, SnappedRun next)
        {
            TracePoint farEnd = next.NodeA == head.NodeB ? next.Run.B : next.Run.A;
            RawRun merged = CopyForMerge(head.Run);
            merged.B = farEnd;
            merged.Confidence = Math.Min(head.Run.Confidence, next.Run.Confidence);
            MergeSourceEdges(merged, next.Run);
            foreach (string flag in next.Run.Flags)
            {
                merged.AddFlag(flag);
            }
            // Conflicting system provenance on a merged run: keep "guessed"/"candidate" honest.
            ReconcileSystemFlags(merged);
            return new SnappedRun { Run = merged, NodeA = head.NodeA, NodeB = next.NodeA == head.NodeB ? next.NodeB : next.NodeA };
        }

        private static SnappedRun JoinBackward(SnappedRun head, SnappedRun next)
        {
            TracePoint farEnd = next.NodeB == head.NodeA ? next.Run.A : next.Run.B;
            RawRun merged = CopyForMerge(head.Run);
            merged.A = farEnd;
            merged.Confidence = Math.Min(head.Run.Confidence, next.Run.Confidence);
            MergeSourceEdges(merged, next.Run);
            foreach (string flag in next.Run.Flags)
            {
                merged.AddFlag(flag);
            }
            ReconcileSystemFlags(merged);
            return new SnappedRun { Run = merged, NodeA = next.NodeB == head.NodeA ? next.NodeA : next.NodeB, NodeB = head.NodeB };
        }

        private static void MergeSourceEdges(RawRun target, RawRun other)
        {
            if (other == null || other.SourceEdges == null || other.SourceEdges.Count == 0)
            {
                return;
            }
            if (target.SourceEdges == null)
            {
                target.SourceEdges = new List<RawEdgePair>();
            }
            target.SourceEdges.AddRange(other.SourceEdges);
        }

        /// <summary>Remove the weaker provenance flag when a merged run carries both.</summary>
        private static void ReconcileSystemFlags(RawRun run)
        {
            if (run == null || run.Flags == null)
            {
                return;
            }
            bool tag = false;
            bool guessed = false;
            bool hinted = false;
            foreach (string flag in run.Flags)
            {
                if (flag == SegmentFlags.SystemFromTag) tag = true;
                else if (flag == SegmentFlags.SystemGuessed) guessed = true;
                else if (flag == SegmentFlags.SystemHinted) hinted = true;
            }
            if (tag)
            {
                run.Flags.Remove(SegmentFlags.SystemGuessed);
                run.Flags.Remove(SegmentFlags.SystemHinted);
            }
            else if (guessed)
            {
                run.Flags.Remove(SegmentFlags.SystemHinted);
            }
        }

        private static RawRun CopyForMerge(RawRun run)
        {
            return new RawRun
            {
                A = run.A,
                B = run.B,
                Layer = run.Layer,
                System = run.System,
                WidthMm = run.WidthMm,
                HeightMm = run.HeightMm,
                DiameterMm = run.DiameterMm,
                Shape = run.Shape,
                SizeText = run.SizeText,
                SizeSource = run.SizeSource,
                Confidence = run.Confidence,
                Flags = new List<string>(run.Flags),
                Origin = run.Origin,
                SourceEdges = run.SourceEdges == null ? null : new List<RawEdgePair>(run.SourceEdges)
            };
        }

        private static List<SnappedRun> Deduplicate(List<SnappedRun> runs, FlowTraceConfig config, bool geometryFirst, CleanOutcome outcome)
        {
            Dictionary<string, SnappedRun> unique = new Dictionary<string, SnappedRun>(StringComparer.Ordinal);
            List<SnappedRun> result = new List<SnappedRun>();
            foreach (SnappedRun run in runs)
            {
                int lo = Math.Min(run.NodeA, run.NodeB);
                int hi = Math.Max(run.NodeA, run.NodeB);
                string key = lo.ToString(CultureInfo.InvariantCulture) + "-" + hi.ToString(CultureInfo.InvariantCulture) + "-" + run.Run.System
                    + (geometryFirst ? "-" + (run.Run.Origin ?? "") : "");

                SnappedRun existing;
                if (unique.TryGetValue(key, out existing))
                {
                    if (run.Run.Confidence > existing.Run.Confidence)
                    {
                        unique[key] = run;
                    }
                    outcome.Notes.Add(string.Format(
                        "Duplicate run dropped on layer '{0}' ({1:0} mm).",
                        run.Run.Layer, run.Run.LengthMm));
                    continue;
                }
                unique.Add(key, run);
            }
            foreach (KeyValuePair<string, SnappedRun> pair in unique)
            {
                result.Add(pair.Value);
            }
            return result;
        }

        private static CadSegment ToSegment(SnappedRun snapped, FlowTraceConfig config)
        {
            RawRun run = snapped.Run;
            CadSegment segment = new CadSegment
            {
                Layer = run.Layer,
                System = run.System,
                Start = run.A,
                End = run.B,
                WidthMm = run.WidthMm,
                HeightMm = run.HeightMm,
                DiameterMm = run.DiameterMm,
                Shape = run.Shape,
                SizeText = run.SizeText,
                SizeSource = run.SizeSource,
                Confidence = run.Confidence,
                Origin = run.Origin ?? "",
                SourceEdges = run.SourceEdges == null ? null : new List<RawEdgePair>(run.SourceEdges),
                Flags = new List<string>(run.Flags),
                ZMm = (run.A.ZMm + run.B.ZMm) / 2.0,
                State = SegmentStates.Pending
            };
            segment.SourceId = BuildSourceId(segment);
            return segment;
        }

        private static TraceExclusion ToExclusion(RawRun run, string reason)
        {
            return new TraceExclusion
            {
                SourceId = "",
                Layer = run.Layer,
                System = run.System,
                Reason = reason,
                LengthMm = run.LengthMm,
                A = run.A,
                B = run.B
            };
        }

        /// <summary>
        /// Stable, human-copyable id: same CAD run in, same id out, across sessions and machines.
        /// </summary>
        public static string BuildSourceId(CadSegment segment)
        {
            string payload = string.Format(
                CultureInfo.InvariantCulture,
                "{0}|{1}|{2:0.#}|{3:0.#}|{4:0.#}|{5:0.#}",
                segment.Layer,
                TraceSystems.ToKey(segment.System),
                Math.Round(segment.Start.XMm, 1),
                Math.Round(segment.Start.YMm, 1),
                Math.Round(segment.End.XMm, 1),
                Math.Round(segment.End.YMm, 1));

            using (SHA1 sha = SHA1.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(payload));
                StringBuilder builder = new StringBuilder("ft-");
                for (int i = 0; i < 8; i++)
                {
                    builder.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                }
                return builder.ToString();
            }
        }

        private sealed class SnappedRun
        {
            public RawRun Run;
            public int NodeA;
            public int NodeB;
        }

        /// <summary>Spatial hash of snapped endpoints. Uses feet internally, matches within a mm tolerance.</summary>
        private sealed class NodeRegistry
        {
            private readonly double _toleranceFeet;
            private readonly double _cellSize;
            private readonly Dictionary<long, List<int>> _cells = new Dictionary<long, List<int>>();
            private readonly List<TracePoint> _points = new List<TracePoint>();

            public NodeRegistry(double toleranceFeet)
            {
                _toleranceFeet = Math.Max(0.0001, toleranceFeet);
                _cellSize = Math.Max(0.01, _toleranceFeet * 2.0);
            }

            public TracePoint GetPoint(int node)
            {
                return _points[node];
            }

            public int GetOrAdd(TracePoint point)
            {
                long cx = Cell(point.X);
                long cy = Cell(point.Y);
                for (long dx = -1; dx <= 1; dx++)
                {
                    for (long dy = -1; dy <= 1; dy++)
                    {
                        List<int> bucket;
                        if (!_cells.TryGetValue(Key(cx + dx, cy + dy), out bucket))
                        {
                            continue;
                        }
                        foreach (int index in bucket)
                        {
                            if (_points[index].DistanceMm2D(point) <= _toleranceFeet * TracePoint.MmPerFoot)
                            {
                                return index;
                            }
                        }
                    }
                }

                int node = _points.Count;
                _points.Add(point);
                long key = Key(cx, cy);
                List<int> list;
                if (!_cells.TryGetValue(key, out list))
                {
                    list = new List<int>();
                    _cells.Add(key, list);
                }
                list.Add(node);
                return node;
            }

            private long Cell(double value)
            {
                return (long)Math.Floor(value / _cellSize);
            }

            private static long Key(long cx, long cy)
            {
                return (cx * 73856093L) ^ (cy * 19349663L);
            }
        }
    }
}
