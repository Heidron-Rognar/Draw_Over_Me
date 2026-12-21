using System.Collections.Generic;
using FlowTrace.Core.Cad;
using FlowTrace.Core.Geometry;
using FlowTrace.Core.Model;

namespace FlowTrace.Core
{
    /// <summary>Result of one trace pass: segments, exclusions, notes and the tag summary.</summary>
    public sealed class TraceOutcome
    {
        public List<CadSegment> Segments { get; set; } = new List<CadSegment>();
        public List<TraceExclusion> Exclusions { get; set; } = new List<TraceExclusion>();
        public List<string> Notes { get; set; } = new List<string>();
        public List<LayerStat> Layers { get; set; } = new List<LayerStat>();
        public PairOutcome Pairing { get; set; } = new PairOutcome();

        /// <summary>Raw CAD edges before pairing (geometry-first family). Tag-anchored tracing re-pairs these at tagged widths.</summary>
        public List<Edge> RawEdges { get; set; } = new List<Edge>();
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
}
