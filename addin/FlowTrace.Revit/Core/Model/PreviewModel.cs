using System;
using System.Collections.Generic;
using System.Globalization;
using FlowTrace.Core.Config;

namespace FlowTrace.Core.Model
{
    /// <summary>
    /// The reviewable artifact. Written to preview.json next to the .rvt and consumed by the
    /// browser review page (web/) as well as by the Build command.
    /// All coordinates are millimetres relative to <see cref="Bounds"/>' origin.
    /// </summary>
    public sealed class PreviewModel
    {
        public const int CurrentSchemaVersion = 5;

        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public string Generator { get; set; } = "FlowTrace";
        public string GeneratedUtc { get; set; } = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
        public string Units { get; set; } = "mm";
        public PreviewDocument Document { get; set; } = new PreviewDocument();
        public PreviewBounds Bounds { get; set; } = new PreviewBounds();
        public List<PreviewLevel> Levels { get; set; } = new List<PreviewLevel>();
        public List<PreviewSystemSummary> Systems { get; set; } = new List<PreviewSystemSummary>();
        public List<PreviewLayerSummary> Layers { get; set; } = new List<PreviewLayerSummary>();
        public PreviewCounts Counts { get; set; } = new PreviewCounts();
        public List<PreviewSegment> Segments { get; set; } = new List<PreviewSegment>();
        public List<PreviewExclusion> Exclusions { get; set; } = new List<PreviewExclusion>();
        public PreviewSettings Settings { get; set; } = new PreviewSettings();
        public PreviewTagInfo Tags { get; set; } = new PreviewTagInfo();
        public List<string> Notes { get; set; } = new List<string>();
        public List<PreviewCadFile> CadFiles { get; set; } = new List<PreviewCadFile>();
    }

    public sealed class PreviewDocument
    {
        public string Title { get; set; } = "";
        public string Number { get; set; } = "";
        public string Path { get; set; } = "";
        public string RevitVersion { get; set; } = "";
        public string ProjectName { get; set; } = "";
        public string ViewName { get; set; } = "";
    }

    public sealed class PreviewBounds
    {
        public double MinX { get; set; }
        public double MinY { get; set; }
        public double MaxX { get; set; }
        public double MaxY { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }

        /// <summary>Project coordinates (mm) that the relative preview coordinates hang off.</summary>
        public double OriginX { get; set; }
        public double OriginY { get; set; }
    }

    public sealed class PreviewLevel
    {
        public string Name { get; set; } = "";
        public double ElevationMm { get; set; }
        public int ElementId { get; set; }
    }

    public sealed class PreviewSystemSummary
    {
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        public string Color { get; set; } = "";
        public int Count { get; set; }
        public int Flagged { get; set; }
        public double LengthM { get; set; }
        public double SurfaceAreaM2 { get; set; }
        public string ElevationMm { get; set; } = "";
        public string TypeName { get; set; } = "";
        public string SystemTypeName { get; set; } = "";
    }

    public sealed class PreviewLayerSummary
    {
        public string Name { get; set; } = "";
        public int Curves { get; set; }
        public int Segments { get; set; }
        public string System { get; set; } = TraceSystems.UnknownKey;
        public string MatchedBy { get; set; } = "";
        public double Confidence { get; set; }
        public bool Ignored { get; set; }

        /// <summary>True when the system came from a name guess or a tag rather than a layer rule.</summary>
        public bool Detected { get; set; }
    }

    public sealed class PreviewCounts
    {
        public int Segments { get; set; }
        public int Excluded { get; set; }
        public int Flagged { get; set; }
        public int UnmappedLayers { get; set; }
        public int Layers { get; set; }
        public double TotalLengthM { get; set; }
        public double DuctSurfaceAreaM2 { get; set; }
        public int Approved { get; set; }
    }

    public sealed class PreviewSegment
    {
        public string Id { get; set; } = "";
        public string SourceId { get; set; } = "";
        public string Layer { get; set; } = "";
        public string System { get; set; } = TraceSystems.UnknownKey;
        public string Level { get; set; } = "";

        // Plan coordinates in mm, relative to PreviewBounds origin.
        public double X1 { get; set; }
        public double Y1 { get; set; }
        public double X2 { get; set; }
        public double Y2 { get; set; }
        public double ZMm { get; set; }
        public double LengthMm { get; set; }

        public string SizeLabel { get; set; } = "";
        public double? WidthMm { get; set; }
        public double? HeightMm { get; set; }
        public double? DiameterMm { get; set; }
        public string Shape { get; set; } = "";
        public string SizeText { get; set; } = "";

        /// <summary>tag | layer | rule | geometry | default | review | none.</summary>
        public string SizeSource { get; set; } = "";

        public double Confidence { get; set; }

        /// <summary>Explainable 0..100 HVAC likelihood score (-1 when not computed).</summary>
        public int HvacScore { get; set; } = -1;

        /// <summary>Human-readable breakdown behind HvacScore.</summary>
        public string HvacReason { get; set; } = "";

        /// <summary>Active engineering feature keys for local self-learning.</summary>
        public List<string> HvacFeatures { get; set; } = new List<string>();

        /// <summary>Nearby CAD INSERT block names for learning custom firm blocks.</summary>
        public List<string> NearbyBlocks { get; set; } = new List<string>();

        /// <summary>rule | guess | tag | none - where the system came from. Missing in pre-v4 previews.</summary>
        public string SystemSource { get; set; } = SystemSources.Rule;

        public List<string> Flags { get; set; } = new List<string>();
        public string State { get; set; } = SegmentStates.Pending;
        public string ElementId { get; set; }
        public string ElementUniqueId { get; set; }
    }

    public sealed class PreviewExclusion
    {
        public string SourceId { get; set; } = "";
        public string Layer { get; set; } = "";
        public string System { get; set; } = TraceSystems.UnknownKey;
        public string Reason { get; set; } = "";
        public double LengthMm { get; set; }
        public double X1 { get; set; }
        public double Y1 { get; set; }
        public double X2 { get; set; }
        public double Y2 { get; set; }
    }

    public sealed class PreviewSettings
    {
        public string Mode { get; set; } = "auto";
        public double MinPairWidthMm { get; set; }
        public double MaxPairWidthMm { get; set; }
        public double SnapToleranceMm { get; set; }
        public double MinSegmentLengthMm { get; set; }
        public double LowConfidenceThreshold { get; set; }
        public string UnknownSizePolicy { get; set; } = "skip";
        public string ConfigPath { get; set; } = "";
        public string ProfileName { get; set; } = "";
        public string TagSource { get; set; } = "";
        public string TagAlignment { get; set; } = "";
        public bool SizeTagsEnabled { get; set; }

        /// <summary>System detection from layer names and tag text is on.</summary>
        public bool SystemDetectionEnabled { get; set; } = true;

        /// <summary>True when geometry + tags ran first and layer rules were secondary (schema v5).</summary>
        public bool GeometryFirst { get; set; } = true;

        /// <summary>True when tags seeded the runs and only tagged geometry was drawn over (schema v6).</summary>
        public bool TagAnchored { get; set; }
    }

    /// <summary>How the drawing's size tags were read and placed. Shown on the review page.</summary>
    public sealed class PreviewTagInfo
    {
        public string SourceFile { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Units { get; set; } = "";
        public string Alignment { get; set; } = "";
        public int LabelsRead { get; set; }
        public int LabelsWithSize { get; set; }
        public int Applied { get; set; }
        public int Ambiguous { get; set; }
        public int Unmatched { get; set; }
        public int Conflicts { get; set; }
        public double MatchRate { get; set; }

        /// <summary>Runs whose system was read from a tag's text ("SAD 450 x 200", "CHWP 400 dia", "DN150 CHWS").</summary>
        public int SystemsFromTag { get; set; }

        /// <summary>Connected untagged runs that inherited system and size from a tagged neighbor.</summary>
        public int Propagated { get; set; }

        /// <summary>CHW/CHWP tags with no supply/return marker that defaulted to CHW - Supply.</summary>
        public int ChwSideAssumedCount { get; set; }

        /// <summary>Geometry-first mode: untagged paired background runs dropped (e.g. walls).</summary>
        public int UntaggedPairsDropped { get; set; }

        /// <summary>Geometry-first mode: untagged single-line background runs dropped (e.g. grids/walls).</summary>
        public int UntaggedLinesDropped { get; set; }

        /// <summary>Runs pinned directly via MLEADER, classic LEADER, or polyline-leader arrowhead tips.</summary>
        public int MatchedByLeaderArrow { get; set; }

        /// <summary>Segments enriched with DWG linetype/color semantics via DwgCompanionEngine.</summary>
        public int SemanticsEnriched { get; set; }

        /// <summary>Concentric duct elbow arc pairs detected from the CAD file.</summary>
        public int ConcentricElbows { get; set; }

        /// <summary>Tapered duct reducer fittings detected between collinear paired ducts.</summary>
        public int DuctReducers { get; set; }

        /// <summary>Runs anchored by classified HVAC INSERT blocks.</summary>
        public int HvacBlocksMatched { get; set; }

        /// <summary>Door-swing leaf lines filtered out using unpaired arcs.</summary>
        public int DoorLeavesRejected { get; set; }

        /// <summary>Isolated square paired-edge stubs flagged as suspected structural columns.</summary>
        public int ColumnStubsFlagged { get; set; }

        /// <summary>Crowded-corridor tag conflicts resolved via global Hungarian assignment.</summary>
        public int GlobalSwapsResolved { get; set; }

        /// <summary>Runs adjusted using the local self-learning memory (learning.json).</summary>
        public int LearnedMemoryHits { get; set; }

        /// <summary>Runs boosted by two-pass in-drawing style calibration.</summary>
        public int StyleCalibrationHits { get; set; }

        /// <summary>Candidate runs (layer with no rule) left out because their tag did not name a system.</summary>
        public int DroppedCandidates { get; set; }

        /// <summary>True in tag-anchored mode: runs were seeded from drawing tags and untagged lines were not drawn.</summary>
        public bool TagAnchored { get; set; }

        /// <summary>Tag-anchored mode: runs drawn over directly from their tags, before propagation along the run.</summary>
        public int AnchoredSeeds { get; set; }

        /// <summary>Layers whose system was detected (name guess or a tag naming a system).</summary>
        public List<PreviewLayerSummary> DetectedLayers { get; set; } = new List<PreviewLayerSummary>();

        public List<string> Notes { get; set; } = new List<string>();

        public bool HasSource
        {
            get { return !string.IsNullOrEmpty(SourceFile); }
        }
    }

    public sealed class PreviewCadFile
    {
        public string Name { get; set; } = "";
        public bool IsLinked { get; set; }
        public string LevelName { get; set; } = "";
        public double ScaleFactor { get; set; } = 1;
        public int CurveCount { get; set; }
        public int LayerCount { get; set; }
        public string ViewName { get; set; } = "";
    }

    /// <summary>Optional overrides exported by the review page and consumed by Build.</summary>
    public sealed class DecisionsFile
    {
        public int SchemaVersion { get; set; } = 1;
        public string GeneratedUtc { get; set; } = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
        public string PreviewId { get; set; } = "";
        public List<DecisionEntry> Decisions { get; set; } = new List<DecisionEntry>();
    }

    public sealed class DecisionEntry
    {
        public string SourceId { get; set; } = "";
        public string State { get; set; } = SegmentStates.Pending;
        public string System { get; set; }
        public double? WidthMm { get; set; }
        public double? HeightMm { get; set; }
        public double? DiameterMm { get; set; }
        public string Level { get; set; }
        public string Note { get; set; }
    }

    public static class DecisionsApplier
    {
        /// <summary>Applies review decisions in place. Unknown source ids are ignored and reported.</summary>
        public static int Apply(PreviewModel preview, DecisionsFile decisions, IList<string> warnings)
        {
            if (preview == null || decisions == null || decisions.Decisions == null)
            {
                return 0;
            }
            Dictionary<string, PreviewSegment> bySource = new Dictionary<string, PreviewSegment>(StringComparer.OrdinalIgnoreCase);
            foreach (PreviewSegment segment in preview.Segments)
            {
                if (!string.IsNullOrEmpty(segment.SourceId) && !bySource.ContainsKey(segment.SourceId))
                {
                    bySource.Add(segment.SourceId, segment);
                }
            }

            int applied = 0;
            foreach (DecisionEntry entry in decisions.Decisions)
            {
                PreviewSegment segment;
                if (entry == null || string.IsNullOrEmpty(entry.SourceId) || !bySource.TryGetValue(entry.SourceId, out segment))
                {
                    if (warnings != null && entry != null && !string.IsNullOrEmpty(entry.SourceId))
                    {
                        warnings.Add("Decision for unknown source id: " + entry.SourceId);
                    }
                    continue;
                }
                segment.State = SegmentStates.Normalize(entry.State);
                bool sizeChanged = false;
                if (entry.WidthMm.HasValue && entry.WidthMm.Value > 0)
                {
                    segment.WidthMm = entry.WidthMm;
                    sizeChanged = true;
                }
                if (entry.HeightMm.HasValue && entry.HeightMm.Value > 0)
                {
                    segment.HeightMm = entry.HeightMm;
                    sizeChanged = true;
                }
                if (entry.DiameterMm.HasValue && entry.DiameterMm.Value > 0)
                {
                    segment.DiameterMm = entry.DiameterMm;
                    sizeChanged = true;
                }
                if (sizeChanged)
                {
                    segment.SizeSource = SizeSources.Review;
                }
                applied++;
            }
            return applied;
        }

        /// <summary>Same decisions applied to the buildable segments, so Build honours the review page.</summary>
        public static int ApplyToSegments(IList<CadSegment> segments, DecisionsFile decisions, IList<string> warnings)
        {
            if (segments == null || decisions == null || decisions.Decisions == null)
            {
                return 0;
            }
            Dictionary<string, CadSegment> bySource = new Dictionary<string, CadSegment>(StringComparer.OrdinalIgnoreCase);
            foreach (CadSegment segment in segments)
            {
                if (!string.IsNullOrEmpty(segment.SourceId) && !bySource.ContainsKey(segment.SourceId))
                {
                    bySource.Add(segment.SourceId, segment);
                }
            }

            int applied = 0;
            foreach (DecisionEntry entry in decisions.Decisions)
            {
                CadSegment segment;
                if (entry == null || string.IsNullOrEmpty(entry.SourceId) || !bySource.TryGetValue(entry.SourceId, out segment))
                {
                    continue;
                }
                segment.State = SegmentStates.Normalize(entry.State);
                if (entry.WidthMm.HasValue && entry.WidthMm.Value > 0)
                {
                    segment.WidthMm = entry.WidthMm;
                    segment.Shape = DuctShape.Rectangular;
                }
                if (entry.HeightMm.HasValue && entry.HeightMm.Value > 0)
                {
                    segment.HeightMm = entry.HeightMm;
                }
                if (entry.DiameterMm.HasValue && entry.DiameterMm.Value > 0)
                {
                    segment.DiameterMm = entry.DiameterMm;
                }
                if (entry.WidthMm.HasValue || entry.HeightMm.HasValue || entry.DiameterMm.HasValue)
                {
                    segment.SizeSource = SizeSources.Review;
                }
                applied++;
            }
            return applied;
        }
    }
}
