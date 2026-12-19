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

            List<Edge> edges = CenterlineBuilder.BuildEdges(scan.Curves, matcher, config);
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
            outcome.Layers = MergeLayerStats(scan.Layers, outcome.Segments);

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

        private static void ApplyPolicies(Document doc, FlowTraceConfig config, TraceOutcome outcome)
        {
            foreach (CadSegment segment in outcome.Segments)
            {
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
        }

        private static List<LayerStat> MergeLayerStats(List<LayerStat> scanLayers, List<CadSegment> segments)
        {
            if (scanLayers == null)
            {
                return new List<LayerStat>();
            }
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (CadSegment segment in segments)
            {
                int current;
                counts.TryGetValue(segment.Layer, out current);
                counts[segment.Layer] = current + 1;
            }
            foreach (LayerStat stat in scanLayers)
            {
                int count;
                stat.SegmentsProduced = counts.TryGetValue(stat.Name, out count) ? count : 0;
            }
            return scanLayers;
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
