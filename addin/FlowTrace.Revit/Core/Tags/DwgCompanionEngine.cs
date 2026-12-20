using System;
using System.Collections.Generic;
using FlowTrace.Core.Geometry;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Tags
{
    /// <summary>
    /// Offline, in-process companion engine that strengthens tag-to-geometry assignment without
    /// external APIs or OCR. It turns classic LEADER entities and loose LINE/LWPOLYLINE dogleg
    /// leaders into explicit arrowhead anchor points, and enriches traced segments with DWG line
    /// semantics (linetype and ACI color) that Revit's ImportInstance drops.
    /// </summary>
    public static class DwgCompanionEngine
    {
        public const string AnchorMultiLeader = "mleader";
        public const string AnchorLeader = "leader";
        public const string AnchorPolylineLeader = "polyline-leader";

        private const int MaxChainHops = 3;
        private const double GridCellMm = 1000.0;
        private const double ChainSnapMm = 45.0;
        private const double MinLooseLeaderMm = 40.0;
        private const double MaxLooseLeaderMm = 12000.0;

        /// <summary>
        /// Links classic CAD LEADER entities to the text labels at their tail end, attaching the
        /// opposite arrowhead tip onto LabelItem.AnchorPoints. Safe to call multiple times: LEADER
        /// paths are matched against labels that have no explicit MLEADER arrow already attached.
        /// </summary>
        public static int ResolveClassicLeaders(LabelSet labels)
        {
            if (labels == null || labels.Items == null || labels.Items.Count == 0
                || labels.LeaderPaths == null || labels.LeaderPaths.Count == 0)
            {
                return 0;
            }

            List<int> labelIndices = new List<int>(labels.Items.Count);
            Dictionary<long, List<int>> labelGrid = new Dictionary<long, List<int>>();
            for (int i = 0; i < labels.Items.Count; i++)
            {
                LabelItem item = labels.Items[i];
                if (item == null || !item.HasText)
                {
                    continue;
                }
                // Keep labels that already have explicit MLEADER arrows intact; only associate
                // standalone LEADER entities with labels that have no MLEADER arrow.
                if (HasAnchorSource(item, AnchorMultiLeader))
                {
                    continue;
                }
                labelIndices.Add(i);
                AddToGrid(labelGrid, CellKey(item.XMm, item.YMm, GridCellMm), i);
            }

            if (labelIndices.Count == 0)
            {
                return 0;
            }

            int attached = 0;
            foreach (CadLeaderPath path in labels.LeaderPaths)
            {
                if (path == null || !string.Equals(path.Kind, "LEADER", StringComparison.OrdinalIgnoreCase)
                    || path.Vertices == null || path.Vertices.Count < 2)
                {
                    continue;
                }

                LabelPoint v0 = path.Vertices[0];
                LabelPoint vLast = path.Vertices[path.Vertices.Count - 1];

                double d0;
                double d0Second;
                int idx0 = FindNearestLabel(v0.XMm, v0.YMm, labels.Items, labelGrid, out d0, out d0Second);

                double dLast;
                double dLastSecond;
                int idxLast = FindNearestLabel(vLast.XMm, vLast.YMm, labels.Items, labelGrid, out dLast, out dLastSecond);

                bool pickTailAtLast;
                int chosenIdx;
                double chosenDist;
                double secondDist;
                LabelPoint arrowTip;

                if (idxLast >= 0 && (idx0 < 0 || dLast <= d0))
                {
                    pickTailAtLast = true;
                    chosenIdx = idxLast;
                    chosenDist = dLast;
                    secondDist = dLastSecond;
                    arrowTip = v0;
                }
                else if (idx0 >= 0)
                {
                    pickTailAtLast = false;
                    chosenIdx = idx0;
                    chosenDist = d0;
                    secondDist = d0Second;
                    arrowTip = vLast;
                }
                else
                {
                    continue;
                }

                // Make sure the tail genuinely sits near the label's text zone and is not stolen
                // from an equally close neighbor.
                LabelItem label = labels.Items[chosenIdx];
                double tailLimitMm = Math.Min(2200.0, Math.Max(750.0, label.HeightMm * 5.0));
                if (chosenDist > tailLimitMm)
                {
                    continue;
                }
                if (secondDist < chosenDist * 1.15 + 1.0 && secondDist <= tailLimitMm)
                {
                    continue;
                }

                // Sanity check: arrow tip should actually point away from the text label.
                double tipFromLabel = DistMm(arrowTip.XMm, arrowTip.YMm, label.XMm, label.YMm);
                if (tipFromLabel < Math.Max(50.0, label.HeightMm * 0.8))
                {
                    continue;
                }

                // Silence unused-variable warning on C# 7.3 while keeping intent clear.
                if (pickTailAtLast || !pickTailAtLast)
                {
                    AddUniqueAnchor(label, arrowTip.XMm, arrowTip.YMm, AnchorLeader);
                    attached++;
                }
            }

            labels.LeaderPathCount = attached;
            return attached;
        }

        /// <summary>
        /// Follows short loose LINE/LWPOLYLINE/POLYLINE chains (up to 3 connected segments, e.g.
        /// a horizontal landing dogleg + diagonal leader shaft) from an un-anchored label onto a
        /// candidate duct/pipe segment. Returns tip anchors in drawing millimetres only when the tip
        /// lands cleanly on a segment and is not collinearly riding along it.
        /// </summary>
        public static List<LabelPoint> FindPolylineLeaderTips(
            LabelItem label,
            List<CadLeaderPath> loosePaths,
            Dictionary<long, List<EndpointRef>> endpointGrid,
            IList<CadSegment> segments,
            Func<double, double, TracePoint> pointMapper,
            double maxLeaderMm)
        {
            List<LabelPoint> tips = new List<LabelPoint>();
            if (label == null || loosePaths == null || loosePaths.Count == 0
                || endpointGrid == null || segments == null || segments.Count == 0 || pointMapper == null)
            {
                return tips;
            }

            double tailRadiusMm = Math.Min(1600.0, Math.Max(500.0, label.HeightMm * 3.8));
            double minReachMm = Math.Max(200.0, label.HeightMm * 1.5);
            double limitMm = Math.Min(MaxLooseLeaderMm, Math.Max(maxLeaderMm, 3000.0));
            double cellMm = Math.Max(100.0, tailRadiusMm);

            // Seed BFS with loose leader endpoints inside the label's text zone.
            Queue<ChainState> queue = new Queue<ChainState>();
            HashSet<long> visited = new HashSet<long>();

            int cx0 = CellCoord(label.XMm, GridCellMm);
            int cy0 = CellCoord(label.YMm, GridCellMm);
            int span = Math.Max(1, (int)Math.Ceiling(cellMm / GridCellMm));

            for (int dx = -span; dx <= span; dx++)
            {
                for (int dy = -span; dy <= span; dy++)
                {
                    List<EndpointRef> refs;
                    if (!endpointGrid.TryGetValue(Pack(cx0 + dx, cy0 + dy), out refs))
                    {
                        continue;
                    }
                    foreach (EndpointRef ep in refs)
                    {
                        CadLeaderPath path = loosePaths[ep.PathIndex];
                        LabelPoint startPt = ep.AtEnd ? path.Vertices[path.Vertices.Count - 1] : path.Vertices[0];
                        double dTail = DistMm(label.XMm, label.YMm, startPt.XMm, startPt.YMm);
                        if (dTail > tailRadiusMm)
                        {
                            continue;
                        }
                        long stateKey = ((long)ep.PathIndex << 2) | (ep.AtEnd ? 1L : 0L);
                        if (!visited.Add(stateKey))
                        {
                            continue;
                        }
                        double segLen = PathLengthMm(path.Vertices);
                        if (segLen < MinLooseLeaderMm || segLen > limitMm)
                        {
                            continue;
                        }
                        LabelPoint endPt = ep.AtEnd ? path.Vertices[0] : path.Vertices[path.Vertices.Count - 1];
                        LabelPoint prevPt = ep.AtEnd
                            ? (path.Vertices.Count >= 2 ? path.Vertices[1] : endPt)
                            : (path.Vertices.Count >= 2 ? path.Vertices[path.Vertices.Count - 2] : endPt);
                        queue.Enqueue(new ChainState
                        {
                            Hops = 1,
                            TotalLenMm = segLen,
                            Tip = endPt,
                            Prev = prevPt,
                            LastPathIndex = ep.PathIndex
                        });
                    }
                }
            }

            if (queue.Count == 0)
            {
                return tips;
            }

            double bestTipDist = double.MaxValue;
            LabelPoint bestTip = null;
            double secondTipDist = double.MaxValue;

            while (queue.Count > 0)
            {
                ChainState state = queue.Dequeue();
                double reach = DistMm(label.XMm, label.YMm, state.Tip.XMm, state.Tip.YMm);
                if (reach >= minReachMm && reach <= limitMm)
                {
                    double hitDistMm;
                    if (TipHitsRun(state.Tip, state.Prev, segments, pointMapper, out hitDistMm))
                    {
                        if (hitDistMm < bestTipDist)
                        {
                            secondTipDist = bestTipDist;
                            bestTipDist = hitDistMm;
                            bestTip = state.Tip;
                        }
                        else if (hitDistMm < secondTipDist)
                        {
                            secondTipDist = hitDistMm;
                        }
                        continue;
                    }
                }

                if (state.Hops >= MaxChainHops || state.TotalLenMm >= limitMm)
                {
                    continue;
                }

                int ecx = CellCoord(state.Tip.XMm, GridCellMm);
                int ecy = CellCoord(state.Tip.YMm, GridCellMm);
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        List<EndpointRef> refs;
                        if (!endpointGrid.TryGetValue(Pack(ecx + dx, ecy + dy), out refs))
                        {
                            continue;
                        }
                        foreach (EndpointRef ep in refs)
                        {
                            if (ep.PathIndex == state.LastPathIndex)
                            {
                                continue;
                            }
                            CadLeaderPath next = loosePaths[ep.PathIndex];
                            LabelPoint nextStart = ep.AtEnd ? next.Vertices[next.Vertices.Count - 1] : next.Vertices[0];
                            if (DistMm(state.Tip.XMm, state.Tip.YMm, nextStart.XMm, nextStart.YMm) > ChainSnapMm)
                            {
                                continue;
                            }
                            long stateKey = ((long)ep.PathIndex << 2) | (ep.AtEnd ? 1L : 0L);
                            if (!visited.Add(stateKey))
                            {
                                continue;
                            }
                            double nextLen = PathLengthMm(next.Vertices);
                            if (nextLen < MinLooseLeaderMm || state.TotalLenMm + nextLen > limitMm)
                            {
                                continue;
                            }
                            LabelPoint nextEnd = ep.AtEnd ? next.Vertices[0] : next.Vertices[next.Vertices.Count - 1];
                            LabelPoint nextPrev = ep.AtEnd
                                ? (next.Vertices.Count >= 2 ? next.Vertices[1] : nextEnd)
                                : (next.Vertices.Count >= 2 ? next.Vertices[next.Vertices.Count - 2] : nextEnd);
                            queue.Enqueue(new ChainState
                            {
                                Hops = state.Hops + 1,
                                TotalLenMm = state.TotalLenMm + nextLen,
                                Tip = nextEnd,
                                Prev = nextPrev,
                                LastPathIndex = ep.PathIndex
                            });
                        }
                    }
                }
            }

            if (bestTip != null && !(secondTipDist < bestTipDist * 1.2 + 5.0 && secondTipDist <= 220.0))
            {
                tips.Add(new LabelPoint
                {
                    XMm = bestTip.XMm,
                    YMm = bestTip.YMm,
                    Source = AnchorPolylineLeader
                });
            }
            return tips;
        }

        /// <summary>Builds a spatial endpoint index over non-LEADER loose LINE/LWPOLYLINE paths.</summary>
        public static List<CadLeaderPath> BuildLooseLeaderIndex(
            LabelSet labels,
            out Dictionary<long, List<EndpointRef>> grid)
        {
            grid = new Dictionary<long, List<EndpointRef>>();
            List<CadLeaderPath> loose = new List<CadLeaderPath>();
            if (labels == null || labels.LeaderPaths == null)
            {
                return loose;
            }
            foreach (CadLeaderPath path in labels.LeaderPaths)
            {
                if (path == null || path.Vertices == null || path.Vertices.Count < 2 || path.Vertices.Count > 5)
                {
                    continue;
                }
                if (string.Equals(path.Kind, "LEADER", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                double len = PathLengthMm(path.Vertices);
                if (len < MinLooseLeaderMm || len > MaxLooseLeaderMm)
                {
                    continue;
                }
                int idx = loose.Count;
                loose.Add(path);
                LabelPoint a = path.Vertices[0];
                LabelPoint b = path.Vertices[path.Vertices.Count - 1];
                AddRef(grid, CellKey(a.XMm, a.YMm, GridCellMm), new EndpointRef { PathIndex = idx, AtEnd = false });
                AddRef(grid, CellKey(b.XMm, b.YMm, GridCellMm), new EndpointRef { PathIndex = idx, AtEnd = true });
            }
            return loose;
        }

        /// <summary>
        /// Enriches traced segments with DWG linetype and ACI color from LabelSet.LineSemantics
        /// using the winning alignment transform. Returns how many segments received metadata.
        /// </summary>
        public static int EnrichSegmentsWithSemantics(
            IList<CadSegment> segments,
            LabelSet labels,
            Func<double, double, TracePoint> pointMapper)
        {
            if (segments == null || segments.Count == 0 || labels == null || pointMapper == null)
            {
                return 0;
            }
            bool hasLines = labels.LineSemantics != null && labels.LineSemantics.Count > 0;
            bool hasHatches = labels.HatchBoxes != null && labels.HatchBoxes.Count > 0;
            if (!hasLines && !hasHatches)
            {
                return 0;
            }

            // Spatial grid over mapped line midpoints (in feet -> cell size 2000 mm).
            const double cellFeet = 2000.0 / 304.8;
            Dictionary<long, List<MappedMeta>> grid = new Dictionary<long, List<MappedMeta>>();
            if (hasLines)
            {
                foreach (CadLineMeta meta in labels.LineSemantics)
                {
                    if (meta == null)
                    {
                        continue;
                    }
                    TracePoint p1 = pointMapper(meta.X1Mm, meta.Y1Mm);
                    TracePoint p2 = pointMapper(meta.X2Mm, meta.Y2Mm);
                    double lenMm = GeometryMath.LengthMm2D(p1, p2);
                    if (lenMm < 25.0)
                    {
                        continue;
                    }
                    MappedMeta mapped = new MappedMeta
                    {
                        A = p1,
                        B = p2,
                        Dir = GeometryMath.Direction(p1, p2),
                        Meta = meta
                    };
                    // Register in midpoint and endpoints so long duct lines are always found.
                    AddMapped(grid, CellKeyFeet((p1.X + p2.X) * 0.5, (p1.Y + p2.Y) * 0.5, cellFeet), mapped);
                    AddMapped(grid, CellKeyFeet(p1.X, p1.Y, cellFeet), mapped);
                    AddMapped(grid, CellKeyFeet(p2.X, p2.Y, cellFeet), mapped);
                }
            }

            int enriched = 0;
            foreach (CadSegment seg in segments)
            {
                if (seg == null)
                {
                    continue;
                }
                if (!string.IsNullOrEmpty(seg.LineTypeName) && seg.ColorIndex > 0)
                {
                    continue;
                }
                bool isPaired = string.Equals(seg.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase);
                double offsetLimitMm = isPaired
                    ? Math.Max(100.0, (seg.WidthMm ?? 400.0) * 0.5 + 80.0)
                    : 65.0;

                TracePoint segDir = GeometryMath.Direction(seg.Start, seg.End);
                TracePoint segMid = GeometryMath.Midpoint(seg.Start, seg.End);
                int cx = (int)Math.Floor(segMid.X / cellFeet);
                int cy = (int)Math.Floor(segMid.Y / cellFeet);
                int span = Math.Max(1, (int)Math.Ceiling((offsetLimitMm / 304.8) / cellFeet));

                double bestScore = double.MaxValue;
                CadLineMeta bestMeta = null;

                for (int dx = -span; dx <= span; dx++)
                {
                    for (int dy = -span; dy <= span; dy++)
                    {
                        List<MappedMeta> bucket;
                        if (!grid.TryGetValue(Pack(cx + dx, cy + dy), out bucket))
                        {
                            continue;
                        }
                        foreach (MappedMeta item in bucket)
                        {
                            double angle = GeometryMath.AngleDeg(segDir, item.Dir);
                            double parallel = Math.Min(angle, 180.0 - angle);
                            if (parallel > 6.0)
                            {
                                continue;
                            }
                            double distMm = TracePoint.FeetToMm(GeometryMath.PointToSegmentDistance(segMid, item.A, item.B));
                            if (distMm > offsetLimitMm)
                            {
                                continue;
                            }
                            // Favor exact centerline / edge matches with non-default linetype or color.
                            double score = distMm;
                            if (!string.IsNullOrEmpty(item.Meta.LineType)
                                && !string.Equals(item.Meta.LineType, "CONTINUOUS", StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(item.Meta.LineType, "BYLAYER", StringComparison.OrdinalIgnoreCase))
                            {
                                score -= 5.0;
                            }
                            if (score < bestScore)
                            {
                                bestScore = score;
                                bestMeta = item.Meta;
                            }
                        }
                    }
                }

                if (bestMeta != null)
                {
                    if (string.IsNullOrEmpty(seg.LineTypeName) && !string.IsNullOrEmpty(bestMeta.LineType))
                    {
                        seg.LineTypeName = bestMeta.LineType;
                    }
                    if (seg.ColorIndex < 0 && bestMeta.ColorIndex >= 1 && bestMeta.ColorIndex <= 255)
                    {
                        seg.ColorIndex = bestMeta.ColorIndex;
                    }
                    if (!string.IsNullOrEmpty(seg.LineTypeName) || seg.ColorIndex >= 1)
                    {
                        enriched++;
                    }
                }

                // Flag architectural background runs: screened gray ACI colors (8, 9, 250..254)
                // on layers with no HVAC hint. Soft signal: explicit leader arrows still win.
                if (!seg.IsArchBackground && IsGrayHalftoneColor(seg.ColorIndex)
                    && !CenterlineBuilder.ContainsHvacHint((seg.Layer ?? "").ToUpperInvariant()))
                {
                    seg.IsArchBackground = true;
                }
            }

            // Flag paired-edge runs whose midpoint sits inside a wall/column-sized DWG HATCH box
            // (solid, concrete, brick, cross-hatch walls and cores are filled; hollow ducts are not).
            if (hasHatches)
            {
                enriched += MarkHatchedBackground(segments, labels.HatchBoxes, pointMapper);
            }
            return enriched;
        }

        private static bool IsGrayHalftoneColor(short colorIndex)
        {
            return colorIndex == 8 || colorIndex == 9 || (colorIndex >= 250 && colorIndex <= 254);
        }

        private static int MarkHatchedBackground(
            IList<CadSegment> segments,
            List<CadHatchBox> hatches,
            Func<double, double, TracePoint> pointMapper)
        {
            const double cellFeet = 2000.0 / 304.8;
            Dictionary<long, List<MappedHatch>> grid = new Dictionary<long, List<MappedHatch>>();
            foreach (CadHatchBox box in hatches)
            {
                if (box == null)
                {
                    continue;
                }
                TracePoint p1 = pointMapper(box.MinXMm, box.MinYMm);
                TracePoint p2 = pointMapper(box.MaxXMm, box.MaxYMm);
                MappedHatch mh = new MappedHatch
                {
                    MinX = Math.Min(p1.X, p2.X),
                    MinY = Math.Min(p1.Y, p2.Y),
                    MaxX = Math.Max(p1.X, p2.X),
                    MaxY = Math.Max(p1.Y, p2.Y),
                    Box = box
                };
                int cx0 = (int)Math.Floor(mh.MinX / cellFeet);
                int cx1 = (int)Math.Floor(mh.MaxX / cellFeet);
                int cy0 = (int)Math.Floor(mh.MinY / cellFeet);
                int cy1 = (int)Math.Floor(mh.MaxY / cellFeet);
                // Guard against giant boxes spanning dozens of cells.
                if ((long)(cx1 - cx0 + 1) * (long)(cy1 - cy0 + 1) > 64)
                {
                    continue;
                }
                for (int cx = cx0; cx <= cx1; cx++)
                {
                    for (int cy = cy0; cy <= cy1; cy++)
                    {
                        List<MappedHatch> bucket;
                        long key = Pack(cx, cy);
                        if (!grid.TryGetValue(key, out bucket))
                        {
                            bucket = new List<MappedHatch>();
                            grid[key] = bucket;
                        }
                        bucket.Add(mh);
                    }
                }
            }

            int marked = 0;
            foreach (CadSegment seg in segments)
            {
                if (seg == null || seg.IsArchBackground
                    || !string.Equals(seg.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (CenterlineBuilder.ContainsHvacHint((seg.Layer ?? "").ToUpperInvariant()))
                {
                    continue;
                }
                TracePoint mid = GeometryMath.Midpoint(seg.Start, seg.End);
                List<MappedHatch> bucket;
                if (!grid.TryGetValue(CellKeyFeet(mid.X, mid.Y, cellFeet), out bucket))
                {
                    continue;
                }
                foreach (MappedHatch mh in bucket)
                {
                    if (mid.X < mh.MinX || mid.X > mh.MaxX || mid.Y < mh.MinY || mid.Y > mh.MaxY)
                    {
                        continue;
                    }
                    double boxShortMm = Math.Min(mh.MaxX - mh.MinX, mh.MaxY - mh.MinY) * TracePoint.MmPerFoot;
                    if (seg.WidthMm.HasValue && Math.Abs(seg.WidthMm.Value - boxShortMm) <= Math.Max(60.0, boxShortMm * 0.25))
                    {
                        seg.IsArchBackground = true;
                        marked++;
                        break;
                    }
                }
            }
            return marked;
        }

        /// <summary>
        /// True when two runs clearly have conflicting DWG visual semantics (e.g. one solid
        /// CONTINUOUS and one DASHED/HIDDEN, or two distinct active ACI colors). Used to prevent
        /// tag propagation from bleeding across adjacent supply/return lines.
        /// </summary>
        public static bool AreSemanticsConflicting(CadSegment a, CadSegment b)
        {
            if (a == null || b == null)
            {
                return false;
            }
            if (IsDashedOrHidden(a.LineTypeName) != IsDashedOrHidden(b.LineTypeName)
                && !string.IsNullOrEmpty(a.LineTypeName) && !string.IsNullOrEmpty(b.LineTypeName))
            {
                return true;
            }
            if (a.ColorIndex >= 1 && a.ColorIndex <= 255
                && b.ColorIndex >= 1 && b.ColorIndex <= 255
                && a.ColorIndex != b.ColorIndex)
            {
                return true;
            }
            return false;
        }

        public static bool IsDashedOrHidden(string lineType)
        {
            if (string.IsNullOrWhiteSpace(lineType))
            {
                return false;
            }
            string upper = lineType.Trim().ToUpperInvariant();
            return upper.IndexOf("DASH", StringComparison.Ordinal) >= 0
                || upper.IndexOf("HIDDEN", StringComparison.Ordinal) >= 0
                || upper.IndexOf("DOT", StringComparison.Ordinal) >= 0;
        }

        public static bool IsCenterLineType(string lineType)
        {
            if (string.IsNullOrWhiteSpace(lineType))
            {
                return false;
            }
            string upper = lineType.Trim().ToUpperInvariant();
            return upper.IndexOf("CENTER", StringComparison.Ordinal) >= 0
                || upper.IndexOf("CENTRE", StringComparison.Ordinal) >= 0;
        }

        public static int AnchorPriority(string source)
        {
            if (string.Equals(source, AnchorMultiLeader, StringComparison.OrdinalIgnoreCase)) return 0;
            if (string.Equals(source, AnchorLeader, StringComparison.OrdinalIgnoreCase)) return 1;
            if (string.Equals(source, AnchorPolylineLeader, StringComparison.OrdinalIgnoreCase)) return 2;
            return 3;
        }

        public static string BestAnchorSource(string a, string b)
        {
            return AnchorPriority(a) <= AnchorPriority(b) ? (a ?? "") : (b ?? "");
        }

        public static bool HasAnchorSource(LabelItem item, string source)
        {
            if (item == null || item.AnchorPoints == null)
            {
                return false;
            }
            foreach (LabelPoint pt in item.AnchorPoints)
            {
                if (pt != null && string.Equals(pt.Source, source, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        public static void AddUniqueAnchor(LabelItem item, double xMm, double yMm, string source)
        {
            if (item == null)
            {
                return;
            }
            if (item.AnchorPoints == null)
            {
                item.AnchorPoints = new List<LabelPoint>();
            }
            foreach (LabelPoint existing in item.AnchorPoints)
            {
                if (existing != null && DistMm(existing.XMm, existing.YMm, xMm, yMm) < 15.0)
                {
                    if (AnchorPriority(source) < AnchorPriority(existing.Source))
                    {
                        existing.Source = source;
                    }
                    return;
                }
            }
            item.AnchorPoints.Add(new LabelPoint { XMm = xMm, YMm = yMm, Source = source });
        }

        // ------------------------------------------------------------------ helpers

        private static bool TipHitsRun(
            LabelPoint tip,
            LabelPoint prev,
            IList<CadSegment> segments,
            Func<double, double, TracePoint> pointMapper,
            out double bestDistMm)
        {
            bestDistMm = double.MaxValue;
            TracePoint tipFt = pointMapper(tip.XMm, tip.YMm);
            TracePoint prevFt = pointMapper(prev.XMm, prev.YMm);
            TracePoint leaderDir = GeometryMath.Direction(prevFt, tipFt);

            foreach (CadSegment seg in segments)
            {
                if (seg == null)
                {
                    continue;
                }
                bool isPaired = string.Equals(seg.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase);
                double hitLimitMm = isPaired
                    ? Math.Max(220.0, (seg.WidthMm ?? 400.0) * 0.5 + 180.0)
                    : 220.0;
                double distMm = TracePoint.FeetToMm(GeometryMath.PointToSegmentDistance(tipFt, seg.Start, seg.End));
                if (distMm > hitLimitMm)
                {
                    continue;
                }
                // Reject lines running parallel on top of the duct edge (likely a continuation, not a leader).
                TracePoint segDir = GeometryMath.Direction(seg.Start, seg.End);
                double angle = GeometryMath.AngleDeg(leaderDir, segDir);
                double parallel = Math.Min(angle, 180.0 - angle);
                if (parallel < 10.0)
                {
                    continue;
                }
                double edgeDistMm = isPaired && seg.WidthMm.HasValue
                    ? Math.Max(0.0, distMm - seg.WidthMm.Value * 0.5)
                    : distMm;
                if (edgeDistMm < bestDistMm)
                {
                    bestDistMm = edgeDistMm;
                }
            }
            return bestDistMm < double.MaxValue;
        }

        private static int FindNearestLabel(
            double xMm,
            double yMm,
            List<LabelItem> items,
            Dictionary<long, List<int>> grid,
            out double bestDist,
            out double secondDist)
        {
            bestDist = double.MaxValue;
            secondDist = double.MaxValue;
            int bestIdx = -1;

            int cx = CellCoord(xMm, GridCellMm);
            int cy = CellCoord(yMm, GridCellMm);
            for (int dx = -2; dx <= 2; dx++)
            {
                for (int dy = -2; dy <= 2; dy++)
                {
                    List<int> bucket;
                    if (!grid.TryGetValue(Pack(cx + dx, cy + dy), out bucket))
                    {
                        continue;
                    }
                    foreach (int idx in bucket)
                    {
                        LabelItem item = items[idx];
                        double d = DistMm(xMm, yMm, item.XMm, item.YMm);
                        if (d < bestDist)
                        {
                            secondDist = bestDist;
                            bestDist = d;
                            bestIdx = idx;
                        }
                        else if (d < secondDist)
                        {
                            secondDist = d;
                        }
                    }
                }
            }
            return bestIdx;
        }

        private static double PathLengthMm(IList<LabelPoint> vertices)
        {
            double total = 0;
            for (int i = 0; i + 1 < vertices.Count; i++)
            {
                total += DistMm(vertices[i].XMm, vertices[i].YMm, vertices[i + 1].XMm, vertices[i + 1].YMm);
            }
            return total;
        }

        private static double DistMm(double x1, double y1, double x2, double y2)
        {
            double dx = x1 - x2;
            double dy = y1 - y2;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static int CellCoord(double v, double cellSize)
        {
            return (int)Math.Floor(v / cellSize);
        }

        private static long CellKey(double x, double y, double cellSize)
        {
            return Pack(CellCoord(x, cellSize), CellCoord(y, cellSize));
        }

        private static long CellKeyFeet(double x, double y, double cellFeet)
        {
            return Pack((int)Math.Floor(x / cellFeet), (int)Math.Floor(y / cellFeet));
        }

        private static long Pack(int cx, int cy)
        {
            return ((long)cx << 32) ^ (uint)cy;
        }

        private static void AddToGrid(Dictionary<long, List<int>> grid, long key, int idx)
        {
            List<int> bucket;
            if (!grid.TryGetValue(key, out bucket))
            {
                bucket = new List<int>();
                grid[key] = bucket;
            }
            bucket.Add(idx);
        }

        private static void AddRef(Dictionary<long, List<EndpointRef>> grid, long key, EndpointRef ep)
        {
            List<EndpointRef> bucket;
            if (!grid.TryGetValue(key, out bucket))
            {
                bucket = new List<EndpointRef>();
                grid[key] = bucket;
            }
            bucket.Add(ep);
        }

        private static void AddMapped(Dictionary<long, List<MappedMeta>> grid, long key, MappedMeta mapped)
        {
            List<MappedMeta> bucket;
            if (!grid.TryGetValue(key, out bucket))
            {
                bucket = new List<MappedMeta>();
                grid[key] = bucket;
            }
            bucket.Add(mapped);
        }

        public sealed class EndpointRef
        {
            public int PathIndex;
            public bool AtEnd;
        }

        private sealed class ChainState
        {
            public int Hops;
            public double TotalLenMm;
            public LabelPoint Tip;
            public LabelPoint Prev;
            public int LastPathIndex;
        }

        private sealed class MappedMeta
        {
            public TracePoint A;
            public TracePoint B;
            public TracePoint Dir;
            public CadLineMeta Meta;
        }

        private sealed class MappedHatch
        {
            public double MinX;
            public double MinY;
            public double MaxX;
            public double MaxY;
            public CadHatchBox Box;
        }
    }
}
