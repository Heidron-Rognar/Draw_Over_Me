using System;
using System.Collections.Generic;
using System.Globalization;
using FlowTrace.Core.Cad;
using FlowTrace.Core.Config;
using FlowTrace.Core.Geometry;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Tags
{
    /// <summary>Outcome of a tag-anchored seeding pass. <see cref="Seeded"/> holds every run a tag landed on.</summary>
    public sealed class TagAnchoredResult
    {
        public TagMatchSummary Summary { get; set; } = new TagMatchSummary();
        public bool HasUsableTags { get; set; }
        public HashSet<CadSegment> Seeded { get; set; } = new HashSet<CadSegment>();
    }

    /// <summary>
    /// Tag-anchored tracing: read the drawing's tags FIRST, then draw only over the geometry each
    /// tag actually names.
    ///
    /// The older geometry-first sweep candidates every line in the drawing (walls pair up into
    /// "ducts", grids become "pipes") and then tries to attach tags to that haystack, so a tag
    /// lands on whichever background line happens to be nearest and propagation spreads the
    /// mistake along connected walls. This tracer inverts the order:
    ///
    ///   1. Parse every label into {system, kind, size} ("SAD 450 x 200" -> duct-supply 450x200,
    ///      "CHWP 400 dia" / "CHWS Ø200" -> chilled-water pipe, bare "600x400" -> rectangular duct).
    ///   2. For each tag (or its leader-arrow tip), look for geometry OF THE SHAPE THE TAG DESCRIBES:
    ///      a rectangular tag only seeds paired edges whose measured gap matches the tag width
    ///      (or height); a CHWP tag only seeds a single pipe line - or, when two CHW pipes were
    ///      drawn as a double line and paired into one fake "duct", the ONE edge of that pair the
    ///      tag sits on, never the centreline between the two pipes.
    ///   3. Greedily assign tags to their best matching run (leader arrows first, then by score),
    ///      refusing ambiguous landings exactly like the proximity matcher does.
    ///
    /// Everything not seeded here is left undrawn by the caller (apart from untagged continuations
    /// a seeded run reaches along its own elbows - see SystemDetector.PropagateTagsAlongRuns).
    /// Walls, grids and door swings therefore never appear just because they are parallel lines.
    /// </summary>
    public static class TagAnchoredTracer
    {
        private sealed class TagCandidate
        {
            public LabelItem Label;
            public SizeParser.SizeResult Size;
            public bool HasSize;
            public bool HasSystem;
            public TraceSystem TagSystem;
            public bool SideAssumed;
        }

        private sealed class Proposal
        {
            public TagCandidate Tag;
            public int TagIndex;
            public int AnchorIndex;
            public bool ByArrow;
            public bool Pass2;
            public CadSegment Segment;      // centreline segment, or the paired source segment for a pair-edge proposal
            public bool IsPairEdge;
            public RawEdgePair Pair;        // pair-edge proposals only
            public int PairSide;            // 0 = A edge, 1 = B edge
            public double Score;
            public double DistanceMm;       // effective distance to the geometry the tag describes
            public int Tier;
        }

        private sealed class AnchorWork
        {
            public TagCandidate Tag;
            public int TagIndex;
            public int AnchorIndex;
            public bool ByArrow;
            public List<Proposal> Proposals = new List<Proposal>();
            public bool Ambiguous;
        }

        public static TagAnchoredResult Apply(
            List<CadSegment> candidates,
            LabelSet labels,
            CadImportInfo import,
            FlowTraceConfig config)
        {
            TagAnchoredResult result = new TagAnchoredResult();
            TagMatchSummary summary = result.Summary;
            summary.TagAnchored = true;
            if (labels != null)
            {
                summary.SourceFile = labels.SourceFile ?? "";
                summary.Kind = labels.Kind ?? "";
                summary.Units = labels.Units ?? "";
                if (labels.Warnings != null)
                {
                    summary.Notes.AddRange(labels.Warnings);
                }
            }

            if (candidates == null || candidates.Count == 0 || labels == null || labels.Items == null || labels.Items.Count == 0)
            {
                summary.Notes.Add("Tag-anchored tracing needs traced geometry and a readable tag file; neither was available.");
                return result;
            }

            summary.LabelsRead = labels.Items.Count;

            TagsOptions options = (config == null ? null : config.Tags) ?? new TagsOptions();
            double maxDistance = options.MaxDistanceMm > 0 ? options.MaxDistanceMm : 500;
            double maxLeader = Math.Max(maxDistance, options.MaxLeaderMm > 0 ? options.MaxLeaderMm : 3000);
            double arrowLimit = Math.Min(maxLeader, Math.Max(maxDistance, 800.0));

            List<LabelItem> effectiveLabels = TagMatcher.CombineSplitLabels(labels.Items);
            List<TagCandidate> tags = BuildTagCandidates(effectiveLabels, config, summary);
            if (tags.Count == 0)
            {
                summary.Notes.Add("Tag-anchored tracing: none of the " + summary.LabelsRead
                    + " label(s) named a duct or CHW pipe system/size, so there is nothing to anchor on.");
                return result;
            }
            result.HasUsableTags = true;

            // Placement: try each alignment the same way the proximity matcher does (link
            // transform, then raw coordinates, then bounds-fit) and keep the one that seeds
            // the most tags onto shape-matching geometry.
            string requested = TagMatcher.NormalizeMode(options.Alignment);
            List<string> modes = new List<string>();
            if (requested == TagMatcher.ModeAuto)
            {
                if (import != null && import.Transform != null && !import.Transform.IsIdentity)
                {
                    modes.Add(TagMatcher.ModeImportTransform);
                }
                modes.Add(TagMatcher.ModeIdentity);
                modes.Add(TagMatcher.ModeBoundsFit);
            }
            else
            {
                modes.Add(requested);
            }

            Func<double, double, TracePoint> mapper = null;
            string bestMode = "";
            int bestCount = -1;
            foreach (string mode in modes)
            {
                Func<double, double, TracePoint> candidateMapper = BuildMapper(mode, import, tags, candidates);
                if (candidateMapper == null)
                {
                    continue;
                }
                int count = CountSeedable(candidates, tags, candidateMapper, maxDistance, arrowLimit);
                if (count > bestCount)
                {
                    bestCount = count;
                    mapper = candidateMapper;
                    bestMode = mode;
                }
            }

            if (mapper == null)
            {
                summary.Notes.Add("Tag-anchored tracing: no usable placement for the tags (alignment '" + requested + "').");
                result.HasUsableTags = false;
                return result;
            }

            summary.Alignment = bestMode;
            if (requested == TagMatcher.ModeAuto && bestMode == TagMatcher.ModeBoundsFit)
            {
                summary.Notes.Add("Tags placed with the 'bounds-fit' alignment (drawing coordinates scaled onto the traced runs).");
            }

            // DWG semantics (linetype / colour / hatch backgrounds) and loose hand-drawn leaders,
            // exactly as the proximity matcher enriches its candidates - before any tag lands.
            int enriched = DwgCompanionEngine.EnrichSegmentsWithSemantics(candidates, labels, mapper);
            if (enriched > 0)
            {
                summary.SemanticsEnriched = enriched;
            }
            LinkLooseLeaders(candidates, labels, tags, mapper, maxLeader, summary);

            LayerMatcher layerMatcher = new LayerMatcher(config);
            List<CadSegment> snapshot = new List<CadSegment>(candidates);
            Dictionary<CadSegment, int> segIndex = new Dictionary<CadSegment, int>(snapshot.Count);
            for (int i = 0; i < snapshot.Count; i++)
            {
                if (snapshot[i] != null && !segIndex.ContainsKey(snapshot[i]))
                {
                    segIndex[snapshot[i]] = i;
                }
            }

            List<AnchorWork> anchors = BuildAnchorWork(snapshot, tags, mapper, layerMatcher, maxLeader, arrowLimit, maxDistance, options);
            int anchorJobs = anchors.Count;
            int sizeJobs = 0;
            foreach (AnchorWork work in anchors)
            {
                if (work.Tag.HasSize)
                {
                    sizeJobs++;
                }
            }
            summary.LabelsWithSize = sizeJobs;

            HashSet<CadSegment> seeded = result.Seeded;
            HashSet<CadSegment> usedSegments = new HashSet<CadSegment>();
            HashSet<CadSegment> pairEdgeConsumed = new HashSet<CadSegment>();
            HashSet<string> usedPairSides = new HashSet<string>();
            HashSet<string> assignedAnchors = new HashSet<string>();
            List<Proposal> all = new List<Proposal>();
            foreach (AnchorWork work in anchors)
            {
                all.AddRange(work.Proposals);
            }
            all.Sort(delegate(Proposal a, Proposal b)
            {
                int byScore = a.Score.CompareTo(b.Score);
                return byScore != 0 ? byScore : a.DistanceMm.CompareTo(b.DistanceMm);
            });

            // Pass 1: tags on (or arrow-pinned to) their geometry.
            foreach (Proposal proposal in all)
            {
                string anchorKey = proposal.TagIndex + ":" + proposal.AnchorIndex;
                if (assignedAnchors.Contains(anchorKey))
                {
                    continue;
                }
                AnchorWork work = anchors[AnchorPosition(anchors, proposal)];
                if (work.Ambiguous && !options.AllowAmbiguous)
                {
                    continue;
                }
                double limit = proposal.ByArrow ? arrowLimit : maxDistance;
                if (proposal.DistanceMm > limit)
                {
                    continue;
                }
                if (TryAssign(proposal, candidates, snapshot, segIndex, layerMatcher, config, summary,
                    seeded, usedSegments, pairEdgeConsumed, usedPairSides))
                {
                    assignedAnchors.Add(anchorKey);
                }
            }

            // Pass 2: leader-distance tags (text sitting away from its run). Only a clear winner
            // may land from this far out, and it is flagged 'size tag by leader'.
            foreach (AnchorWork work in anchors)
            {
                if (work.Ambiguous && !options.AllowAmbiguous)
                {
                    continue;
                }
                string anchorKey = work.TagIndex + ":" + work.AnchorIndex;
                if (assignedAnchors.Contains(anchorKey) || work.Proposals.Count == 0)
                {
                    continue;
                }
                Proposal best = null;
                Proposal second = null;
                foreach (Proposal proposal in work.Proposals)
                {
                    if (proposal.DistanceMm > maxLeader)
                    {
                        continue;
                    }
                    if (TargetUnavailable(proposal, usedSegments, pairEdgeConsumed, usedPairSides, segIndex))
                    {
                        continue;
                    }
                    if (best == null || proposal.Score < best.Score)
                    {
                        second = best;
                        best = proposal;
                    }
                    else if (second == null || proposal.Score < second.Score)
                    {
                        second = proposal;
                    }
                }
                if (best == null)
                {
                    continue;
                }
                if (second != null && !SameTarget(best, second) && best.Score > second.Score * 0.66)
                {
                    continue;
                }
                best.Pass2 = true;
                if (TryAssign(best, candidates, snapshot, segIndex, layerMatcher, config, summary,
                    seeded, usedSegments, pairEdgeConsumed, usedPairSides))
                {
                    assignedAnchors.Add(anchorKey);
                }
            }

            int ambiguousJobs = 0;
            foreach (AnchorWork work in anchors)
            {
                if (work.Ambiguous && !assignedAnchors.Contains(work.TagIndex + ":" + work.AnchorIndex))
                {
                    ambiguousJobs++;
                }
            }
            summary.Ambiguous = ambiguousJobs;
            summary.Unmatched = Math.Max(0, anchorJobs - summary.Applied - ambiguousJobs);
            summary.AnchoredSeeds = summary.Applied;

            if (summary.Unmatched > 0)
            {
                List<string> examples = new List<string>();
                foreach (AnchorWork work in anchors)
                {
                    if (assignedAnchors.Contains(work.TagIndex + ":" + work.AnchorIndex))
                    {
                        continue;
                    }
                    string text = work.Tag.Label == null ? "" : (work.Tag.Label.Text ?? "").Trim();
                    if (text.Length > 0 && !examples.Contains(text))
                    {
                        examples.Add(text);
                    }
                    if (examples.Count >= 5)
                    {
                        break;
                    }
                }
                summary.Notes.Add(string.Format(CultureInfo.InvariantCulture,
                    "Tag-anchored tracing: {0} tag(s) did not land on matching duct/CHW geometry (e.g. {1}). Check the tag placement (Size tags > alignment) or link the DWG instead of importing it.",
                    summary.Unmatched, string.Join("', '", examples.ToArray())));
            }
            if (summary.Applied == 0)
            {
                summary.Notes.Add("Tag-anchored tracing: tags were read, but none of them sits on geometry of the shape it describes, so nothing was drawn over.");
            }

            return result;
        }

        // ------------------------------------------------------------------ tag parsing

        private static List<TagCandidate> BuildTagCandidates(List<LabelItem> labels, FlowTraceConfig config, TagMatchSummary summary)
        {
            List<TagCandidate> tags = new List<TagCandidate>();
            bool useTagText = config == null || config.Detection == null || !config.Detection.Enabled || config.Detection.UseTagText;
            int ignored = 0;
            foreach (LabelItem label in labels)
            {
                if (label == null || !label.HasText)
                {
                    continue;
                }
                TraceSystem system = TraceSystem.Unknown;
                bool sideAssumed;
                bool hasSystem = false;
                if (useTagText
                    && SystemDetector.TryFromTagText(label.Text, out system, out sideAssumed)
                    && TraceSystems.IsTraceable(system))
                {
                    hasSystem = true;
                }
                else
                {
                    sideAssumed = false;
                }

                SizeParser.SizeResult size = SizeParser.ParseTag(label.Text, hasSystem && system.IsPipe());
                if (size.IsEmpty && !hasSystem)
                {
                    // Room names, door schedules, grid bubbles... not a duct or CHW tag.
                    ignored++;
                    continue;
                }
                tags.Add(new TagCandidate
                {
                    Label = label,
                    Size = size,
                    HasSize = !size.IsEmpty,
                    HasSystem = hasSystem,
                    TagSystem = hasSystem ? system : TraceSystem.Unknown,
                    SideAssumed = hasSystem && sideAssumed
                });
            }
            if (ignored > 0)
            {
                summary.Notes.Add(ignored + " label(s) ignored by tag-anchored tracing (no duct/CHW system or size in the text).");
            }
            return tags;
        }

        // ------------------------------------------------------------------ placement

        private static Func<double, double, TracePoint> BuildMapper(
            string mode,
            CadImportInfo import,
            List<TagCandidate> tags,
            IList<CadSegment> segments)
        {
            switch (mode)
            {
                case TagMatcher.ModeImportTransform:
                    if (import == null || import.Transform == null)
                    {
                        return null;
                    }
                    CadTransform transform = import.Transform;
                    return delegate(double xMm, double yMm)
                    {
                        return transform.ApplyPlan(xMm / 304.8, yMm / 304.8);
                    };

                case TagMatcher.ModeIdentity:
                    return delegate(double xMm, double yMm)
                    {
                        return new TracePoint(xMm / 304.8, yMm / 304.8, 0);
                    };

                case TagMatcher.ModeBoundsFit:
                    {
                        double scale;
                        double offsetX;
                        double offsetY;
                        if (!TryFitBounds(tags, segments, out scale, out offsetX, out offsetY))
                        {
                            return null;
                        }
                        return delegate(double xMm, double yMm)
                        {
                            double x = xMm / 304.8 * scale + offsetX;
                            double y = yMm / 304.8 * scale + offsetY;
                            return new TracePoint(x, y, 0);
                        };
                    }

                default:
                    return null;
            }
        }

        private static bool TryFitBounds(
            List<TagCandidate> tags,
            IList<CadSegment> segments,
            out double scale,
            out double offsetX,
            out double offsetY)
        {
            scale = 1;
            offsetX = 0;
            offsetY = 0;

            double labelMinX = double.MaxValue;
            double labelMinY = double.MaxValue;
            double labelMaxX = double.MinValue;
            double labelMaxY = double.MinValue;
            foreach (TagCandidate tag in tags)
            {
                if (tag.Label == null)
                {
                    continue;
                }
                labelMinX = Math.Min(labelMinX, tag.Label.XMm);
                labelMinY = Math.Min(labelMinY, tag.Label.YMm);
                labelMaxX = Math.Max(labelMaxX, tag.Label.XMm);
                labelMaxY = Math.Max(labelMaxY, tag.Label.YMm);
            }

            double segMinX = double.MaxValue;
            double segMinY = double.MaxValue;
            double segMaxX = double.MinValue;
            double segMaxY = double.MinValue;
            foreach (CadSegment segment in segments)
            {
                if (segment == null)
                {
                    continue;
                }
                segMinX = Math.Min(segMinX, TracePoint.FeetToMm(segment.Start.X));
                segMinY = Math.Min(segMinY, TracePoint.FeetToMm(segment.Start.Y));
                segMaxX = Math.Max(segMaxX, TracePoint.FeetToMm(segment.End.X));
                segMaxY = Math.Max(segMaxY, TracePoint.FeetToMm(segment.End.Y));
            }

            double labelWidth = labelMaxX - labelMinX;
            double labelHeight = labelMaxY - labelMinY;
            double segmentWidth = segMaxX - segMinX;
            double segmentHeight = segMaxY - segMinY;
            if (labelWidth < 1000 || labelHeight < 1000 || segmentWidth < 1000 || segmentHeight < 1000)
            {
                return false;
            }

            double scaleX = segmentWidth / labelWidth;
            double scaleY = segmentHeight / labelHeight;
            if (scaleX <= 0 || scaleY <= 0)
            {
                return false;
            }
            if (Math.Abs(scaleX - scaleY) / Math.Max(scaleX, scaleY) > 0.05)
            {
                return false;
            }

            scale = (scaleX + scaleY) / 2.0;
            offsetX = TracePoint.MmToFeet(segMinX - labelMinX * scale);
            offsetY = TracePoint.MmToFeet(segMinY - labelMinY * scale);
            return true;
        }

        private static void LinkLooseLeaders(
            List<CadSegment> candidates,
            LabelSet labels,
            List<TagCandidate> tags,
            Func<double, double, TracePoint> mapper,
            double maxLeader,
            TagMatchSummary summary)
        {
            Dictionary<long, List<DwgCompanionEngine.EndpointRef>> looseGrid;
            List<CadLeaderPath> loosePaths = DwgCompanionEngine.BuildLooseLeaderIndex(labels, out looseGrid);
            if (loosePaths.Count == 0)
            {
                return;
            }
            int linked = 0;
            foreach (TagCandidate tag in tags)
            {
                if (tag.Label == null || tag.Label.HasAnchor)
                {
                    continue;
                }
                List<LabelPoint> tips = DwgCompanionEngine.FindPolylineLeaderTips(
                    tag.Label, loosePaths, looseGrid, candidates, mapper, maxLeader);
                if (tips.Count > 0)
                {
                    DwgCompanionEngine.AddUniqueAnchor(tag.Label, tips[0].XMm, tips[0].YMm, DwgCompanionEngine.AnchorPolylineLeader);
                    linked++;
                }
            }
            if (linked > 0)
            {
                summary.Notes.Add(linked + " tag(s) linked via loose leader line(s)/polyline(s).");
            }
        }

        // ------------------------------------------------------------------ seeding

        private static int CountSeedable(
            List<CadSegment> candidates,
            List<TagCandidate> tags,
            Func<double, double, TracePoint> mapper,
            double maxDistance,
            double arrowLimit)
        {
            LayerMatcher matcher = null;
            int count = 0;
            for (int t = 0; t < tags.Count; t++)
            {
                TagCandidate tag = tags[t];
                foreach (AnchorJob job in AnchorJobs(tag))
                {
                    TracePoint point = job.HasAnchor
                        ? mapper(job.Anchor.XMm, job.Anchor.YMm)
                        : mapper(tag.Label.XMm, tag.Label.YMm);
                    List<Proposal> proposals = Evaluate(point, job.HasAnchor, tag, t, job.Index, candidates, matcher, maxDistance * 6.0);
                    double limit = job.HasAnchor ? arrowLimit : maxDistance;
                    foreach (Proposal proposal in proposals)
                    {
                        if (proposal.DistanceMm <= limit)
                        {
                            count++;
                            break;
                        }
                    }
                }
            }
            return count;
        }

        private sealed class AnchorJob
        {
            public int Index;
            public bool HasAnchor;
            public LabelPoint Anchor;
        }

        private static List<AnchorJob> AnchorJobs(TagCandidate tag)
        {
            List<AnchorJob> jobs = new List<AnchorJob>();
            if (tag.Label != null && tag.Label.HasAnchor)
            {
                for (int i = 0; i < tag.Label.AnchorPoints.Count; i++)
                {
                    if (tag.Label.AnchorPoints[i] != null)
                    {
                        jobs.Add(new AnchorJob { Index = i, HasAnchor = true, Anchor = tag.Label.AnchorPoints[i] });
                    }
                }
            }
            if (jobs.Count == 0)
            {
                jobs.Add(new AnchorJob { Index = 0, HasAnchor = false });
            }
            return jobs;
        }

        private static List<AnchorWork> BuildAnchorWork(
            List<CadSegment> snapshot,
            List<TagCandidate> tags,
            Func<double, double, TracePoint> mapper,
            LayerMatcher layerMatcher,
            double maxLeader,
            double arrowLimit,
            double maxDistance,
            TagsOptions options)
        {
            List<AnchorWork> works = new List<AnchorWork>();
            for (int t = 0; t < tags.Count; t++)
            {
                TagCandidate tag = tags[t];
                foreach (AnchorJob job in AnchorJobs(tag))
                {
                    TracePoint point = job.HasAnchor
                        ? mapper(job.Anchor.XMm, job.Anchor.YMm)
                        : mapper(tag.Label.XMm, tag.Label.YMm);
                    AnchorWork work = new AnchorWork
                    {
                        Tag = tag,
                        TagIndex = t,
                        AnchorIndex = job.Index,
                        ByArrow = job.HasAnchor,
                        Proposals = Evaluate(point, job.HasAnchor, tag, t, job.Index, snapshot, layerMatcher, maxLeader)
                    };
                    work.Ambiguous = IsAmbiguous(work, job.HasAnchor ? arrowLimit : maxDistance);
                    works.Add(work);
                }
            }
            return works;
        }

        private static int AnchorPosition(List<AnchorWork> anchors, Proposal proposal)
        {
            for (int i = 0; i < anchors.Count; i++)
            {
                if (anchors[i].TagIndex == proposal.TagIndex && anchors[i].AnchorIndex == proposal.AnchorIndex)
                {
                    return i;
                }
            }
            return -1;
        }

        /// <summary>
        /// Every run of the shape this tag describes, nearest first. A rectangular tag scores
        /// paired edges whose gap matches the tag; a pipe tag scores single lines and the nearer
        /// edge of a double-line pair - never the centreline between two parallel pipes.
        /// </summary>
        private static List<Proposal> Evaluate(
            TracePoint point,
            bool byArrow,
            TagCandidate tag,
            int tagIndex,
            int anchorIndex,
            IList<CadSegment> segments,
            LayerMatcher layerMatcher,
            double limitMm)
        {
            List<Proposal> proposals = new List<Proposal>();
            bool rectTag = tag.HasSize && tag.Size != null && tag.Size.RectHint;
            bool diaTag = tag.HasSize && tag.Size != null && tag.Size.DiameterHint;
            bool pipeTag = tag.HasSystem && tag.TagSystem.IsPipe();
            bool ductTag = tag.HasSystem && tag.TagSystem.IsDuct();

            foreach (CadSegment seg in segments)
            {
                if (seg == null)
                {
                    continue;
                }
                TracePoint dir = GeometryMath.Direction(seg.Start, seg.End);
                if (dir.X == 0 && dir.Y == 0)
                {
                    continue;
                }
                double lenMm = seg.LengthMm;
                double tMm = TracePoint.FeetToMm(GeometryMath.Projection(seg.Start, dir, point));
                if (tMm < -limitMm || tMm > lenMm + limitMm)
                {
                    continue;
                }
                double dSegMm = TracePoint.FeetToMm(GeometryMath.PointToSegmentDistance(point, seg.Start, seg.End));
                bool paired = string.Equals(seg.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase);

                double adjustment = 0;
                if (seg.IsArchBackground && !byArrow)
                {
                    adjustment += 400;
                }
                if (layerMatcher != null && tag.HasSystem)
                {
                    LayerMatch match = layerMatcher.Match(seg.Layer);
                    if (!match.Ignored && TraceSystems.IsTraceable(match.System))
                    {
                        adjustment += match.System == tag.TagSystem ? -60 : 120;
                    }
                }
                if (!byArrow && tag.Label != null && tag.Label.HeightMm > 0 && lenMm >= 150)
                {
                    double segAngle = Math.Atan2(seg.End.Y - seg.Start.Y, seg.End.X - seg.Start.X) * 180.0 / Math.PI;
                    double diff = AngleDiffMod180(tag.Label.RotationDeg, segAngle);
                    if (diff <= 15)
                    {
                        adjustment -= 40;
                    }
                    else if (diff >= 75)
                    {
                        adjustment += 40;
                    }
                }

                if (paired)
                {
                    double gap = seg.WidthMm.HasValue ? seg.WidthMm.Value : 0;
                    double effDist = Math.Max(0, dSegMm - gap * 0.5);

                    if (pipeTag)
                    {
                        AddPairEdgeProposal(proposals, point, seg, tag, tagIndex, anchorIndex, byArrow, limitMm, adjustment);
                        continue;
                    }

                    if (rectTag || (ductTag && tag.HasSize && tag.Size.WidthMm.HasValue && tag.Size.HeightMm.HasValue))
                    {
                        int tier;
                        if (GapMatches(gap, tag.Size.WidthMm)) tier = 0;
                        else if (tag.Size.HeightMm.HasValue && GapMatches(gap, tag.Size.HeightMm)) tier = 1;
                        else tier = 2;
                        proposals.Add(new Proposal
                        {
                            Tag = tag, TagIndex = tagIndex, AnchorIndex = anchorIndex, ByArrow = byArrow,
                            Segment = seg, Score = effDist + tier * 300 + adjustment, DistanceMm = effDist, Tier = tier
                        });
                        continue;
                    }

                    if (diaTag || (tag.HasSize && tag.Size.DiameterMm.HasValue))
                    {
                        if (GapMatches(gap, tag.Size.DiameterMm))
                        {
                            proposals.Add(new Proposal
                            {
                                Tag = tag, TagIndex = tagIndex, AnchorIndex = anchorIndex, ByArrow = byArrow,
                                Segment = seg, Score = effDist + adjustment, DistanceMm = effDist, Tier = 0
                            });
                        }
                        else
                        {
                            // Round duct drawn at the wrong gap loses to the pipe edge the tag sits on.
                            proposals.Add(new Proposal
                            {
                                Tag = tag, TagIndex = tagIndex, AnchorIndex = anchorIndex, ByArrow = byArrow,
                                Segment = seg, Score = effDist + 600 + adjustment, DistanceMm = effDist, Tier = 2
                            });
                            AddPairEdgeProposal(proposals, point, seg, tag, tagIndex, anchorIndex, byArrow, limitMm, adjustment);
                        }
                        continue;
                    }

                    if (!tag.HasSize && ductTag)
                    {
                        proposals.Add(new Proposal
                        {
                            Tag = tag, TagIndex = tagIndex, AnchorIndex = anchorIndex, ByArrow = byArrow,
                            Segment = seg, Score = effDist + 150 + adjustment, DistanceMm = effDist, Tier = 1
                        });
                        continue;
                    }

                    if (tag.HasSize)
                    {
                        proposals.Add(new Proposal
                        {
                            Tag = tag, TagIndex = tagIndex, AnchorIndex = anchorIndex, ByArrow = byArrow,
                            Segment = seg, Score = effDist + 150 + adjustment, DistanceMm = effDist, Tier = 1
                        });
                    }
                    continue;
                }

                // Single centre-line run: a pipe, a schematic duct, or background geometry.
                double score;
                int singleTier;
                if (pipeTag)
                {
                    singleTier = 0;
                    score = dSegMm + adjustment;
                    if (DwgCompanionEngine.IsCenterLineType(seg.LineTypeName))
                    {
                        score -= 60;
                    }
                }
                else if (rectTag)
                {
                    // Schematic single-line duct: only wins when no paired duct matches the tag.
                    singleTier = 2;
                    score = dSegMm + 350 + adjustment;
                }
                else if (diaTag || (tag.HasSize && tag.Size.DiameterMm.HasValue))
                {
                    singleTier = 0;
                    score = dSegMm + adjustment;
                    if (DwgCompanionEngine.IsCenterLineType(seg.LineTypeName))
                    {
                        score -= 60;
                    }
                }
                else if (!tag.HasSize && ductTag)
                {
                    singleTier = 1;
                    score = dSegMm + 150 + adjustment;
                }
                else
                {
                    singleTier = 1;
                    score = dSegMm + 150 + adjustment;
                }
                if (dSegMm <= limitMm)
                {
                    proposals.Add(new Proposal
                    {
                        Tag = tag, TagIndex = tagIndex, AnchorIndex = anchorIndex, ByArrow = byArrow,
                        Segment = seg, Score = Math.Max(0, score), DistanceMm = dSegMm, Tier = singleTier
                    });
                }
            }

            proposals.Sort(delegate(Proposal a, Proposal b)
            {
                int byScore = a.Score.CompareTo(b.Score);
                return byScore != 0 ? byScore : a.DistanceMm.CompareTo(b.DistanceMm);
            });
            return proposals;
        }

        private static void AddPairEdgeProposal(
            List<Proposal> proposals,
            TracePoint point,
            CadSegment seg,
            TagCandidate tag,
            int tagIndex,
            int anchorIndex,
            bool byArrow,
            double limitMm,
            double adjustment)
        {
            if (seg.SourceEdges == null)
            {
                return;
            }
            foreach (RawEdgePair pair in seg.SourceEdges)
            {
                if (pair == null)
                {
                    continue;
                }
                double dA = TracePoint.FeetToMm(GeometryMath.PointToSegmentDistance(point, pair.A0, pair.A1));
                double dB = TracePoint.FeetToMm(GeometryMath.PointToSegmentDistance(point, pair.B0, pair.B1));
                int side = dA <= dB ? 0 : 1;
                double dNear = side == 0 ? dA : dB;
                if (dNear > limitMm)
                {
                    continue;
                }
                proposals.Add(new Proposal
                {
                    Tag = tag, TagIndex = tagIndex, AnchorIndex = anchorIndex, ByArrow = byArrow,
                    Segment = seg, IsPairEdge = true, Pair = pair, PairSide = side,
                    Score = dNear + 250 + adjustment, DistanceMm = dNear, Tier = 1
                });
            }
        }

        private static bool IsAmbiguous(AnchorWork work, double primaryLimit)
        {
            Proposal best = null;
            Proposal second = null;
            foreach (Proposal proposal in work.Proposals)
            {
                if (proposal.DistanceMm > primaryLimit)
                {
                    continue;
                }
                if (best == null)
                {
                    best = proposal;
                }
                else if (second == null && !SameTarget(best, proposal))
                {
                    second = proposal;
                    break;
                }
            }
            if (best == null || second == null)
            {
                return false;
            }
            if (best.DistanceMm <= 60)
            {
                // Essentially on the geometry (inside the duct pair / on the line): not a guess.
                return false;
            }
            if (IsSameRunJoint(best, second))
            {
                return false;
            }
            return second.Score < best.Score * 1.2 + 25;
        }

        private static bool SameTarget(Proposal a, Proposal b)
        {
            if (a.Segment != b.Segment)
            {
                return false;
            }
            if (a.IsPairEdge != b.IsPairEdge)
            {
                return false;
            }
            return !a.IsPairEdge || a.PairSide == b.PairSide;
        }

        private static bool IsSameRunJoint(Proposal a, Proposal b)
        {
            if (a.IsPairEdge || b.IsPairEdge || a.Segment == null || b.Segment == null)
            {
                return false;
            }
            if (!string.Equals(a.Segment.Origin ?? "", b.Segment.Origin ?? "", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            const double snapMm = 50.0;
            return a.Segment.Start.DistanceMm2D(b.Segment.Start) <= snapMm
                || a.Segment.Start.DistanceMm2D(b.Segment.End) <= snapMm
                || a.Segment.End.DistanceMm2D(b.Segment.Start) <= snapMm
                || a.Segment.End.DistanceMm2D(b.Segment.End) <= snapMm;
        }

        private static bool GapMatches(double gapMm, double? sizeMm)
        {
            if (gapMm <= 0 || !sizeMm.HasValue || sizeMm.Value <= 0)
            {
                return false;
            }
            return Math.Abs(gapMm - sizeMm.Value) <= Math.Max(60.0, sizeMm.Value * 0.25);
        }

        private static double AngleDiffMod180(double degA, double degB)
        {
            double diff = (degA - degB) % 180.0;
            if (diff < 0)
            {
                diff += 180.0;
            }
            return Math.Min(diff, 180.0 - diff);
        }

        // ------------------------------------------------------------------ assignment

        private static bool TargetUnavailable(
            Proposal proposal,
            HashSet<CadSegment> usedSegments,
            HashSet<CadSegment> pairEdgeConsumed,
            HashSet<string> usedPairSides,
            Dictionary<CadSegment, int> segIndex)
        {
            if (proposal.IsPairEdge)
            {
                if (usedSegments.Contains(proposal.Segment))
                {
                    return true;
                }
                int idx;
                string key = (segIndex.TryGetValue(proposal.Segment, out idx) ? idx : -1) + ":" + proposal.PairSide;
                // The same side of the same pair may only be seeded once, but every piece of
                // that side is created together - so keying on the source segment is enough.
                return usedPairSides.Contains(key);
            }
            return usedSegments.Contains(proposal.Segment) || pairEdgeConsumed.Contains(proposal.Segment);
        }

        private static bool TryAssign(
            Proposal proposal,
            List<CadSegment> candidates,
            List<CadSegment> snapshot,
            Dictionary<CadSegment, int> segIndex,
            LayerMatcher layerMatcher,
            FlowTraceConfig config,
            TagMatchSummary summary,
            HashSet<CadSegment> seeded,
            HashSet<CadSegment> usedSegments,
            HashSet<CadSegment> pairEdgeConsumed,
            HashSet<string> usedPairSides)
        {
            if (TargetUnavailable(proposal, usedSegments, pairEdgeConsumed, usedPairSides, segIndex))
            {
                return false;
            }

            if (proposal.IsPairEdge)
            {
                return AssignPairEdge(proposal, candidates, layerMatcher, config, summary, seeded, usedPairSides, pairEdgeConsumed, segIndex);
            }

            CadSegment seg = proposal.Segment;
            if (!ApplyTagToSegment(seg, proposal, layerMatcher, summary))
            {
                return false;
            }
            usedSegments.Add(seg);
            seeded.Add(seg);
            CountAssignment(proposal, summary);
            return true;
        }

        private static bool AssignPairEdge(
            Proposal proposal,
            List<CadSegment> candidates,
            LayerMatcher layerMatcher,
            FlowTraceConfig config,
            TagMatchSummary summary,
            HashSet<CadSegment> seeded,
            HashSet<string> usedPairSides,
            HashSet<CadSegment> pairEdgeConsumed,
            Dictionary<CadSegment, int> segIndex)
        {
            CadSegment source = proposal.Segment;
            int idx;
            string key = (segIndex.TryGetValue(source, out idx) ? idx : -1) + ":" + proposal.PairSide;

            double minLength = config != null && config.Tolerances != null ? config.Tolerances.MinSegmentLengthMm : 150;
            List<CadSegment> created = new List<CadSegment>();
            foreach (RawEdgePair pair in source.SourceEdges)
            {
                if (pair == null)
                {
                    continue;
                }
                TracePoint a = proposal.PairSide == 0 ? pair.A0 : pair.B0;
                TracePoint b = proposal.PairSide == 0 ? pair.A1 : pair.B1;
                string layer = proposal.PairSide == 0 ? pair.LayerA : pair.LayerB;
                if (GeometryMath.LengthMm2D(a, b) < minLength)
                {
                    continue;
                }
                CadSegment segment = new CadSegment
                {
                    Layer = string.IsNullOrEmpty(layer) ? source.Layer : layer,
                    Start = a,
                    End = b,
                    Origin = "centre-line",
                    Confidence = 0.85,
                    LevelName = source.LevelName,
                    ZMm = source.ZMm,
                    State = SegmentStates.Pending,
                    LineTypeName = source.LineTypeName ?? "",
                    ColorIndex = source.ColorIndex,
                    IsArchBackground = source.IsArchBackground
                };
                if (ApplyTagToSegment(segment, proposal, layerMatcher, summary))
                {
                    created.Add(segment);
                }
            }

            if (created.Count == 0)
            {
                return false;
            }
            foreach (CadSegment segment in created)
            {
                candidates.Add(segment);
                seeded.Add(segment);
            }
            usedPairSides.Add(key);
            pairEdgeConsumed.Add(source);
            CountAssignment(proposal, summary);
            return true;
        }

        private static void CountAssignment(Proposal proposal, TagMatchSummary summary)
        {
            summary.Applied++;
            if (proposal.Tag.HasSystem)
            {
                summary.SystemsFromTag++;
            }
            if (proposal.Tag.SideAssumed)
            {
                summary.ChwSideAssumedCount++;
            }
            if (proposal.ByArrow)
            {
                summary.MatchedByLeaderArrow++;
            }
        }

        /// <summary>
        /// Writes the tag's system and size onto one run. Returns false on a shape conflict
        /// (rectangular tag on a pipe, round tag on a rectangular duct whose gap disagrees),
        /// in which case the run is left untouched so a later proposal can still take the tag.
        /// </summary>
        private static bool ApplyTagToSegment(
            CadSegment seg,
            Proposal proposal,
            LayerMatcher layerMatcher,
            TagMatchSummary summary)
        {
            TagCandidate tag = proposal.Tag;
            bool isPairedSource = string.Equals(seg.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase);
            double? measuredWidth = isPairedSource ? seg.WidthMm : null;

            TraceSystem resolved;
            bool systemFromTag = false;
            bool sideAssumed = false;
            if (tag.HasSystem)
            {
                resolved = tag.TagSystem;
                systemFromTag = true;
                sideAssumed = tag.SideAssumed;
            }
            else
            {
                resolved = ResolveSystemWithoutTag(seg, tag, layerMatcher, isPairedSource, out sideAssumed);
            }
            if (!TraceSystems.IsTraceable(resolved))
            {
                return false;
            }

            if (tag.HasSize && tag.Size != null)
            {
                if (tag.Size.RectHint && resolved.IsPipe())
                {
                    summary.Conflicts++;
                    summary.Notes.Add("Skipped tag '" + tag.Label.Text + "': a rectangular size on a pipe run.");
                    return false;
                }
                if (tag.Size.DiameterHint && resolved.IsDuct() && isPairedSource
                    && seg.Shape == DuctShape.Rectangular
                    && !GapMatches(measuredWidth.HasValue ? measuredWidth.Value : 0, tag.Size.DiameterMm))
                {
                    summary.Conflicts++;
                    summary.Notes.Add("Skipped tag '" + tag.Label.Text + "': a round size on a rectangular duct run.");
                    return false;
                }
            }

            seg.System = resolved;

            bool appliedSize = false;
            if (tag.HasSize && tag.Size != null && !tag.Size.IsEmpty)
            {
                SizeParser.Apply(seg, tag.Size);
                appliedSize = seg.HasSize
                    || (resolved.IsDuct() && seg.WidthMm.HasValue && seg.HeightMm.HasValue)
                    || (resolved.IsDuct() && seg.DiameterMm.HasValue);
                if (!appliedSize)
                {
                    summary.Conflicts++;
                    return false;
                }
                if (isPairedSource && resolved.IsDuct() && measuredWidth.HasValue
                    && tag.Size.RectHint && tag.Size.WidthMm.HasValue
                    && Math.Abs(measuredWidth.Value - tag.Size.WidthMm.Value) > 60
                    && (!tag.Size.HeightMm.HasValue || Math.Abs(measuredWidth.Value - tag.Size.HeightMm.Value) > 60))
                {
                    seg.AddFlag(SegmentFlags.SizeConflict);
                    summary.Conflicts++;
                }
            }

            if (systemFromTag)
            {
                RemoveFlag(seg, SegmentFlags.SystemHinted);
                RemoveFlag(seg, SegmentFlags.SystemGuessed);
                RemoveFlag(seg, SegmentFlags.LayerUnmapped);
                seg.AddFlag(SegmentFlags.SystemFromTag);
            }
            if (sideAssumed)
            {
                seg.AddFlag(SegmentFlags.ChwSideAssumed);
            }

            seg.SizeText = tag.Label.Text;
            if (appliedSize)
            {
                seg.SizeSource = SizeSources.Tag;
                if (proposal.ByArrow)
                {
                    seg.AddFlag(SegmentFlags.SizeByLeaderArrow);
                }
                else if (proposal.Pass2)
                {
                    seg.AddFlag(SegmentFlags.SizeByLeader);
                }
                else
                {
                    seg.AddFlag(SegmentFlags.SizeFromTag);
                }
            }

            double floor = proposal.ByArrow ? 0.95 : (proposal.Pass2 ? 0.75 : (isPairedSource ? 0.90 : 0.85));
            if (seg.Confidence < floor)
            {
                seg.Confidence = floor;
            }
            RemoveFlag(seg, SegmentFlags.SizeUnknown);
            RemoveFlag(seg, SegmentFlags.LowConfidence);
            if (seg.State == SegmentStates.Excluded)
            {
                seg.State = SegmentStates.Pending;
            }
            return true;
        }

        private static TraceSystem ResolveSystemWithoutTag(
            CadSegment seg,
            TagCandidate tag,
            LayerMatcher layerMatcher,
            bool isPairedSource,
            out bool sideAssumed)
        {
            sideAssumed = false;
            LayerMatch match = layerMatcher == null ? null : layerMatcher.Match(seg.Layer);
            if (match != null && !match.Ignored && TraceSystems.IsTraceable(match.System))
            {
                return match.System;
            }
            TraceSystem guess;
            if (SystemDetector.TryFromLayerName(seg.Layer, out guess) && TraceSystems.IsTraceable(guess))
            {
                seg.AddFlag(SegmentFlags.SystemGuessed);
                return guess;
            }
            if (tag.HasSize && tag.Size != null && tag.Size.RectHint)
            {
                seg.AddFlag(SegmentFlags.SystemDefaultedSupply);
                return TraceSystem.DuctSupply;
            }
            if (isPairedSource || LayerSaysDuct(seg.Layer))
            {
                seg.AddFlag(SegmentFlags.SystemDefaultedSupply);
                return TraceSystem.DuctSupply;
            }
            sideAssumed = true;
            return TraceSystem.ChwSupply;
        }

        private static bool LayerSaysDuct(string layer)
        {
            if (string.IsNullOrWhiteSpace(layer))
            {
                return false;
            }
            string upper = layer.ToUpperInvariant();
            return upper.IndexOf("DUCT", StringComparison.Ordinal) >= 0
                || upper.IndexOf("SAD", StringComparison.Ordinal) >= 0
                || upper.IndexOf("RAD", StringComparison.Ordinal) >= 0
                || upper.IndexOf("EAD", StringComparison.Ordinal) >= 0;
        }

        private static void RemoveFlag(CadSegment segment, string flag)
        {
            if (segment == null || segment.Flags == null)
            {
                return;
            }
            RemoveFlag(segment.Flags, flag);
        }

        private static void RemoveFlag(List<string> flags, string flag)
        {
            for (int i = flags.Count - 1; i >= 0; i--)
            {
                if (string.Equals(flags[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    flags.RemoveAt(i);
                }
            }
        }
    }
}
