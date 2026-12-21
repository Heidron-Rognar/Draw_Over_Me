using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.Revit.DB;
using FlowTrace.Core.Cad;
using FlowTrace.Core.Config;
using FlowTrace.Core.Model;
using FlowTrace.Core.Revit;

namespace FlowTrace.Core
{
    /// <summary>Projects a <see cref="TraceOutcome"/> into the JSON contract the review page consumes.</summary>
    public static class PreviewBuilder
    {
        public static PreviewModel Build(
            Document doc,
            ScanResult scan,
            TraceOutcome outcome,
            FlowTraceConfig config,
            string configPath)
        {
            PreviewModel preview = new PreviewModel
            {
                Generator = "FlowTrace " + VersionInfo.Version,
                GeneratedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Document = BuildDocument(doc, scan),
                Settings = new PreviewSettings
                {
                    Mode = config.Geometry.Mode,
                    MinPairWidthMm = config.Tolerances.MinPairWidthMm,
                    MaxPairWidthMm = config.Tolerances.MaxPairWidthMm,
                    SnapToleranceMm = config.Tolerances.SnapToleranceMm,
                    MinSegmentLengthMm = config.Tolerances.MinSegmentLengthMm,
                    LowConfidenceThreshold = config.Tolerances.LowConfidenceThreshold,
                    UnknownSizePolicy = config.Policies.UnknownSizePolicy,
                    ConfigPath = configPath ?? "",
                    ProfileName = config.ProfileName ?? "",
                    SizeTagsEnabled = config.Tags != null && config.Tags.Enabled,
                    TagSource = config.Tags == null ? "" : (config.Tags.SourceFile ?? ""),
                    TagAlignment = config.Tags == null ? "" : (config.Tags.Alignment ?? ""),
                    SystemDetectionEnabled = config.Detection == null || config.Detection.Enabled,
                    GeometryFirst = config.Detection == null || (config.Detection.Enabled && config.Detection.GeometryFirst),
                    TagAnchored = config.Detection != null && config.Detection.Enabled && config.Detection.GeometryFirst && config.Detection.TagAnchored
                }
            };

            preview.Bounds = ComputeBounds(outcome);
            PreviewBounds bounds = preview.Bounds;

            int index = 0;
            Dictionary<TraceSystem, PreviewSystemSummary> systemMap = new Dictionary<TraceSystem, PreviewSystemSummary>();
            foreach (TraceSystem system in TraceSystems.All)
            {
                SystemProfile profile = config.ProfileFor(system);
                PreviewSystemSummary summary = new PreviewSystemSummary
                {
                    Key = TraceSystems.ToKey(system),
                    Name = TraceSystems.DisplayName(system),
                    Color = TraceSystems.Color(system),
                    ElevationMm = profile.ElevationMm.ToString("0", CultureInfo.InvariantCulture),
                    TypeName = profile.TypeName,
                    SystemTypeName = profile.SystemTypeName
                };
                systemMap[system] = summary;
                preview.Systems.Add(summary);
            }

            int flagged = 0;
            int approved = 0;
            double totalLength = 0;
            double totalArea = 0;

            foreach (CadSegment segment in outcome.Segments)
            {
                index++;
                PreviewSegment item = new PreviewSegment
                {
                    Id = "S" + index.ToString("0000", CultureInfo.InvariantCulture),
                    SourceId = segment.SourceId,
                    Layer = segment.Layer,
                    System = TraceSystems.ToKey(segment.System),
                    Level = segment.LevelName ?? "",
                    X1 = Round(segment.Start.XMm - bounds.OriginX),
                    Y1 = Round(segment.Start.YMm - bounds.OriginY),
                    X2 = Round(segment.End.XMm - bounds.OriginX),
                    Y2 = Round(segment.End.YMm - bounds.OriginY),
                    ZMm = Round(segment.ZMm),
                    LengthMm = Round(segment.LengthMm),
                    SizeLabel = segment.SizeLabel,
                    WidthMm = segment.WidthMm.HasValue ? (double?)Round(segment.WidthMm.Value) : null,
                    HeightMm = segment.HeightMm.HasValue ? (double?)Round(segment.HeightMm.Value) : null,
                    DiameterMm = segment.DiameterMm.HasValue ? (double?)Round(segment.DiameterMm.Value) : null,
                    Shape = segment.Shape.ToString().ToLowerInvariant(),
                    SizeText = segment.SizeText ?? "",
                    SizeSource = segment.SizeSource ?? "",
                    Confidence = Math.Round(segment.Confidence, 2),
                    HvacScore = segment.HvacScore,
                    HvacReason = segment.HvacReason ?? "",
                    HvacFeatures = segment.HvacFeatures == null ? new List<string>() : new List<string>(segment.HvacFeatures),
                    NearbyBlocks = segment.NearbyBlocks == null ? new List<string>() : new List<string>(segment.NearbyBlocks),
                    SystemSource = SystemSources.Of(segment),
                    Flags = new List<string>(segment.Flags),
                    State = segment.State,
                    ElementId = segment.ElementIdText,
                    ElementUniqueId = segment.ElementUniqueId
                };
                preview.Segments.Add(item);

                PreviewSystemSummary systemSummary;
                if (systemMap.TryGetValue(segment.System, out systemSummary))
                {
                    systemSummary.Count++;
                    systemSummary.LengthM += segment.LengthMm / 1000.0;
                    systemSummary.SurfaceAreaM2 += segment.DuctSurfaceAreaM2;
                    if (segment.Flags != null && segment.Flags.Count > 0)
                    {
                        systemSummary.Flagged++;
                    }
                }

                totalLength += segment.LengthMm / 1000.0;
                totalArea += segment.DuctSurfaceAreaM2;
                if (segment.Flags != null && segment.Flags.Count > 0)
                {
                    flagged++;
                }
                if (segment.State == SegmentStates.Approved)
                {
                    approved++;
                }
            }

            foreach (TraceExclusion exclusion in outcome.Exclusions)
            {
                preview.Exclusions.Add(new PreviewExclusion
                {
                    SourceId = exclusion.SourceId ?? "",
                    Layer = exclusion.Layer ?? "",
                    System = TraceSystems.ToKey(exclusion.System),
                    Reason = exclusion.Reason ?? "",
                    LengthMm = Round(exclusion.LengthMm),
                    X1 = Round(exclusion.A.XMm - bounds.OriginX),
                    Y1 = Round(exclusion.A.YMm - bounds.OriginY),
                    X2 = Round(exclusion.B.XMm - bounds.OriginX),
                    Y2 = Round(exclusion.B.YMm - bounds.OriginY)
                });
            }

            foreach (PreviewSystemSummary summary in preview.Systems)
            {
                summary.LengthM = Math.Round(summary.LengthM, 2);
                summary.SurfaceAreaM2 = Math.Round(summary.SurfaceAreaM2, 2);
            }

            int unmappedLayers = 0;
            int guessedLayers = 0;
            List<PreviewLayerSummary> detectedLayers = new List<PreviewLayerSummary>();
            foreach (LayerStat layer in outcome.Layers ?? new List<LayerStat>())
            {
                bool mapped = TraceSystems.IsTraceable(TraceSystems.Parse(layer.System));
                if (!mapped && !layer.Ignored)
                {
                    unmappedLayers++;
                }
                bool detected = layer.MatchedBy == SystemDetector.GuessedMatchedBy || layer.MatchedBy == SystemDetector.TagMatchedBy;
                if (detected)
                {
                    guessedLayers++;
                }
                PreviewLayerSummary summary = new PreviewLayerSummary
                {
                    Name = layer.Name,
                    Curves = layer.Curves,
                    Segments = layer.SegmentsProduced,
                    System = layer.System,
                    MatchedBy = layer.MatchedBy,
                    Confidence = Math.Round(layer.Confidence, 2),
                    Ignored = layer.Ignored,
                    Detected = detected
                };
                preview.Layers.Add(summary);
                if (detected)
                {
                    detectedLayers.Add(summary);
                }
            }

            preview.Counts = new PreviewCounts
            {
                Segments = preview.Segments.Count,
                Excluded = preview.Exclusions.Count,
                Flagged = flagged,
                UnmappedLayers = unmappedLayers,
                Layers = preview.Layers.Count,
                TotalLengthM = Math.Round(totalLength, 2),
                DuctSurfaceAreaM2 = Math.Round(totalArea, 2),
                Approved = approved
            };

            if (outcome.Pairing != null && outcome.Pairing.EdgeCount > 0)
            {
                preview.Notes.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} CAD edges -> {1} runs ({2} paired edges, {3} unpaired).",
                    outcome.Pairing.EdgeCount, preview.Segments.Count,
                    outcome.Pairing.PairedEdgeCount, outcome.Pairing.UnpairedEdgeCount));
            }
            if (unmappedLayers > 0)
            {
                preview.Notes.Add(unmappedLayers + " layer(s) are not mapped to a system yet. Map them and re-run the preview.");
            }
            if (guessedLayers > 0)
            {
                preview.Notes.Add(guessedLayers + " layer(s) were detected without a rule (name guess or a size tag naming a system) and are flagged. Check the mapping window; a rule always wins.");
            }
            if (outcome.Tags != null)
            {
                preview.Tags = new PreviewTagInfo
                {
                    SourceFile = outcome.Tags.SourceFile ?? "",
                    Kind = outcome.Tags.Kind ?? "",
                    Units = outcome.Tags.Units ?? "",
                    Alignment = outcome.Tags.Alignment ?? "",
                    LabelsRead = outcome.Tags.LabelsRead,
                    LabelsWithSize = outcome.Tags.LabelsWithSize,
                    Applied = outcome.Tags.Applied,
                    Ambiguous = outcome.Tags.Ambiguous,
                    Unmatched = outcome.Tags.Unmatched,
                    Conflicts = outcome.Tags.Conflicts,
                    MatchRate = Math.Round(outcome.Tags.MatchRate, 3),
                    SystemsFromTag = outcome.Tags.SystemsFromTag,
                    Propagated = outcome.Tags.Propagated,
                    ChwSideAssumedCount = outcome.Tags.ChwSideAssumedCount,
                    UntaggedPairsDropped = outcome.Tags.UntaggedPairsDropped,
                    UntaggedLinesDropped = outcome.Tags.UntaggedLinesDropped,
                    MatchedByLeaderArrow = outcome.Tags.MatchedByLeaderArrow,
                    SemanticsEnriched = outcome.Tags.SemanticsEnriched,
                    ConcentricElbows = outcome.Tags.ConcentricElbows,
                    DuctReducers = outcome.Tags.DuctReducers,
                    HvacBlocksMatched = outcome.Tags.HvacBlocksMatched,
                    DoorLeavesRejected = outcome.Tags.DoorLeavesRejected,
                    ColumnStubsFlagged = outcome.Tags.ColumnStubsFlagged,
                    GlobalSwapsResolved = outcome.Tags.GlobalSwapsResolved,
                    LearnedMemoryHits = outcome.Tags.LearnedMemoryHits,
                    StyleCalibrationHits = outcome.Tags.StyleCalibrationHits,
                    DroppedCandidates = outcome.Tags.DroppedCandidates,
                    TagAnchored = outcome.Tags.TagAnchored,
                    AnchoredSeeds = outcome.Tags.AnchoredSeeds,
                    DetectedLayers = detectedLayers,
                    Notes = new List<string>(outcome.Tags.Notes ?? new List<string>())
                };
                preview.Notes.Add(outcome.Tags.Describe());
                if (outcome.Tags.SystemsFromTag > 0)
                {
                    preview.Notes.Add(outcome.Tags.SystemsFromTag + " run(s) got their system from a size tag that names it; flagged 'system from tag'.");
                }
                if (outcome.Tags.ChwSideAssumedCount > 0)
                {
                    preview.Notes.Add(outcome.Tags.ChwSideAssumedCount + " CHW/CHWP tag(s) did not specify supply or return and defaulted to CHW - Supply (flagged 'chw side defaulted to supply').");
                }
                if (outcome.Tags.DroppedCandidates > 0)
                {
                    preview.Notes.Add(outcome.Tags.DroppedCandidates + " run(s) on a layer with no rule were left out: the tag beside them did not name a system (e.g. '600x400 SAD'). Map the layer to include them.");
                }
            }

            preview.Notes.AddRange(outcome.Notes);

            if (scan != null && scan.Imports != null)
            {
                foreach (CadImportInfo info in scan.Imports)
                {
                    preview.CadFiles.Add(new PreviewCadFile
                    {
                        Name = info.Name,
                        IsLinked = info.IsLinked,
                        LevelName = info.LevelName,
                        ScaleFactor = info.ScaleFactor,
                        CurveCount = info.CurveCount,
                        LayerCount = 0,
                        ViewName = info.ViewName
                    });
                }
            }

            AddLevels(doc, preview);
            return preview;
        }

        private static void AddLevels(Document doc, PreviewModel preview)
        {
            if (doc == null)
            {
                return;
            }
            LevelResolver resolver = new LevelResolver(doc);
            foreach (Level level in resolver.Levels)
            {
                preview.Levels.Add(new PreviewLevel
                {
                    Name = level.Name,
                    ElevationMm = Math.Round(LevelResolver.ElevationMm(level), 1),
                    ElementId = Ids.ToInt(level.Id)
                });
            }
        }

        private static PreviewDocument BuildDocument(Document doc, ScanResult scan)
        {
            PreviewDocument document = new PreviewDocument();
            if (doc != null)
            {
                document.Title = doc.Title ?? "";
                document.Path = doc.PathName ?? "";
                document.Number = doc.ProjectInformation != null ? (doc.ProjectInformation.Number ?? "") : "";
                document.ProjectName = doc.ProjectInformation != null ? (doc.ProjectInformation.Name ?? "") : "";
                document.ViewName = doc.ActiveView != null ? doc.ActiveView.Name : "";
                try
                {
                    document.RevitVersion = doc.Application.VersionNumber;
                }
                catch (Exception)
                {
                    document.RevitVersion = "";
                }
            }
            if (scan != null && string.IsNullOrEmpty(document.ViewName))
            {
                document.ViewName = scan.ViewName ?? "";
            }
            return document;
        }

        private static PreviewBounds ComputeBounds(TraceOutcome outcome)
        {
            double minX = double.MaxValue;
            double minY = double.MaxValue;
            double maxX = double.MinValue;
            double maxY = double.MinValue;

            foreach (CadSegment segment in outcome.Segments)
            {
                Extend(segment.Start, ref minX, ref minY, ref maxX, ref maxY);
                Extend(segment.End, ref minX, ref minY, ref maxX, ref maxY);
            }
            foreach (TraceExclusion exclusion in outcome.Exclusions)
            {
                Extend(exclusion.A, ref minX, ref minY, ref maxX, ref maxY);
                Extend(exclusion.B, ref minX, ref minY, ref maxX, ref maxY);
            }

            if (minX > maxX)
            {
                return new PreviewBounds { MinX = 0, MinY = 0, MaxX = 1000, MaxY = 1000, Width = 1000, Height = 1000 };
            }

            return new PreviewBounds
            {
                MinX = 0,
                MinY = 0,
                MaxX = Round(maxX - minX),
                MaxY = Round(maxY - minY),
                Width = Round(maxX - minX),
                Height = Round(maxY - minY),
                OriginX = Round(minX),
                OriginY = Round(minY)
            };
        }

        private static void Extend(TracePoint point, ref double minX, ref double minY, ref double maxX, ref double maxY)
        {
            double x = point.XMm;
            double y = point.YMm;
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (x > maxX) maxX = x;
            if (y > maxY) maxY = y;
        }

        private static double Round(double value)
        {
            return Math.Round(value, 1);
        }
    }
}
