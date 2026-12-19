using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.Revit.DB;
using FlowTrace.Core.Cad;
using FlowTrace.Core.Config;
using FlowTrace.Core.Geometry;
using FlowTrace.Core.Model;
using FlowTrace.Core.Revit;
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
