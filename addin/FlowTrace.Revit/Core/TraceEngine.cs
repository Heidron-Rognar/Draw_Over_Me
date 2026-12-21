using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.Revit.DB;
using FlowTrace.Core.Cad;
using FlowTrace.Core.Config;
using FlowTrace.Core.Geometry;
using FlowTrace.Core.Model;
using FlowTrace.Core.Revit;
using FlowTrace.Core.Tags;
using Edge = FlowTrace.Core.Geometry.Edge;

namespace FlowTrace.Core
{
    public sealed class TraceOutcome
    {
        public List<CadSegment> Segments { get; set; } = new List<CadSegment>();
        public List<TraceExclusion> Exclusions { get; set; } = new List<TraceExclusion>();
        public List<string> Notes { get; set; } = new List<string>();
        public List<LayerStat> Layers { get; set; } = new List<LayerStat>();
        public PairOutcome Pairing { get; set; } = new PairOutcome();
        public string LevelName { get; set; }

        /// <summary>Result of the size-tag pass, when tags are enabled.</summary>
        public FlowTrace.Core.Tags.TagMatchSummary Tags { get; set; }

        /// <summary>Layers traced by guessing their system from the name or from a tag's text.</summary>
        public List<LayerStat> Detected { get; set; } = new List<LayerStat>();
        public double LevelElevationMm { get; set; }
        public int EdgeCount { get; set; }

        public int SegmentsWithSize
        {
            get
            {
                int count = 0;
                foreach (CadSegment segment in Segments)
                {
                    if (segment.HasSize)
                    {
                        count++;
                    }
                }
                return count;
            }
        }

        public int FlaggedCount
        {
            get
            {
                int count = 0;
                foreach (CadSegment segment in Segments)
                {
                    if (segment.Flags != null && segment.Flags.Count > 0)
                    {
                        count++;
                    }
                }
                return count;
            }
        }
    }

    /// <summary>
    /// CAD curves -> reviewable, buildable runs. Pure computation: reads the document, writes nothing.
    /// </summary>
    public static class TraceEngine
    {
        /// <summary>
        /// Runs the active trace workflow (geometry + tags first by default, or layer rules first
        /// when Detection.GeometryFirst is false) and returns both the outcome and the tag summary.
        /// Shared by Pipeline.Preview, ScanCommand and TagForm.Test so every screen reports the same numbers.
        /// </summary>
        public static TraceOutcome RunWithTags(Document doc, ScanResult scan, FlowTraceConfig config, out FlowTrace.Core.Tags.TagMatchSummary tags)
        {
            if (config == null)
            {
                config = new FlowTraceConfig();
                config.Normalize();
            }

            if (config.Detection != null && config.Detection.Enabled && config.Detection.GeometryFirst)
            {
                if (config.Detection.TagAnchored)
                {
                    return RunTagAnchored(doc, scan, config, out tags);
                }
                return RunGeometryFirst(doc, scan, config, out tags);
            }

            Dictionary<string, LayerHint> hints = TagPipeline.HintLayers(config, scan);
            TraceOutcome trace = Run(doc, scan, config, hints);
            tags = TagPipeline.Apply(config, scan, trace);
            if (tags == null)
            {
                SystemDetector.FinalizeAfterTags(trace, config);
            }
            return trace;
        }

        /// <summary>
        /// Shared candidate building for the geometry-first family: every usable curve becomes a
        /// paired-edge centreline or a single-line candidate (internal only - which candidates are
        /// actually drawn is decided by the caller), mitred paired elbows are joined so centrelines
        /// meet at corners, and levels are seeded.
        /// </summary>
        private static TraceOutcome BuildGeometryFirstCandidates(Document doc, ScanResult scan, FlowTraceConfig config)
        {
            TraceOutcome outcome = new TraceOutcome();
            LayerMatcher matcher = new LayerMatcher(config);

            List<Edge> edges = CenterlineBuilder.BuildAllEdges(scan.Curves, matcher, config);
            outcome.EdgeCount = edges.Count;

            if (edges.Count == 0)
            {
                outcome.Notes.Add("No usable CAD curves were found to detect duct or CHW pipe geometry.");
                outcome.Layers = scan.Layers;
                return outcome;
            }

            PairOutcome pairing = CenterlineBuilder.PairGeometryFirst(edges, config);
            outcome.Pairing = pairing;

            CleanOutcome cleaned = RunCleaner.Clean(pairing.Runs, config, true);
            outcome.Segments = cleaned.Segments;
            outcome.Exclusions = cleaned.Exclusions;
            outcome.Notes.AddRange(cleaned.Notes);

            int elbows = CenterlineBuilder.JoinPairedElbows(outcome.Segments, config);
            if (elbows > 0)
            {
                outcome.Notes.Add(string.Format(CultureInfo.InvariantCulture,
                    "Joined {0} paired-edge elbow corner(s) so duct centrelines meet at the bend.", elbows));
            }

            // Seed levels first so tag-unpaired segments inherit the host level too.
            ApplyLevels(doc, scan, config, outcome);
            return outcome;
        }

        /// <summary>Finalize elevations, SourceIds, policies and layer stats for resolved geometry-first runs.</summary>
        private static void FinishGeometryFirst(Document doc, ScanResult scan, FlowTraceConfig config, TraceOutcome outcome, FlowTrace.Core.Tags.TagMatchSummary summary)
        {
            ApplyLevels(doc, scan, config, outcome);
            ApplyPolicies(doc, config, outcome);
            foreach (CadSegment segment in outcome.Segments)
            {
                segment.SourceId = RunCleaner.BuildSourceId(segment);
            }

            outcome.Tags = summary;
            outcome.Layers = SystemDetector.MergeLayerStats(scan.Layers, outcome.Segments);
            outcome.Detected = CollectDetected(outcome.Layers);

            foreach (string note in summary.Notes)
            {
                if (note.StartsWith("Skipped tag", StringComparison.OrdinalIgnoreCase)
                    || note.StartsWith("Tag '", StringComparison.OrdinalIgnoreCase)
                    || note.StartsWith("Propagated ", StringComparison.OrdinalIgnoreCase))
                {
                    outcome.Notes.Add(note);
                }
            }
            if (outcome.Pairing != null && outcome.Pairing.PairedModeUsed)
            {
                outcome.Notes.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "Geometry scan: {0} paired duct edge(s) -> {1} centerline run(s), {2} single-line edge(s).",
                    outcome.Pairing.PairedEdgeCount, outcome.Pairing.PairedEdgeCount / 2, outcome.Pairing.UnpairedEdgeCount));
            }
        }

        /// <summary>
        /// Tag-anchored workflow (default): read the drawing's tags first ("SAD 450 x 200",
        /// "CHWP 400 dia", "CHWP Ø400") and draw only over the geometry each tag names - paired
        /// edges whose gap matches a rectangular tag, the single pipe line (or the one edge of a
        /// double-line pipe pair) a CHWP tag sits on - then grow those seeded runs along their own
        /// elbows/continuations. Every candidate no tag (or tagged run) reaches is dropped, so
        /// walls, grids and other background lines are never drawn as ducts/pipes. Falls back to
        /// the geometry-first sweep + layer rules only when no readable tags exist at all.
        /// </summary>
        public static TraceOutcome RunTagAnchored(Document doc, ScanResult scan, FlowTraceConfig config, out FlowTrace.Core.Tags.TagMatchSummary tags)
        {
            if (scan == null)
            {
                throw new ArgumentNullException("scan");
            }
            if (config == null)
            {
                config = new FlowTraceConfig();
                config.Normalize();
            }

            TraceOutcome outcome = BuildGeometryFirstCandidates(doc, scan, config);
            if (outcome.EdgeCount == 0)
            {
                tags = new FlowTrace.Core.Tags.TagMatchSummary { TagAnchored = true };
                outcome.Tags = tags;
                return outcome;
            }

            FlowTrace.Core.Tags.TagMatchSummary summary = new FlowTrace.Core.Tags.TagMatchSummary { TagAnchored = true };
            bool anchored = false;

            if (config.Tags != null && config.Tags.Enabled)
            {
                FlowTrace.Core.Tags.LabelSourceResult source;
                CadImportInfo import;
                string error;
                FlowTrace.Core.Tags.LabelSet labels = TagPipeline.ReadLabels(config, scan, out source, out import, out error);
                if (!source.Found)
                {
                    summary.Notes.Add(source.Note);
                    outcome.Notes.Add("Tag-anchored tracing found no readable DWG/DXF/CSV tag file, so it fell back to "
                        + "geometry + layer rules. Link the DWG (or pick it in Size tags) so its 'SAD 450 x 200' / "
                        + "'CHWP Ø400' tags can seed the runs directly.");
                }
                else if (error != null || labels == null)
                {
                    summary.SourceFile = source.Path;
                    summary.Kind = source.Kind;
                    summary.Notes.Add("Reading the tag file failed: " + (error ?? "empty result"));
                    outcome.Notes.Add("Tag-anchored tracing could not read the tag file; falling back to geometry + layer rules.");
                }
                else
                {
                    if (import != null && string.IsNullOrEmpty(import.SourcePath))
                    {
                        summary.Notes.Add("The CAD is imported (not linked), so the drawing's own placement is unknown; "
                            + "tag positions are placed as-is.");
                    }

                    FlowTrace.Core.Tags.TagAnchoredResult result = FlowTrace.Core.Tags.TagAnchoredTracer.Apply(
                        outcome.Segments, labels, import, config);
                    summary = result.Summary;
                    summary.TagAnchored = true;
                    summary.SourceFile = source.Path;
                    summary.Kind = source.Kind;
                    if (string.IsNullOrEmpty(summary.Units))
                    {
                        summary.Units = labels.Units;
                    }
                    if (!string.IsNullOrEmpty(source.Note))
                    {
                        summary.Notes.Insert(0, source.Note);
                    }

                    if (result.HasUsableTags)
                    {
                        anchored = true;
                        SystemDetector.PropagateTagsAlongRuns(outcome.Segments, config, summary);

                        HashSet<CadSegment> keptSet = new HashSet<CadSegment>();
                        foreach (CadSegment segment in outcome.Segments)
                        {
                            if (segment != null && (result.Seeded.Contains(segment) || segment.HasFlag(SegmentFlags.TagPropagated)))
                            {
                                keptSet.Add(segment);
                            }
                        }
                        int droppedPairs = 0;
                        int droppedLines = 0;
                        List<CadSegment> kept = new List<CadSegment>();
                        foreach (CadSegment segment in outcome.Segments)
                        {
                            if (segment == null)
                            {
                                continue;
                            }
                            if (keptSet.Contains(segment))
                            {
                                kept.Add(segment);
                            }
                            else if (string.Equals(segment.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase))
                            {
                                droppedPairs++;
                            }
                            else
                            {
                                droppedLines++;
                            }
                        }
                        summary.UntaggedPairsDropped = droppedPairs;
                        summary.UntaggedLinesDropped = droppedLines;
                        outcome.Segments = kept;

                        outcome.Notes.Add(string.Format(CultureInfo.InvariantCulture,
                            "Tag-anchored tracing: drew {0} directly tagged run(s) plus {1} propagated along the same runs; "
                            + "skipped {2} untagged paired run(s) and {3} untagged line(s). Untagged walls, grids and "
                            + "background lines are not drawn as ducts or pipes.",
                            result.Seeded.Count, summary.Propagated, droppedPairs, droppedLines));
                    }
                    else
                    {
                        outcome.Notes.Add("Tag-anchored tracing found no usable duct/CHW tags in "
                            + System.IO.Path.GetFileName(source.Path) + "; falling back to layer rules for this scan.");
                    }
                }
            }
            else
            {
                summary.Notes.Add("Size tags are disabled; tag-anchored tracing fell back to geometry + layer rules.");
            }

            if (!anchored)
            {
                SystemDetector.PropagateTagsAlongRuns(outcome.Segments, config, summary);
                SystemDetector.ApplySecondaryLayerRules(outcome, new LayerMatcher(config), config, summary);
            }

            FinishGeometryFirst(doc, scan, config, outcome, summary);

            if (outcome.Segments.Count == 0)
            {
                outcome.Notes.Add(anchored
                    ? "Tags were read but none landed on matching duct/CHW geometry, so nothing was drawn over. "
                        + "Check the tag alignment in Size tags (linked DWG placement is the reliable option)."
                    : "No duct or CHW runs were confirmed by tags or secondary layer rules. "
                        + "Check Size tags (make sure the .dwg file is readable) or open Layer mapping as a fallback.");
            }

            tags = summary;
            return outcome;
        }

        /// <summary>
        /// Primary workflow: detect duct-like (paired parallel edges) and pipe-like (single straight
        /// line) geometry across the whole DWG regardless of layer, match drawing tags ("SAD 450 x 200",
        /// "CHWP 400 dia", "CHWP Ø400"), propagate along connected matching runs, and apply layer rules
        /// only as a secondary fallback for runs no tag settled.
        /// </summary>
        public static TraceOutcome RunGeometryFirst(Document doc, ScanResult scan, FlowTraceConfig config, out FlowTrace.Core.Tags.TagMatchSummary tags)
        {
            if (scan == null)
            {
                throw new ArgumentNullException("scan");
            }
            if (config == null)
            {
                config = new FlowTraceConfig();
                config.Normalize();
            }

            TraceOutcome outcome = BuildGeometryFirstCandidates(doc, scan, config);
            if (outcome.EdgeCount == 0)
            {
                tags = new FlowTrace.Core.Tags.TagMatchSummary();
                outcome.Tags = tags;
                return outcome;
            }
            PairOutcome pairing = outcome.Pairing;
            LayerMatcher matcher = new LayerMatcher(config);

            FlowTrace.Core.Tags.TagMatchSummary summary = new FlowTrace.Core.Tags.TagMatchSummary();
            if (config.Tags != null && config.Tags.Enabled)
            {
                FlowTrace.Core.Tags.LabelSourceResult source;
                CadImportInfo import;
                string error;
                FlowTrace.Core.Tags.LabelSet labels = TagPipeline.ReadLabels(config, scan, out source, out import, out error);
                if (!source.Found)
                {
                    summary.SourceFile = "";
                    summary.Notes.Add(source.Note);
                    outcome.Notes.Add("Geometry-first found " + (pairing.PairedEdgeCount / 2)
                        + " duct-like paired run(s) and " + pairing.UnpairedEdgeCount
                        + " single line(s), but no tag file was found to read 'SAD 450 x 200' / 'CHWP Ø400' tags. "
                        + "Falling back to secondary layer rules/names.");
                }
                else
                {
                    summary.SourceFile = source.Path;
                    summary.Kind = source.Kind;
                    if (!string.IsNullOrEmpty(source.Note))
                    {
                        summary.Notes.Add(source.Note);
                    }
                    if (error != null || labels == null)
                    {
                        summary.Notes.Add("Reading the tag file failed: " + (error ?? "empty result"));
                    }
                    else
                    {
                        summary.Units = labels.Units;
                        if (import != null && string.IsNullOrEmpty(import.SourcePath))
                        {
                            summary.Notes.Add("The CAD is imported (not linked), so the drawing's own placement is unknown; "
                                + "tag positions are placed as-is.");
                        }

                        FlowTrace.Core.Tags.TagMatchSummary matched = FlowTrace.Core.Tags.TagMatcher.ApplyGeometryFirst(
                            outcome.Segments, labels, import, config);
                        matched.SourceFile = source.Path;
                        matched.Kind = source.Kind;
                        if (string.IsNullOrEmpty(matched.Units))
                        {
                            matched.Units = labels.Units;
                        }
                        matched.Notes.InsertRange(0, summary.Notes);
                        summary = matched;
                    }
                }
            }
            else
            {
                summary.Notes.Add("Size tags are disabled; geometry-first fell back to secondary layer rules/names.");
            }

            // Propagate tags along connected matching runs (elbows / continuations without repeated labels).
            SystemDetector.PropagateTagsAlongRuns(outcome.Segments, config, summary);

            // Secondary layer fallback only for runs no tag settled; drop remaining untagged background geometry.
            SystemDetector.ApplySecondaryLayerRules(outcome, matcher, config, summary);

            // Finalize elevations, SourceIds and policies for the resolved systems.
            FinishGeometryFirst(doc, scan, config, outcome, summary);
            if (outcome.Segments.Count == 0)
            {
                outcome.Notes.Add("No duct or CHW runs were confirmed by tags or secondary layer rules. "
                    + "Check Size tags (make sure the .dwg file is readable) or open Layer mapping as a fallback.");
            }

            tags = summary;
            return outcome;
        }

        public static TraceOutcome Run(Document doc, ScanResult scan, FlowTraceConfig config)
        {
            return Run(doc, scan, config, null);
        }

        /// <summary>
        /// Traces the scan. <paramref name="layerHints"/> are layers the rules do not cover that a
        /// size tag naming a system was found on: their runs are traced as candidates and the tag
        /// pass settles their system (see SystemDetector.HintLayers).
        /// </summary>
        public static TraceOutcome Run(Document doc, ScanResult scan, FlowTraceConfig config, IDictionary<string, LayerHint> layerHints)
        {
            if (scan == null)
            {
                throw new ArgumentNullException("scan");
            }
            if (config == null)
            {
                config = new FlowTraceConfig();
                config.Normalize();
            }

            TraceOutcome outcome = new TraceOutcome();
            LayerMatcher matcher = new LayerMatcher(config);

            List<Edge> edges = CenterlineBuilder.BuildEdges(scan.Curves, matcher, config, layerHints);
            outcome.EdgeCount = edges.Count;

            if (edges.Count == 0)
            {
                outcome.Notes.Add("No CAD curves matched a traced system. Map the duct and CHW layers in the Mapping window.");
                outcome.Layers = scan.Layers;
                return outcome;
            }

            PairOutcome pairing = CenterlineBuilder.Pair(edges, config);
            outcome.Pairing = pairing;

            CleanOutcome cleaned = RunCleaner.Clean(pairing.Runs, config);
            outcome.Segments = cleaned.Segments;
            outcome.Exclusions = cleaned.Exclusions;
            outcome.Notes.AddRange(cleaned.Notes);

            ApplyLevels(doc, scan, config, outcome);
            ApplyPolicies(doc, config, outcome);
            outcome.Layers = SystemDetector.MergeLayerStats(scan.Layers, outcome.Segments);
            outcome.Detected = CollectDetected(outcome.Layers);

            if (pairing.PairedModeUsed)
            {
                outcome.Notes.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "Paired-edge detection used: {0} edges paired, {1} unpaired.",
                    pairing.PairedEdgeCount, pairing.UnpairedEdgeCount));
            }
            return outcome;
        }

        private static void ApplyLevels(Document doc, ScanResult scan, FlowTraceConfig config, TraceOutcome outcome)
        {
            LevelResolver resolver = new LevelResolver(doc);
            string configuredLevel = config.Geometry.LevelName;

            ElementId importLevelId = ElementId.InvalidElementId;
            double importZFeet = 0;
            if (scan.Imports != null && scan.Imports.Count > 0)
            {
                foreach (CadImportInfo info in scan.Imports)
                {
                    if (!string.IsNullOrWhiteSpace(info.LevelName))
                    {
                        Level candidate = resolver.FindByName(info.LevelName);
                        if (candidate != null)
                        {
                            importLevelId = candidate.Id;
                            break;
                        }
                    }
                }
            }

            Level level = resolver.Resolve(configuredLevel, importLevelId, importZFeet);
            if (level == null)
            {
                outcome.Notes.Add("No levels found in the model. Create a level before building.");
                return;
            }

            outcome.LevelName = level.Name;
            outcome.LevelElevationMm = LevelResolver.ElevationMm(level);

            foreach (CadSegment segment in outcome.Segments)
            {
                segment.LevelName = level.Name;
                SystemProfile profile = config.ProfileFor(segment.System);
                segment.ZMm = outcome.LevelElevationMm + profile.ElevationMm;
            }
            foreach (TraceExclusion exclusion in outcome.Exclusions)
            {
                if (string.IsNullOrEmpty(exclusion.SourceId))
                {
                    exclusion.SourceId = BuildExclusionId(exclusion);
                }
            }
        }

        private static List<LayerStat> CollectDetected(List<LayerStat> layers)
        {
            List<LayerStat> detected = new List<LayerStat>();
            if (layers == null)
            {
                return detected;
            }
            foreach (LayerStat stat in layers)
            {
                if (stat != null && (stat.MatchedBy == SystemDetector.GuessedMatchedBy || stat.MatchedBy == SystemDetector.TagMatchedBy))
                {
                    detected.Add(stat);
                }
            }
            return detected;
        }

        private static void ApplyPolicies(Document doc, FlowTraceConfig config, TraceOutcome outcome)
        {
            int sizedByAspect = 0;
            foreach (CadSegment segment in outcome.Segments)
            {
                if (ApplyAspectRatioHeight(segment, config))
                {
                    sizedByAspect++;
                }

                if (!segment.HasSize)
                {
                    segment.AddFlag(SegmentFlags.SizeUnknown);
                    SystemProfile profile = config.ProfileFor(segment.System);
                    bool allowDefault = string.Equals(config.Policies.UnknownSizePolicy, "default-with-flag", StringComparison.OrdinalIgnoreCase);
                    if (allowDefault && !string.IsNullOrWhiteSpace(profile.DefaultSize))
                    {
                        SizeParser.SizeResult size = SizeParser.Parse(profile.DefaultSize, segment.System.IsPipe());
                        SizeParser.Apply(segment, size);
                        if (segment.HasSize)
                        {
                            segment.SizeSource = SizeSources.Default;
                            segment.AddFlag("default size applied");
                        }
                    }
                }

                if (segment.Confidence < config.Tolerances.LowConfidenceThreshold)
                {
                    segment.AddFlag(SegmentFlags.LowConfidence);
                }

                if (!TraceSystems.IsTraceable(segment.System))
                {
                    segment.State = SegmentStates.Excluded;
                    segment.AddFlag(SegmentFlags.LayerUnmapped);
                }
            }

            if (sizedByAspect > 0)
            {
                outcome.Notes.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} rectangular duct run(s) got a height from the width:height ratio ({1:0.##}:1) because no tag or layer rule supplied a size. They are flagged 'height from aspect ratio'.",
                    sizedByAspect,
                    config.Geometry.DuctAspectRatio));
            }
        }

        /// <summary>
        /// A plan view draws a rectangular duct's width - the gap between its two long edges - but
        /// never its height. With an aspect ratio configured, the height follows from the width so the
        /// run can be built; without one the run stays "size unknown" and is skipped by the build.
        /// </summary>
        /// <returns>True when a height was derived.</returns>
        private static bool ApplyAspectRatioHeight(CadSegment segment, FlowTraceConfig config)
        {
            if (segment == null || config == null || config.Geometry == null)
            {
                return false;
            }
            if (segment.HasSize || !segment.System.IsDuct() || segment.IsRound)
            {
                return false;
            }
            if (!segment.WidthMm.HasValue || segment.WidthMm.Value <= 0)
            {
                return false;
            }

            double ratio = config.Geometry.DuctAspectRatio;
            if (ratio < 1.0)
            {
                return false;
            }

            // Round to the nearest 5 mm, the same grid the paired-edge width uses, and never below
            // 25 mm so a nonsense ratio cannot produce a sliver.
            double height = Math.Round(segment.WidthMm.Value / ratio / 5.0) * 5.0;
            segment.HeightMm = Math.Max(25.0, height);
            if (segment.Shape == DuctShape.Undefined)
            {
                segment.Shape = DuctShape.Rectangular;
            }
            segment.SizeSource = SizeSources.Geometry;
            segment.AddFlag(SegmentFlags.SizeFromAspect);
            return true;
        }

        private static string BuildExclusionId(TraceExclusion exclusion)
        {
            CadSegment probe = new CadSegment
            {
                Layer = exclusion.Layer,
                System = exclusion.System,
                Start = exclusion.A,
                End = exclusion.B
            };
            return RunCleaner.BuildSourceId(probe);
        }
    }
}
