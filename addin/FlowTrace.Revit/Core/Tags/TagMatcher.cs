using System;
using System.Collections.Generic;
using System.Globalization;
using FlowTrace.Core.Cad;
using FlowTrace.Core.Config;
using FlowTrace.Core.Geometry;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Tags
{
    /// <summary>What happened when the tag file was matched against the traced runs.</summary>
    public sealed class TagMatchSummary
    {
        public string SourceFile { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Units { get; set; } = "";
        public string Alignment { get; set; } = "";

        public int LabelsRead { get; set; }
        public int LabelsWithSize { get; set; }
        public int Applied { get; set; }
        public int Conflicts { get; set; }
        public int Ambiguous { get; set; }
        public int OutsideDrawing { get; set; }
        public int Unmatched { get; set; }

        /// <summary>Runs whose system was read from the tag's own text ("600x400 SAD", "DN150 CHWS").</summary>
        public int SystemsFromTag { get; set; }

        /// <summary>Candidate runs (layer with no rule) left out because their tag did not name a system.</summary>
        public int DroppedCandidates { get; set; }

        /// <summary>Connected untagged runs that inherited system and size from a directly tagged neighbor.</summary>
        public int Propagated { get; set; }

        /// <summary>CHW/CHWP tags that had no supply/return marker and defaulted to CHW - Supply (flagged).</summary>
        public int ChwSideAssumedCount { get; set; }

        /// <summary>Geometry-first mode: paired background runs (e.g. walls) skipped for having no tag or rule.</summary>
        public int UntaggedPairsDropped { get; set; }

        /// <summary>Geometry-first mode: single-line background runs (e.g. grids/walls) skipped for having no tag or rule.</summary>
        public int UntaggedLinesDropped { get; set; }

        /// <summary>Runs pinned directly by an MLEADER, classic LEADER, or loose polyline-leader arrowhead tip.</summary>
        public int MatchedByLeaderArrow { get; set; }

        /// <summary>Traced segments enriched with DWG linetype or ACI color semantics.</summary>
        public int SemanticsEnriched { get; set; }

        /// <summary>Concentric duct elbow arc pairs detected from the CAD file.</summary>
        public int ConcentricElbows { get; set; }

        /// <summary>Tapered duct reducer/transition fittings detected between collinear paired ducts.</summary>
        public int DuctReducers { get; set; }

        /// <summary>Runs anchored by classified HVAC INSERT blocks (diffusers, dampers, valves, etc.).</summary>
        public int HvacBlocksMatched { get; set; }

        /// <summary>Door-swing leaf lines rejected using unpaired 90-degree arcs.</summary>
        public int DoorLeavesRejected { get; set; }

        /// <summary>Isolated square paired-edge stubs flagged as suspected structural columns.</summary>
        public int ColumnStubsFlagged { get; set; }

        /// <summary>Crowded-corridor tag conflicts resolved by the global Hungarian bipartite matcher.</summary>
        public int GlobalSwapsResolved { get; set; }

        /// <summary>Runs adjusted using the local self-learning memory (learning.json).</summary>
        public int LearnedMemoryHits { get; set; }

        /// <summary>Runs boosted by two-pass in-drawing style calibration.</summary>
        public int StyleCalibrationHits { get; set; }

        public List<string> Notes { get; set; } = new List<string>();

        public bool HasSource
        {
            get { return !string.IsNullOrEmpty(SourceFile); }
        }

        /// <summary>Share of size labels that found a run. 1.0 when there was nothing to match.</summary>
        public double MatchRate
        {
            get { return LabelsWithSize <= 0 ? 0 : (double)Applied / LabelsWithSize; }
        }

        public string Describe()
        {
            if (!HasSource)
            {
                return "No tag file found. Link the DWG in Revit so FlowTrace can read its text directly "
                     + "(a DXF or Text,X,Y CSV next to it also works). "
                     + "Sizes fall back to layer rules and the measured width.";
            }
            string summary = string.Format(
                CultureInfo.InvariantCulture,
                "{0} of {1} size tag(s) applied from {2} ({3}, {4}). {5} ambiguous, {6} unmatched, {7} conflict(s).",
                Applied, LabelsWithSize, System.IO.Path.GetFileName(SourceFile),
                string.IsNullOrEmpty(Kind) ? "?" : Kind.ToUpperInvariant(),
                string.IsNullOrEmpty(Alignment) ? "?" : Alignment,
                Ambiguous, Unmatched, Conflicts);
            if (MatchedByLeaderArrow > 0)
            {
                summary += string.Format(CultureInfo.InvariantCulture, " {0} via leader arrow.", MatchedByLeaderArrow);
            }
            if (ConcentricElbows > 0 || DuctReducers > 0 || HvacBlocksMatched > 0)
            {
                summary += string.Format(
                    CultureInfo.InvariantCulture,
                    " Topology: {0} elbow(s), {1} reducer(s), {2} HVAC block(s).",
                    ConcentricElbows, DuctReducers, HvacBlocksMatched);
            }
            if (DoorLeavesRejected > 0 || ColumnStubsFlagged > 0)
            {
                summary += string.Format(
                    CultureInfo.InvariantCulture,
                    " Filtered {0} door leaf(s), {1} column stub(s).",
                    DoorLeavesRejected, ColumnStubsFlagged);
            }
            if (GlobalSwapsResolved > 0)
            {
                summary += string.Format(CultureInfo.InvariantCulture, " {0} crowded swap(s) resolved.", GlobalSwapsResolved);
            }
            if (LearnedMemoryHits > 0 || StyleCalibrationHits > 0)
            {
                summary += string.Format(
                    CultureInfo.InvariantCulture,
                    " Learning: {0} from memory, {1} from drawing style.",
                    LearnedMemoryHits, StyleCalibrationHits);
            }
            if (Propagated > 0)
            {
                summary += string.Format(CultureInfo.InvariantCulture, " {0} propagated.", Propagated);
            }
            if (ChwSideAssumedCount > 0)
            {
                summary += string.Format(CultureInfo.InvariantCulture, " {0} CHW/CHWP defaulted to supply.", ChwSideAssumedCount);
            }
            if (UntaggedPairsDropped > 0 || UntaggedLinesDropped > 0)
            {
                summary += string.Format(CultureInfo.InvariantCulture,
                    " Skipped {0} untagged pair(s) and {1} untagged line(s).",
                    UntaggedPairsDropped, UntaggedLinesDropped);
            }
            return summary;
        }
    }

    /// <summary>
    /// Joins size tags (read from the drawing file, never from Revit) to traced runs by position,
    /// and writes the tag size onto the run. A tag always wins over a layer-name or measured size,
    /// but a tag that cannot be placed unambiguously is reported instead of guessed.
    /// </summary>
    public static class TagMatcher
    {
        public const string ModeAuto = "auto";
        public const string ModeImportTransform = "import-transform";
        public const string ModeIdentity = "identity";
        public const string ModeBoundsFit = "bounds-fit";

        private sealed class Candidate
        {
            public LabelItem Label;
            public SizeParser.SizeResult Size;
            public TraceSystem TagSystem;
            public bool SideAssumed;
            public LabelPoint AnchorPoint;
            public string AnchorSource = "";
            public int AnchorPriority = 3; // 0=mleader, 1=leader, 2=polyline-leader, 3=text-proximity
        }

        private sealed class Hit
        {
            public Candidate Candidate;
            public CadSegment Segment;
            public CadSegment Second;
            public double DistanceMm;
            public double SecondMm;
            public double Score;
            public double SecondScore;
            public int AnchorPriority = 3;
            public bool ByLeaderArrow;
            public bool ResolvedByGlobalSolver;
        }

        public static TagMatchSummary Apply(
            IList<CadSegment> segments,
            LabelSet labels,
            CadImportInfo import,
            FlowTraceConfig config)
        {
            List<CadSegment> list = segments as List<CadSegment>;
            if (list == null && segments != null)
            {
                list = new List<CadSegment>(segments);
            }
            return ApplyInternal(list, labels, import, config, false);
        }

        /// <summary>
        /// Geometry-first tag matching: combines adjacent split tags ("SAD" + "450x200"), unpairs
        /// parallel lines when distinct pipe tags sit on each side, uses edge-adjusted distance for
        /// wide paired-edge ducts, and ranks hits by geometry affinity so walls never steal duct tags.
        /// </summary>
        public static TagMatchSummary ApplyGeometryFirst(
            List<CadSegment> segments,
            LabelSet labels,
            CadImportInfo import,
            FlowTraceConfig config)
        {
            return ApplyInternal(segments, labels, import, config, true);
        }

        private static TagMatchSummary ApplyInternal(
            List<CadSegment> segments,
            LabelSet labels,
            CadImportInfo import,
            FlowTraceConfig config,
            bool geometryFirst)
        {
            TagMatchSummary summary = new TagMatchSummary();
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

            TagsOptions options = (config == null ? null : config.Tags) ?? new TagsOptions();
            if (labels == null || labels.Items == null || labels.Items.Count == 0)
            {
                summary.Notes.Add("The tag file contained no text.");
                return summary;
            }

            summary.LabelsRead = labels.Items.Count;

            List<LabelItem> effectiveLabels = geometryFirst
                ? CombineSplitLabels(labels.Items)
                : labels.Items;

            List<Candidate> candidates = new List<Candidate>();
            int noSizeNumber = 0;
            foreach (LabelItem label in effectiveLabels)
            {
                if (!label.HasText)
                {
                    continue;
                }
                TraceSystem tagSystem;
                bool sideAssumed;
                bool hasSystem = SystemDetector.TryFromTagText(label.Text, out tagSystem, out sideAssumed);
                SizeParser.SizeResult size = SizeParser.ParseTag(label.Text, hasSystem && tagSystem.IsPipe());
                if (size.IsEmpty)
                {
                    noSizeNumber++;
                    continue;
                }
                if (label.HasAnchor)
                {
                    // Emit one candidate per explicit arrow tip so a multi-arrow MLEADER tags every
                    // duct or pipe its arrows actually point to.
                    foreach (LabelPoint anchor in label.AnchorPoints)
                    {
                        if (anchor == null)
                        {
                            continue;
                        }
                        candidates.Add(new Candidate
                        {
                            Label = label,
                            Size = size,
                            TagSystem = hasSystem ? tagSystem : TraceSystem.Unknown,
                            SideAssumed = sideAssumed,
                            AnchorPoint = anchor,
                            AnchorSource = anchor.Source ?? "",
                            AnchorPriority = DwgCompanionEngine.AnchorPriority(anchor.Source)
                        });
                    }
                }
                else
                {
                    candidates.Add(new Candidate
                    {
                        Label = label,
                        Size = size,
                        TagSystem = hasSystem ? tagSystem : TraceSystem.Unknown,
                        SideAssumed = sideAssumed,
                        AnchorPriority = 3
                    });
                }
            }
            summary.LabelsWithSize = candidates.Count;
            if (candidates.Count == 0)
            {
                summary.Notes.Add("None of the " + summary.LabelsRead + " text label(s) looked like a duct or pipe size.");
                return summary;
            }
            if (noSizeNumber > 0)
            {
                summary.Notes.Add(noSizeNumber + " label(s) ignored (no size in the text).");
            }

            if (segments == null || segments.Count == 0)
            {
                // Reading still counts: this is how a tag file gets checked before any run exists.
                summary.Notes.Add("Nothing was traced, so no tag could be placed on a run.");
                return summary;
            }

            double maxDistance = options.MaxDistanceMm > 0 ? options.MaxDistanceMm : 500;
            double maxLeader = Math.Max(maxDistance, options.MaxLeaderMm > 0 ? options.MaxLeaderMm : 3000);

            // Pick the placement that puts the most tags on a run.
            string requested = NormalizeMode(options.Alignment);
            List<string> modes = new List<string>();
            if (requested == ModeAuto)
            {
                if (import != null && import.Transform != null && !import.Transform.IsIdentity)
                {
                    modes.Add(ModeImportTransform);
                }
                modes.Add(ModeIdentity);
                modes.Add(ModeBoundsFit);
            }
            else
            {
                modes.Add(requested);
            }

            List<Hit> best = null;
            string bestMode = "";
            Func<double, double, TracePoint> bestPointMapper = null;
            int bestCount = -1;
            foreach (string mode in modes)
            {
                Func<double, double, TracePoint> pointMapper = BuildPointMapper(mode, import, segments, candidates, summary);
                if (pointMapper == null)
                {
                    continue;
                }
                List<Hit> hits = Match(segments, candidates, pointMapper, maxDistance, maxLeader, geometryFirst);
                int count = 0;
                foreach (Hit hit in hits)
                {
                    if (hit.DistanceMm <= maxDistance)
                    {
                        count++;
                    }
                }
                if (count > bestCount)
                {
                    bestCount = count;
                    best = hits;
                    bestMode = mode;
                    bestPointMapper = pointMapper;
                }
            }

            if (best == null)
            {
                summary.Notes.Add("No usable placement for the tags (alignment '" + requested + "').");
                return summary;
            }

            bool rematch = false;
            if (bestPointMapper != null)
            {
                if (geometryFirst)
                {
                    int unpaired = UnpairForPipeTags(segments, candidates, bestPointMapper, maxDistance);
                    if (unpaired > 0)
                    {
                        summary.Notes.Add(unpaired + " parallel line pair(s) split back into separate pipe runs because distinct CHW pipe tags sat on each side.");
                        rematch = true;
                    }
                }

                // Enrich segments with DWG linetype/color semantics (lost when Revit reads ImportInstance).
                int enriched = DwgCompanionEngine.EnrichSegmentsWithSemantics(segments, labels, bestPointMapper);
                if (enriched > 0)
                {
                    summary.SemanticsEnriched = enriched;
                    rematch = true;
                }

                // Pure-C# engineering topology & block-anchor analysis: elbows, reducers, doors, columns, blocks, 0..100 score.
                TopologyReport topo = MepTopologyEngine.Analyze(segments, labels, bestPointMapper, config);
                summary.ConcentricElbows = topo.ConcentricElbows;
                summary.DuctReducers = topo.DuctReducers;
                summary.HvacBlocksMatched = topo.DuctBlockHits + topo.PipeBlockHits;
                summary.DoorLeavesRejected = topo.DoorLeavesRejected;
                summary.ColumnStubsFlagged = topo.ColumnStubsFlagged;
                summary.LearnedMemoryHits = topo.LearnedMemoryHits;
                if (topo.ConcentricElbows > 0 || topo.DuctReducers > 0 || summary.HvacBlocksMatched > 0
                    || topo.DoorLeavesRejected > 0 || topo.ColumnStubsFlagged > 0 || topo.NetworkRunsBoosted > 0
                    || topo.LearnedMemoryHits > 0)
                {
                    rematch = true;
                    summary.Notes.Add(string.Format(
                        CultureInfo.InvariantCulture,
                        "MEP topology engine: {0} elbow(s), {1} reducer(s), {2} HVAC block hit(s), {3} door leaf(s) filtered, {4} column stub(s) flagged, {5} learned-memory adjustment(s).",
                        topo.ConcentricElbows, topo.DuctReducers, summary.HvacBlocksMatched,
                        topo.DoorLeavesRejected, topo.ColumnStubsFlagged, topo.LearnedMemoryHits));
                }

                // Follow loose short LINE/LWPOLYLINE dogleg leaders for un-anchored tags.
                Dictionary<long, List<DwgCompanionEngine.EndpointRef>> looseGrid;
                List<CadLeaderPath> loosePaths = DwgCompanionEngine.BuildLooseLeaderIndex(labels, out looseGrid);
                if (loosePaths.Count > 0)
                {
                    int linkedLoose = 0;
                    foreach (Candidate candidate in candidates)
                    {
                        if (candidate.AnchorPoint != null)
                        {
                            continue;
                        }
                        List<LabelPoint> tips = DwgCompanionEngine.FindPolylineLeaderTips(
                            candidate.Label, loosePaths, looseGrid, segments, bestPointMapper, maxLeader);
                        if (tips.Count > 0)
                        {
                            candidate.AnchorPoint = tips[0];
                            candidate.AnchorSource = DwgCompanionEngine.AnchorPolylineLeader;
                            candidate.AnchorPriority = DwgCompanionEngine.AnchorPriority(candidate.AnchorSource);
                            DwgCompanionEngine.AddUniqueAnchor(candidate.Label, tips[0].XMm, tips[0].YMm, candidate.AnchorSource);
                            linkedLoose++;
                        }
                    }
                    if (linkedLoose > 0)
                    {
                        summary.Notes.Add(linkedLoose + " tag(s) linked via loose leader line(s)/polyline(s).");
                        rematch = true;
                    }
                }

                if (rematch)
                {
                    best = Match(segments, candidates, bestPointMapper, maxDistance, maxLeader, geometryFirst);
                }
            }

            summary.Alignment = bestMode;
            if (requested == ModeAuto && bestMode != ModeIdentity)
            {
                summary.Notes.Add("Tags placed with the '" + bestMode + "' alignment.");
            }
            if (labels.MultiLeaderArrowCount > 0 || labels.LeaderPathCount > 0)
            {
                summary.Notes.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "DWG leader engine: {0} MLEADER arrow(s), {1} classic LEADER arrow(s) resolved.",
                    labels.MultiLeaderArrowCount, labels.LeaderPathCount));
            }

            List<Hit> resolvedHits = SolveGlobalMatches(segments, candidates, bestPointMapper, best, maxDistance, maxLeader, geometryFirst, summary);
            Apply(segments, resolvedHits, options, config, maxDistance, maxLeader, geometryFirst, summary);
            summary.StyleCalibrationHits = MepTopologyEngine.FinalizeTagScores(segments);
            return summary;
        }

        private static List<Hit> SolveGlobalMatches(
            IList<CadSegment> segments,
            List<Candidate> candidates,
            Func<double, double, TracePoint> pointMapper,
            List<Hit> fallbackHits,
            double maxDistance,
            double maxLeader,
            bool geometryFirst,
            TagMatchSummary summary)
        {
            if (pointMapper == null || segments == null || segments.Count == 0 || candidates == null || candidates.Count == 0)
            {
                return fallbackHits;
            }

            // Build top-K (6) valid edges per candidate so the Hungarian solver can swap crowded tags.
            Dictionary<CadSegment, int> segIndex = new Dictionary<CadSegment, int>(segments.Count);
            for (int i = 0; i < segments.Count; i++)
            {
                if (segments[i] != null && !segIndex.ContainsKey(segments[i]))
                {
                    segIndex[segments[i]] = i;
                }
            }

            List<List<Hit>> optionsPerCandidate = BuildTopMatchOptions(segments, candidates, pointMapper, maxDistance, maxLeader, geometryFirst, 6);
            HashSet<int> usedSegments = new HashSet<int>();
            List<Hit> chosen = new List<Hit>(candidates.Count);

            // Solve explicit leader-arrow tiers first (0=MLEADER, 1=LEADER, 2=loose polyline leader),
            // then solve all un-anchored proximity tags (3) globally with minimum total cost.
            for (int tier = 0; tier <= 3; tier++)
            {
                List<int> tierCandidates = new List<int>();
                List<GlobalAssignment.Edge> edges = new List<GlobalAssignment.Edge>();
                Dictionary<long, Hit> hitLookup = new Dictionary<long, Hit>();
                double maxEdgeCost = 0;

                for (int c = 0; c < candidates.Count; c++)
                {
                    if (candidates[c].AnchorPriority != tier)
                    {
                        continue;
                    }
                    List<Hit> opts = optionsPerCandidate[c];
                    if (opts.Count == 0)
                    {
                        continue;
                    }
                    int row = tierCandidates.Count;
                    tierCandidates.Add(c);
                    foreach (Hit h in opts)
                    {
                        int sIdx;
                        if (!segIndex.TryGetValue(h.Segment, out sIdx) || usedSegments.Contains(sIdx))
                        {
                            continue;
                        }
                        if (h.Score > maxEdgeCost)
                        {
                            maxEdgeCost = h.Score;
                        }
                        edges.Add(new GlobalAssignment.Edge(row, sIdx, h.Score));
                        hitLookup[((long)row << 32) | (uint)sIdx] = h;
                    }
                }

                if (edges.Count == 0)
                {
                    continue;
                }

                double unmatchedCost = Math.Max(maxLeader * 2.0, maxEdgeCost * 2.0) + 1000.0;
                Dictionary<int, int> assigned = GlobalAssignment.Solve(edges, unmatchedCost);
                foreach (KeyValuePair<int, int> kv in assigned)
                {
                    Hit hit;
                    if (!hitLookup.TryGetValue(((long)kv.Key << 32) | (uint)kv.Value, out hit))
                    {
                        continue;
                    }
                    int cIdx = tierCandidates[kv.Key];
                    if (optionsPerCandidate[cIdx].Count > 0 && optionsPerCandidate[cIdx][0].Segment != hit.Segment)
                    {
                        hit.ResolvedByGlobalSolver = true;
                        summary.GlobalSwapsResolved++;
                    }
                    usedSegments.Add(kv.Value);
                    chosen.Add(hit);
                }
            }

            if (summary.GlobalSwapsResolved > 0)
            {
                summary.Notes.Add(summary.GlobalSwapsResolved + " crowded-corridor tag conflict(s) resolved globally (minimum-cost bipartite assignment).");
            }
            return chosen;
        }

        private static void Apply(
            IList<CadSegment> segments,
            List<Hit> hits,
            TagsOptions options,
            FlowTraceConfig config,
            double maxDistance,
            double maxLeader,
            bool geometryFirst,
            TagMatchSummary summary)
        {
            hits.Sort(delegate(Hit a, Hit b)
            {
                // Explicit leader arrows always win over proximity guesses in crowded drawings.
                int byAnchor = a.AnchorPriority.CompareTo(b.AnchorPriority);
                if (byAnchor != 0)
                {
                    return byAnchor;
                }
                int byScore = a.Score.CompareTo(b.Score);
                return byScore != 0 ? byScore : a.DistanceMm.CompareTo(b.DistanceMm);
            });

            HashSet<CadSegment> used = new HashSet<CadSegment>();
            foreach (Hit hit in hits)
            {
                CadSegment segment = hit.Segment;
                bool byLeader = !hit.ByLeaderArrow && hit.DistanceMm > maxDistance;
                if (byLeader && hit.DistanceMm > maxLeader)
                {
                    summary.OutsideDrawing++;
                    continue;
                }

                double ambiguityFactor = hit.ByLeaderArrow ? 1.15 : (byLeader ? 1.5 : 1.2);
                bool atJoint = false;
                bool ambiguous = !hit.ResolvedByGlobalSolver
                    && hit.SecondScore > 0
                    && hit.SecondScore < hit.Score * ambiguityFactor + 1.0
                    && hit.SecondMm <= (hit.ByLeaderArrow ? Math.Min(maxDistance, 250.0) : maxDistance);
                if (ambiguous && !options.AllowAmbiguous)
                {
                    if (hit.Second != null && IsSameRunJoint(hit.Segment, hit.Second))
                    {
                        // Two halves of one duct meeting at a joint: the tag describes both, so
                        // picking the nearer half is not a guess about the size.
                        atJoint = true;
                    }
                    else
                    {
                        summary.Ambiguous++;
                        continue;
                    }
                }

                if (used.Contains(segment))
                {
                    continue;
                }

                // A tag that names a system ("SAD 450 x 200", "CHWP 400 dia", "DN150 CHWS") settles
                // the system of a run - even over a layer rule. The drawing's own text is stronger evidence.
                ApplySystemFromTag(segment, hit.Candidate.Label.Text, config, summary);
                if (segment.HasFlag(SegmentFlags.SystemHinted) && !segment.HasFlag(SegmentFlags.SystemFromTag))
                {
                    // A candidate layer (no rule, no name guess) whose tag does not name a system:
                    // the run stays unresolved and is dropped after this pass; leave the tag unused.
                    summary.DroppedCandidates++;
                    continue;
                }

                SizeParser.SizeResult size = SizeParser.ParseTag(hit.Candidate.Label.Text, segment.System.IsPipe());
                if (size.IsEmpty)
                {
                    summary.Unmatched++;
                    continue;
                }

                string mismatch = ShapeMismatch(segment, size);
                if (mismatch != null)
                {
                    segment.Flags.Add(SegmentFlags.SizeConflict);
                    summary.Conflicts++;
                    summary.Notes.Add("Skipped tag '" + hit.Candidate.Label.Text + "': " + mismatch + ".");
                    used.Add(segment);
                    continue;
                }

                bool hadSize = segment.HasSize;
                // A height derived from the aspect ratio is a convention, not evidence: a tag that
                // disagrees with it is not a conflict, it is the tag doing its job.
                bool hadAspectSize = hadSize && segment.Flags != null && segment.Flags.Contains(SegmentFlags.SizeFromAspect);
                double? previousWidth = segment.WidthMm;
                double? previousHeight = segment.HeightMm;
                double? previousDiameter = segment.DiameterMm;

                if (hadSize && !options.OverrideExisting)
                {
                    continue;
                }

                SizeParser.Apply(segment, size);
                if (!segment.HasSize && segment.System != TraceSystem.Unknown)
                {
                    summary.Unmatched++;
                    continue;
                }

                if (hadSize && !hadAspectSize && IsDifferent(previousWidth, previousHeight, previousDiameter, segment))
                {
                    segment.Flags.Add(SegmentFlags.SizeConflict);
                    summary.Conflicts++;
                }
                else if (geometryFirst && !hadSize && previousWidth.HasValue && segment.System.IsDuct()
                    && !segment.IsRound && segment.WidthMm.HasValue && segment.HeightMm.HasValue
                    && Math.Abs(previousWidth.Value - segment.WidthMm.Value) > 60
                    && Math.Abs(previousWidth.Value - segment.HeightMm.Value) > 60)
                {
                    // Tag size and paired-edge plan width both differ noticeably: flag honestly.
                    segment.AddFlag(SegmentFlags.SizeConflict);
                    summary.Conflicts++;
                }

                segment.SizeSource = SizeSources.Tag;
                segment.SizeText = hit.Candidate.Label.Text;
                if (hadAspectSize && segment.Flags != null)
                {
                    segment.Flags.Remove(SegmentFlags.SizeFromAspect);
                }
                if (atJoint)
                {
                    segment.AddFlag(SegmentFlags.SizeAtJoint);
                }
                if (hit.ByLeaderArrow)
                {
                    segment.AddFlag(SegmentFlags.SizeByLeaderArrow);
                    summary.MatchedByLeaderArrow++;
                }
                else if (byLeader)
                {
                    segment.AddFlag(SegmentFlags.SizeByLeader);
                }
                else
                {
                    segment.AddFlag(SegmentFlags.SizeFromTag);
                }
                if (geometryFirst && segment.HasFlag(SegmentFlags.SystemFromTag))
                {
                    double floor = hit.ByLeaderArrow
                        ? (hit.AnchorPriority <= 1 ? 0.95 : 0.90)
                        : (byLeader ? 0.75 : (string.Equals(segment.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase) ? 0.90 : 0.85));
                    if (segment.Confidence < floor)
                    {
                        segment.Confidence = floor;
                    }
                    RemoveFlag(segment, SegmentFlags.LowConfidence);
                }
                else if (hit.ByLeaderArrow)
                {
                    double arrowFloor = hit.AnchorPriority <= 1 ? 0.95 : 0.90;
                    if (segment.Confidence < arrowFloor)
                    {
                        segment.Confidence = arrowFloor;
                    }
                    RemoveFlag(segment, SegmentFlags.LowConfidence);
                }
                RemoveFlag(segment, SegmentFlags.SizeUnknown);
                used.Add(segment);
                summary.Applied++;
            }

            int orphaned = summary.LabelsWithSize - summary.Applied - summary.Ambiguous
                - summary.Conflicts - summary.OutsideDrawing - summary.Unmatched;
            summary.Unmatched += Math.Max(0, orphaned);
            if (!geometryFirst && segments != null)
            {
                int stillUnknown = 0;
                foreach (CadSegment segment in segments)
                {
                    if (!segment.HasSize)
                    {
                        stillUnknown++;
                    }
                }
                if (stillUnknown > 0)
                {
                    summary.Notes.Add(stillUnknown + " run(s) still have no size and stay flagged.");
                }
            }
        }

        private static void ApplySystemFromTag(CadSegment segment, string text, FlowTraceConfig config, TagMatchSummary summary)
        {
            if (segment == null || string.IsNullOrWhiteSpace(text) || config == null || config.Detection == null
                || !config.Detection.Enabled || !config.Detection.UseTagText)
            {
                return;
            }

            TraceSystem fromTag;
            bool sideAssumed;
            if (!SystemDetector.TryFromTagText(text, out fromTag, out sideAssumed) || !TraceSystems.IsTraceable(fromTag))
            {
                return;
            }

            if (segment.System == fromTag)
            {
                // The tag agrees with whatever named the run: the system is now backed by evidence.
                RemoveFlag(segment, SegmentFlags.SystemGuessed);
                RemoveFlag(segment, SegmentFlags.SystemHinted);
                segment.AddFlag(SegmentFlags.SystemFromTag);
                if (sideAssumed)
                {
                    segment.AddFlag(SegmentFlags.ChwSideAssumed);
                    summary.ChwSideAssumedCount++;
                }
                summary.SystemsFromTag++;
                return;
            }

            // The tag names a different system than the layer did (or the layer had no system yet):
            // the drawing's own text wins.
            if (TraceSystems.IsTraceable(segment.System))
            {
                summary.Notes.Add("Tag '" + text + "' names " + TraceSystems.DisplayName(fromTag)
                    + " but the layer said " + TraceSystems.DisplayName(segment.System) + "; using the tag.");
            }
            segment.System = fromTag;
            RemoveFlag(segment, SegmentFlags.SystemHinted);
            RemoveFlag(segment, SegmentFlags.SystemGuessed);
            RemoveFlag(segment, SegmentFlags.LayerUnmapped);
            segment.AddFlag(SegmentFlags.SystemFromTag);
            if (sideAssumed)
            {
                segment.AddFlag(SegmentFlags.ChwSideAssumed);
                summary.ChwSideAssumedCount++;
                summary.Notes.Add("Tag '" + text + "' did not specify supply or return; defaulted to CHW - Supply.");
            }
            if (segment.State == SegmentStates.Excluded)
            {
                segment.State = SegmentStates.Pending;
            }
            summary.SystemsFromTag++;
        }

        /// <summary>True when the two runs are continuations of each other (shared endpoint, same system).</summary>
        private static bool IsSameRunJoint(CadSegment first, CadSegment second)
        {
            const double snapMm = 50.0;
            if (first == null || second == null || first.System != second.System)
            {
                return false;
            }
            return first.Start.DistanceMm2D(second.Start) <= snapMm
                || first.Start.DistanceMm2D(second.End) <= snapMm
                || first.End.DistanceMm2D(second.Start) <= snapMm
                || first.End.DistanceMm2D(second.End) <= snapMm;
        }

        private static bool IsDifferent(
            double? width,
            double? height,
            double? diameter,
            CadSegment segment)
        {
            const double tolerance = 25.0;
            if (diameter.HasValue && Math.Abs(diameter.Value - (segment.DiameterMm ?? diameter.Value)) > tolerance)
            {
                return true;
            }
            if (width.HasValue && Math.Abs(width.Value - (segment.WidthMm ?? width.Value)) > tolerance)
            {
                return true;
            }
            if (height.HasValue && Math.Abs(height.Value - (segment.HeightMm ?? height.Value)) > tolerance)
            {
                return true;
            }
            return false;
        }

        /// <summary>A rectangular tag on a pipe (or a round tag on a known rectangular duct) is a warning, not a size.</summary>
        private static string ShapeMismatch(CadSegment segment, SizeParser.SizeResult size)
        {
            if (size.RectHint && segment.System.IsPipe())
            {
                return "a rectangular size on a pipe run";
            }
            if (size.DiameterHint && segment.Shape == DuctShape.Rectangular && !segment.System.IsPipe())
            {
                return "a round size on a rectangular duct run";
            }
            return null;
        }

        private static void RemoveFlag(CadSegment segment, string flag)
        {
            for (int i = segment.Flags.Count - 1; i >= 0; i--)
            {
                if (string.Equals(segment.Flags[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    segment.Flags.RemoveAt(i);
                }
            }
        }

        private static List<LabelItem> CombineSplitLabels(IList<LabelItem> items)
        {
            if (items == null || items.Count < 2)
            {
                return items == null ? new List<LabelItem>() : new List<LabelItem>(items);
            }

            bool[] isSystemOnly = new bool[items.Count];
            bool[] isSizeOnly = new bool[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                LabelItem item = items[i];
                if (item == null || !item.HasText)
                {
                    continue;
                }
                TraceSystem sys;
                bool hasSys = SystemDetector.TryFromTagText(item.Text, out sys);
                SizeParser.SizeResult sz = SizeParser.ParseTag(item.Text, hasSys && sys.IsPipe());
                if (sz.IsEmpty && IsShortSystemOnlyLabel(item.Text))
                {
                    isSystemOnly[i] = true;
                }
                else if (!sz.IsEmpty && !hasSys)
                {
                    isSizeOnly[i] = true;
                }
            }

            // Pair each short system-only label ("SAD", "CHWP", "CHW-R") with its unique nearest
            // size-only neighbor ("450 x 200", "400 dia", "Ø400") when they sit tightly together.
            Dictionary<int, int> pairForSys = new Dictionary<int, int>();
            Dictionary<int, double> distForSize = new Dictionary<int, double>();
            Dictionary<int, int> ownerForSize = new Dictionary<int, int>();

            for (int i = 0; i < items.Count; i++)
            {
                if (!isSystemOnly[i])
                {
                    continue;
                }
                LabelItem a = items[i];
                int bestJ = -1;
                double bestD = double.MaxValue;
                double secondD = double.MaxValue;
                for (int j = 0; j < items.Count; j++)
                {
                    if (!isSizeOnly[j])
                    {
                        continue;
                    }
                    LabelItem b = items[j];
                    double limit = Math.Min(1500.0, Math.Max(600.0, Math.Max(a.HeightMm, b.HeightMm) * 4.0));
                    double dx = a.XMm - b.XMm;
                    double dy = a.YMm - b.YMm;
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    if (d > limit)
                    {
                        continue;
                    }
                    if (d < bestD)
                    {
                        secondD = bestD;
                        bestD = d;
                        bestJ = j;
                    }
                    else if (d < secondD)
                    {
                        secondD = d;
                    }
                }
                if (bestJ < 0)
                {
                    continue;
                }
                if (secondD < bestD * 1.2 + 1.0)
                {
                    continue;
                }
                double existingDist;
                if (distForSize.TryGetValue(bestJ, out existingDist))
                {
                    if (bestD < existingDist)
                    {
                        int prevOwner = ownerForSize[bestJ];
                        pairForSys.Remove(prevOwner);
                        ownerForSize[bestJ] = i;
                        distForSize[bestJ] = bestD;
                        pairForSys[i] = bestJ;
                    }
                }
                else
                {
                    ownerForSize[bestJ] = i;
                    distForSize[bestJ] = bestD;
                    pairForSys[i] = bestJ;
                }
            }

            if (pairForSys.Count == 0)
            {
                return new List<LabelItem>(items);
            }

            HashSet<int> consumedSize = new HashSet<int>(pairForSys.Values);
            List<LabelItem> result = new List<LabelItem>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                if (consumedSize.Contains(i))
                {
                    continue;
                }
                int partner;
                if (pairForSys.TryGetValue(i, out partner))
                {
                    LabelItem a = items[i];
                    LabelItem b = items[partner];
                    LabelItem combined = new LabelItem
                    {
                        XMm = (a.XMm + b.XMm) * 0.5,
                        YMm = (a.YMm + b.YMm) * 0.5,
                        Text = a.Text.Trim() + " " + b.Text.Trim(),
                        HeightMm = Math.Max(a.HeightMm, b.HeightMm),
                        RotationDeg = b.RotationDeg,
                        Entity = "COMBINED",
                        BlockName = a.BlockName
                    };
                    if (a.AnchorPoints != null)
                    {
                        foreach (LabelPoint anchor in a.AnchorPoints)
                        {
                            DwgCompanionEngine.AddUniqueAnchor(combined, anchor.XMm, anchor.YMm, anchor.Source);
                        }
                    }
                    if (b.AnchorPoints != null)
                    {
                        foreach (LabelPoint anchor in b.AnchorPoints)
                        {
                            DwgCompanionEngine.AddUniqueAnchor(combined, anchor.XMm, anchor.YMm, anchor.Source);
                        }
                    }
                    result.Add(combined);
                }
                else
                {
                    result.Add(items[i]);
                }
            }
            return result;
        }

        private static bool IsShortSystemOnlyLabel(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }
            string s = text.Trim().ToUpperInvariant().Replace(" ", "");
            switch (s)
            {
                case "SAD":
                case "SA":
                case "S/A":
                case "RAD":
                case "RA":
                case "R/A":
                case "EAD":
                case "EA":
                case "E/A":
                case "CHWP":
                case "CHW-P":
                case "CHWPS":
                case "CHWP-S":
                case "CHWP(S)":
                case "CHWSP":
                case "CHWPR":
                case "CHWP-R":
                case "CHWP(R)":
                case "CHWRP":
                case "CHWS":
                case "CHW-S":
                case "CHWR":
                case "CHW-R":
                case "CHW":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// When two parallel single-line CHW pipes run close together (e.g. CHWS and CHWR 250 mm
        /// apart), pairing treats them like one double-line duct. If distinct pipe tags sit on
        /// opposite sides (or name supply and return), split the pair back into its two raw lines.
        /// </summary>
        private static int UnpairForPipeTags(
            List<CadSegment> segments,
            List<Candidate> candidates,
            Func<double, double, TracePoint> pointMapper,
            double maxDistanceMm)
        {
            if (segments == null || candidates == null || candidates.Count < 2)
            {
                return 0;
            }

            List<TracePoint> pipePoints = new List<TracePoint>();
            List<TraceSystem> pipeSystems = new List<TraceSystem>();
            List<TracePoint> rectDuctPoints = new List<TracePoint>();
            foreach (Candidate candidate in candidates)
            {
                TracePoint pt = candidate.AnchorPoint != null
                    ? pointMapper(candidate.AnchorPoint.XMm, candidate.AnchorPoint.YMm)
                    : pointMapper(candidate.Label.XMm, candidate.Label.YMm);
                if (candidate.TagSystem.IsPipe() || (candidate.Size.DiameterHint && !candidate.TagSystem.IsDuct()))
                {
                    pipePoints.Add(pt);
                    pipeSystems.Add(candidate.TagSystem);
                }
                else if (candidate.TagSystem.IsDuct() && candidate.Size.RectHint)
                {
                    rectDuctPoints.Add(pt);
                }
            }
            if (pipePoints.Count < 2)
            {
                return 0;
            }

            List<CadSegment> additions = new List<CadSegment>();
            HashSet<int> toRemove = new HashSet<int>();

            for (int s = 0; s < segments.Count; s++)
            {
                CadSegment seg = segments[s];
                if (seg == null || !string.Equals(seg.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase)
                    || seg.SourceEdges == null || seg.SourceEdges.Count == 0)
                {
                    continue;
                }

                // Never shatter a real rectangular duct centerline back into border lines when a
                // rectangular duct tag ("SAD 450 x 200") sits on the same run.
                bool hasRectDuctTag = false;
                foreach (TracePoint ductPt in rectDuctPoints)
                {
                    double rawDuctMm;
                    if (EffectiveDistanceMm(ductPt, seg, true, out rawDuctMm) <= maxDistanceMm)
                    {
                        hasRectDuctTag = true;
                        break;
                    }
                }
                if (hasRectDuctTag)
                {
                    continue;
                }

                TracePoint dir = GeometryMath.Direction(seg.Start, seg.End);
                if (dir.X == 0 && dir.Y == 0)
                {
                    continue;
                }

                int nearCount = 0;
                bool hasPos = false;
                bool hasNeg = false;
                bool hasSupply = false;
                bool hasReturn = false;

                for (int p = 0; p < pipePoints.Count; p++)
                {
                    double rawMm;
                    double effMm = EffectiveDistanceMm(pipePoints[p], seg, true, out rawMm);
                    if (effMm > maxDistanceMm)
                    {
                        continue;
                    }
                    nearCount++;
                    double signed = GeometryMath.SignedDistance(seg.Start, dir, pipePoints[p]);
                    if (signed > 0.01) hasPos = true;
                    if (signed < -0.01) hasNeg = true;
                    if (pipeSystems[p] == TraceSystem.ChwSupply) hasSupply = true;
                    if (pipeSystems[p] == TraceSystem.ChwReturn) hasReturn = true;
                }

                if (nearCount >= 2 && ((hasPos && hasNeg) || (hasSupply && hasReturn)))
                {
                    toRemove.Add(s);
                    foreach (RawEdgePair pair in seg.SourceEdges)
                    {
                        AddUnpairedEdge(additions, pair.A0, pair.A1, pair.LayerA, seg.LevelName, seg.ZMm);
                        AddUnpairedEdge(additions, pair.B0, pair.B1, pair.LayerB, seg.LevelName, seg.ZMm);
                    }
                }
            }

            if (toRemove.Count == 0)
            {
                return 0;
            }

            for (int i = segments.Count - 1; i >= 0; i--)
            {
                if (toRemove.Contains(i))
                {
                    segments.RemoveAt(i);
                }
            }
            segments.AddRange(additions);
            return toRemove.Count;
        }

        private static void AddUnpairedEdge(
            List<CadSegment> output,
            TracePoint a,
            TracePoint b,
            string layer,
            string levelName,
            double zMm)
        {
            if (GeometryMath.LengthMm2D(a, b) < 1.0)
            {
                return;
            }
            output.Add(new CadSegment
            {
                Layer = layer ?? "",
                System = TraceSystem.Unknown,
                Start = a,
                End = b,
                Origin = "centre-line",
                Confidence = 0.85,
                LevelName = levelName,
                ZMm = zMm,
                State = SegmentStates.Pending
            });
        }

        private static double EffectiveDistanceMm(TracePoint point, CadSegment segment, bool geometryFirst, out double rawCenterMm)
        {
            rawCenterMm = TracePoint.FeetToMm(GeometryMath.PointToSegmentDistance(point, segment.Start, segment.End));
            if (geometryFirst && string.Equals(segment.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase)
                && segment.WidthMm.HasValue && segment.WidthMm.Value > 0)
            {
                return Math.Max(0.0, rawCenterMm - segment.WidthMm.Value * 0.5);
            }
            return rawCenterMm;
        }

        private static int GeometryAffinityTier(Candidate candidate, CadSegment segment)
        {
            bool isPaired = string.Equals(segment.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase);
            double? width = segment.WidthMm;
            // Demote suspected architectural background runs (hatched walls/columns, gray halftone)
            // so real hollow HVAC ducts and bright MEP pipes always win over nearby walls.
            int archPenalty = (segment.IsArchBackground && candidate.AnchorPoint == null) ? 2 : 0;

            if (candidate.Size.RectHint && !candidate.TagSystem.IsPipe())
            {
                if (isPaired && width.HasValue)
                {
                    bool matchesW = candidate.Size.WidthMm.HasValue
                        && Math.Abs(width.Value - candidate.Size.WidthMm.Value) <= Math.Max(45.0, candidate.Size.WidthMm.Value * 0.20);
                    if (matchesW)
                    {
                        return 0 + archPenalty;
                    }
                    // Matching only H (e.g. a 200 mm wall next to a 450 x 200 duct) must lose to a
                    // true 450 mm paired duct.
                    bool matchesH = candidate.Size.HeightMm.HasValue
                        && Math.Abs(width.Value - candidate.Size.HeightMm.Value) <= Math.Max(30.0, candidate.Size.HeightMm.Value * 0.12);
                    return (matchesH ? 1 : 2) + archPenalty;
                }
                return 3 + archPenalty;
            }

            if (candidate.TagSystem.IsPipe())
            {
                if (!isPaired)
                {
                    return 0 + archPenalty;
                }
                if (width.HasValue && candidate.Size.DiameterMm.HasValue
                    && Math.Abs(width.Value - candidate.Size.DiameterMm.Value) <= Math.Max(45.0, candidate.Size.DiameterMm.Value * 0.25))
                {
                    return 1 + archPenalty;
                }
                return 3 + archPenalty;
            }

            if (candidate.TagSystem.IsDuct() && candidate.Size.DiameterHint)
            {
                if (!isPaired)
                {
                    return 0 + archPenalty;
                }
                if (width.HasValue && candidate.Size.DiameterMm.HasValue
                    && Math.Abs(width.Value - candidate.Size.DiameterMm.Value) <= Math.Max(45.0, candidate.Size.DiameterMm.Value * 0.25))
                {
                    return 0 + archPenalty;
                }
                return 2 + archPenalty;
            }

            // Size-only tag with no system word.
            if (isPaired && width.HasValue)
            {
                if (candidate.Size.WidthMm.HasValue
                    && Math.Abs(width.Value - candidate.Size.WidthMm.Value) <= Math.Max(45.0, candidate.Size.WidthMm.Value * 0.20))
                {
                    return 0 + archPenalty;
                }
                if (candidate.Size.DiameterMm.HasValue
                    && Math.Abs(width.Value - candidate.Size.DiameterMm.Value) <= Math.Max(45.0, candidate.Size.DiameterMm.Value * 0.25))
                {
                    return 0 + archPenalty;
                }
            }
            return 1 + archPenalty;
        }

        // ------------------------------------------------------------------ geometry

        private static List<Hit> Match(
            IList<CadSegment> segments,
            List<Candidate> candidates,
            Func<double, double, TracePoint> pointMapper,
            double maxDistanceMm,
            double limitMm,
            bool geometryFirst)
        {
            List<List<Hit>> options = BuildTopMatchOptions(segments, candidates, pointMapper, maxDistanceMm, limitMm, geometryFirst, 1);
            List<Hit> hits = new List<Hit>(candidates.Count);
            foreach (List<Hit> list in options)
            {
                if (list.Count > 0)
                {
                    hits.Add(list[0]);
                }
            }
            return hits;
        }

        private static List<List<Hit>> BuildTopMatchOptions(
            IList<CadSegment> segments,
            List<Candidate> candidates,
            Func<double, double, TracePoint> pointMapper,
            double maxDistanceMm,
            double limitMm,
            bool geometryFirst,
            int maxPerCandidate)
        {
            List<List<Hit>> result = new List<List<Hit>>(candidates.Count);
            double limitFeet = TracePoint.MmToFeet(limitMm);
            double tierPenaltyMm = maxDistanceMm * 0.9;
            double rotBonusMm = Math.Min(120.0, maxDistanceMm * 0.25);
            double rotPenaltyMm = Math.Min(80.0, maxDistanceMm * 0.15);
            double centerLtBonusMm = Math.Min(60.0, maxDistanceMm * 0.12);
            double hvacScoreWeightMm = Math.Min(45.0, maxDistanceMm * 0.10);

            foreach (Candidate candidate in candidates)
            {
                bool byArrow = candidate.AnchorPoint != null;
                TracePoint point = byArrow
                    ? pointMapper(candidate.AnchorPoint.XMm, candidate.AnchorPoint.YMm)
                    : pointMapper(candidate.Label.XMm, candidate.Label.YMm);
                double candidateLimitMm = byArrow ? Math.Min(limitMm, Math.Max(maxDistanceMm, 800.0)) : limitMm;
                double candidateLimitFeet = byArrow ? TracePoint.MmToFeet(candidateLimitMm) : limitFeet;

                List<Hit> top = new List<Hit>();

                foreach (CadSegment segment in segments)
                {
                    bool isPaired = string.Equals(segment.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase);
                    double padFeet = candidateLimitFeet;
                    if (geometryFirst && isPaired && segment.WidthMm.HasValue && segment.WidthMm.Value > 0)
                    {
                        padFeet += TracePoint.MmToFeet(segment.WidthMm.Value * 0.5);
                    }
                    // Cheap rejection before the exact distance.
                    if (point.X < Math.Min(segment.Start.X, segment.End.X) - padFeet
                        || point.X > Math.Max(segment.Start.X, segment.End.X) + padFeet
                        || point.Y < Math.Min(segment.Start.Y, segment.End.Y) - padFeet
                        || point.Y > Math.Max(segment.Start.Y, segment.End.Y) + padFeet)
                    {
                        continue;
                    }
                    double rawCenterMm;
                    double effDistMm = EffectiveDistanceMm(point, segment, geometryFirst, out rawCenterMm);
                    if (effDistMm > candidateLimitMm)
                    {
                        continue;
                    }
                    int tier = geometryFirst ? GeometryAffinityTier(candidate, segment) : 0;
                    double score = effDistMm + tier * tierPenaltyMm;

                    // Crowded-corridor disambiguation: un-anchored tags are normally rotated parallel
                    // to the duct or pipe they label; prefer that axis over crossing runs nearby.
                    if (!byArrow && candidate.Label.HeightMm > 0 && segment.LengthMm >= 150.0)
                    {
                        double segAngleDeg = Math.Atan2(segment.End.Y - segment.Start.Y, segment.End.X - segment.Start.X) * 180.0 / Math.PI;
                        double diffDeg = AngleDiffMod180(candidate.Label.RotationDeg, segAngleDeg);
                        if (diffDeg <= 15.0)
                        {
                            score -= rotBonusMm;
                        }
                        else if (diffDeg >= 75.0)
                        {
                            score += rotPenaltyMm;
                        }
                    }

                    // Soft DWG linetype tie-breaker: CENTER/CENTRE single lines favor pipe tags.
                    if (candidate.TagSystem.IsPipe() && !isPaired && DwgCompanionEngine.IsCenterLineType(segment.LineTypeName))
                    {
                        score -= centerLtBonusMm;
                    }

                    // Gentle engineering-score tie-breaker from MepTopologyEngine (0..100).
                    if (!byArrow && segment.HvacScore >= 0)
                    {
                        score -= ((segment.HvacScore - 50.0) / 50.0) * hvacScoreWeightMm;
                    }

                    if (score < 0.0)
                    {
                        score = 0.0;
                    }

                    top.Add(new Hit
                    {
                        Candidate = candidate,
                        Segment = segment,
                        DistanceMm = effDistMm,
                        Score = score,
                        AnchorPriority = candidate.AnchorPriority,
                        ByLeaderArrow = byArrow
                    });
                }

                if (top.Count > 1)
                {
                    top.Sort(delegate(Hit a, Hit b)
                    {
                        int cmp = a.Score.CompareTo(b.Score);
                        return cmp != 0 ? cmp : a.DistanceMm.CompareTo(b.DistanceMm);
                    });
                }

                if (top.Count > 0)
                {
                    Hit secondHit = top.Count > 1 ? top[1] : null;
                    int keep = Math.Min(maxPerCandidate, top.Count);
                    if (top.Count > keep)
                    {
                        top.RemoveRange(keep, top.Count - keep);
                    }
                    // Preserve runner-up info for single-tag ambiguity checks.
                    for (int k = 0; k < top.Count; k++)
                    {
                        Hit runnerUp = (k == 0) ? secondHit : top[0];
                        if (runnerUp != null)
                        {
                            top[k].Second = runnerUp.Segment;
                            top[k].SecondMm = runnerUp.DistanceMm;
                            top[k].SecondScore = runnerUp.Score;
                        }
                    }
                }

                result.Add(top);
            }

            return result;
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

        private static Func<double, double, TracePoint> BuildPointMapper(
            string mode,
            CadImportInfo import,
            IList<CadSegment> segments,
            List<Candidate> candidates,
            TagMatchSummary summary)
        {
            switch (mode)
            {
                case ModeImportTransform:
                    if (import == null || import.Transform == null)
                    {
                        return null;
                    }
                    CadTransform transform = import.Transform;
                    return delegate(double xMm, double yMm)
                    {
                        return transform.ApplyPlan(xMm / 304.8, yMm / 304.8);
                    };

                case ModeIdentity:
                    return delegate(double xMm, double yMm)
                    {
                        return new TracePoint(xMm / 304.8, yMm / 304.8, 0);
                    };

                case ModeBoundsFit:
                    {
                        double scale;
                        double offsetX;
                        double offsetY;
                        if (!TryFitBounds(candidates, segments, out scale, out offsetX, out offsetY))
                        {
                            summary.Notes.Add("Tags are drawn at a different scale to the traced runs; 'bounds-fit' needs two dimensions.");
                            return null;
                        }
                        summary.Notes.Add(string.Format(
                            CultureInfo.InvariantCulture,
                            "Tag positions scaled by {0:0.###} to fit the traced drawing.",
                            scale));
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
            List<Candidate> candidates,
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
            foreach (Candidate candidate in candidates)
            {
                labelMinX = Math.Min(labelMinX, candidate.Label.XMm);
                labelMinY = Math.Min(labelMinY, candidate.Label.YMm);
                labelMaxX = Math.Max(labelMaxX, candidate.Label.XMm);
                labelMaxY = Math.Max(labelMaxY, candidate.Label.YMm);
            }

            double segMinX = double.MaxValue;
            double segMinY = double.MaxValue;
            double segMaxX = double.MinValue;
            double segMaxY = double.MinValue;
            foreach (CadSegment segment in segments)
            {
                foreach (TracePoint point in new[] { segment.Start, segment.End })
                {
                    segMinX = Math.Min(segMinX, point.X * 304.8);
                    segMinY = Math.Min(segMinY, point.Y * 304.8);
                    segMaxX = Math.Max(segMaxX, point.X * 304.8);
                    segMaxY = Math.Max(segMaxY, point.Y * 304.8);
                }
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
            // Only trust a fit where both axes agree - otherwise the drawing is rotated or mirrored and
            // guessing the placement would put tags on the wrong runs.
            if (Math.Abs(scaleX - scaleY) / Math.Max(scaleX, scaleY) > 0.05)
            {
                return false;
            }

            scale = (scaleX + scaleY) / 2.0;
            offsetX = TracePoint.MmToFeet(segMinX - labelMinX * scale);
            offsetY = TracePoint.MmToFeet(segMinY - labelMinY * scale);
            return true;
        }

        public static string NormalizeMode(string mode)
        {
            if (string.IsNullOrWhiteSpace(mode))
            {
                return ModeAuto;
            }
            string value = mode.Trim().ToLowerInvariant();
            switch (value)
            {
                case ModeImportTransform:
                case ModeIdentity:
                case ModeBoundsFit:
                    return value;
                default:
                    return ModeAuto;
            }
        }

        public static string DescribeMode(string mode)
        {
            switch (NormalizeMode(mode))
            {
                case ModeImportTransform: return "As placed in Revit (CAD link transform)";
                case ModeIdentity: return "Same coordinates as the drawing (no transform)";
                case ModeBoundsFit: return "Scaled to fit the traced runs";
                default: return "Automatic (try link transform, then raw, then scaled)";
            }
        }
    }
}
