using System;
using System.Collections.Generic;
using System.Globalization;
using FlowTrace.Core.Geometry;

namespace FlowTrace.Core.Model
{
    public enum DuctShape
    {
        Undefined = 0,
        Rectangular = 1,
        Round = 2
    }

    /// <summary>
    /// The two raw CAD edge lines that formed a paired-edge centerline run.
    /// Kept in memory so parallel single-line CHW pipes can be unpaired if distinct pipe tags hit each side.
    /// </summary>
    public sealed class RawEdgePair
    {
        public TracePoint A0 { get; set; }
        public TracePoint A1 { get; set; }
        public string LayerA { get; set; }
        public TracePoint B0 { get; set; }
        public TracePoint B1 { get; set; }
        public string LayerB { get; set; }
    }

    /// <summary>
    /// One straight run of duct / chilled water pipe traced from the CAD overlay.
    /// Straight (not polyline) on purpose: it maps 1:1 onto a Revit duct or pipe element.
    /// </summary>
    public sealed class CadSegment
    {
        public string SourceId { get; set; }
        public string Layer { get; set; }
        public TraceSystem System { get; set; }

        public TracePoint Start { get; set; }
        public TracePoint End { get; set; }

        public double? WidthMm { get; set; }
        public double? HeightMm { get; set; }
        public double? DiameterMm { get; set; }
        public DuctShape Shape { get; set; }
        public string SizeText { get; set; }

        /// <summary>tag | rule | layer | geometry | default | review | none - see SizeSources.</summary>
        public string SizeSource { get; set; } = SizeSources.None;

        /// <summary>0..1. Paired-edge centre lines score lower than genuine centre-line layers.</summary>
        public double Confidence { get; set; }

        /// <summary>paired-edges | centre-line. Used during geometry-first tag matching and propagation.</summary>
        public string Origin { get; set; } = "";

        /// <summary>
        /// DWG linetype enriched by DwgCompanionEngine (e.g. CONTINUOUS, DASHED, HIDDEN, CENTER).
        /// Empty when unavailable (e.g. DXF/CSV tag source).
        /// </summary>
        public string LineTypeName { get; set; } = "";

        /// <summary>
        /// Active DWG ACI color index (1..255) enriched by DwgCompanionEngine. -1 when unavailable/true-color.
        /// </summary>
        public short ColorIndex { get; set; } = -1;

        /// <summary>
        /// True when DwgCompanionEngine or MepTopologyEngine flagged this run as likely architectural
        /// background (hatched wall/column, gray halftone, door-swing leaf, arch block, column stub).
        /// </summary>
        public bool IsArchBackground { get; set; }

        /// <summary>Explainable 0..100 HVAC likelihood score from MepTopologyEngine (-1 = not scored).</summary>
        public int HvacScore { get; set; } = -1;

        /// <summary>Human-readable evidence breakdown for HvacScore (e.g. "+25 duct block | +25 elbow").</summary>
        public string HvacReason { get; set; } = "";

        /// <summary>Active engineering feature keys used to train LearningStore on Approve/Exclude.</summary>
        public List<string> HvacFeatures { get; set; } = new List<string>();

        /// <summary>Nearby CAD INSERT block names (including custom firm blocks) for LearningStore.</summary>
        public List<string> NearbyBlocks { get; set; } = new List<string>();

        /// <summary>
        /// Underlying raw edge pairs when this segment came from paired-edge detection.
        /// Kept only in memory so two parallel single-line CHW pipes can be unpaired if distinct
        /// pipe tags sit on each side.
        /// </summary>
        internal List<RawEdgePair> SourceEdges { get; set; }

        public List<string> Flags { get; set; } = new List<string>();
        public string LevelName { get; set; }
        public double ZMm { get; set; }

        /// <summary>pending | approved | excluded. Set by the review page or the mapping window.</summary>
        public string State { get; set; } = SegmentStates.Pending;

        public string ElementUniqueId { get; set; }
        public string ElementIdText { get; set; }

        public double LengthMm
        {
            get { return GeometryMath.LengthMm2D(Start, End); }
        }

        public bool IsRound
        {
            get { return Shape == DuctShape.Round; }
        }

        public bool HasSize
        {
            get
            {
                if (System.IsPipe())
                {
                    return DiameterMm.HasValue && DiameterMm.Value > 0;
                }
                if (IsRound)
                {
                    return DiameterMm.HasValue && DiameterMm.Value > 0;
                }
                return WidthMm.HasValue && WidthMm.Value > 0 && HeightMm.HasValue && HeightMm.Value > 0;
            }
        }

        public string SizeLabel
        {
            get
            {
                if (System.IsPipe())
                {
                    return DiameterMm.HasValue ? "DN" + FormatMm(DiameterMm.Value) : "unknown dia";
                }
                if (IsRound)
                {
                    return DiameterMm.HasValue ? "Ø" + FormatMm(DiameterMm.Value) : "unknown Ø";
                }
                if (WidthMm.HasValue && HeightMm.HasValue)
                {
                    return FormatMm(WidthMm.Value) + "x" + FormatMm(HeightMm.Value);
                }
                return "unknown size";
            }
        }

        /// <summary>Duct surface area in m² for this run (perimeter x length). Zero for pipes.</summary>
        public double DuctSurfaceAreaM2
        {
            get
            {
                if (!System.IsDuct() || !HasSize)
                {
                    return 0;
                }
                double perimeterMm = IsRound
                    ? Math.PI * DiameterMm.Value
                    : 2.0 * (WidthMm.Value + HeightMm.Value);
                return perimeterMm / 1000.0 * (LengthMm / 1000.0);
            }
        }

        public string MidpointKey
        {
            get
            {
                TracePoint mid = GeometryMath.Midpoint(Start, End);
                return FormatMm(mid.XMm) + "|" + FormatMm(mid.YMm);
            }
        }

        public static string FormatMm(double mm)
        {
            return Math.Round(mm, 0).ToString("0", CultureInfo.InvariantCulture);
        }

        public CadSegment Clone()
        {
            return new CadSegment
            {
                SourceId = SourceId,
                Layer = Layer,
                System = System,
                Start = Start,
                End = End,
                WidthMm = WidthMm,
                HeightMm = HeightMm,
                DiameterMm = DiameterMm,
                Shape = Shape,
                SizeText = SizeText,
                SizeSource = SizeSource,
                Confidence = Confidence,
                Origin = Origin,
                LineTypeName = LineTypeName,
                ColorIndex = ColorIndex,
                IsArchBackground = IsArchBackground,
                HvacScore = HvacScore,
                HvacReason = HvacReason,
                HvacFeatures = HvacFeatures == null ? new List<string>() : new List<string>(HvacFeatures),
                NearbyBlocks = NearbyBlocks == null ? new List<string>() : new List<string>(NearbyBlocks),
                SourceEdges = SourceEdges == null ? null : new List<RawEdgePair>(SourceEdges),
                Flags = new List<string>(Flags),
                LevelName = LevelName,
                ZMm = ZMm,
                State = State,
                ElementUniqueId = ElementUniqueId,
                ElementIdText = ElementIdText
            };
        }

        public void AddFlag(string flag)
        {
            if (string.IsNullOrWhiteSpace(flag))
            {
                return;
            }
            if (Flags == null)
            {
                Flags = new List<string>();
            }
            if (!Flags.Contains(flag))
            {
                Flags.Add(flag);
            }
        }

        public bool HasFlag(string flag)
        {
            return Flags != null && Flags.Contains(flag);
        }
    }

    public static class SegmentStates
    {
        public const string Pending = "pending";
        public const string Approved = "approved";
        public const string Excluded = "excluded";

        public static string Normalize(string state)
        {
            if (string.IsNullOrWhiteSpace(state))
            {
                return Pending;
            }
            string s = state.Trim().ToLowerInvariant();
            if (s == Approved || s == "ok" || s == "accept")
            {
                return Approved;
            }
            if (s == Excluded || s == "skip" || s == "rejected")
            {
                return Excluded;
            }
            return Pending;
        }
    }

    public static class SegmentFlags
    {
        public const string NoMatingEdge = "no mating edge";
        public const string SizeUnknown = "size unknown";
        public const string LayerUnmapped = "layer unmapped";
        public const string SystemGuessed = "system guessed";
        public const string SystemFromTag = "system from tag";
        public const string SystemHinted = "system candidate";
        public const string LowConfidence = "low confidence";
        public const string CadScaled = "cad instance scaled";
        public const string NearDuplicate = "near duplicate";
        public const string ShortRun = "short run";
        public const string CrossingUntouched = "crossing not joined";
        public const string SizeConflict = "size conflict";
        public const string SizeFromAspect = "height from aspect ratio";
        public const string SizeFromTag = "size from tag";
        public const string SizeByLeader = "size tag by leader";
        public const string SizeByLeaderArrow = "matched by leader arrow";
        public const string SizeAtJoint = "size tag at joint";
        public const string TagPropagated = "propagated from tagged run";
        public const string ChwSideAssumed = "chw side defaulted to supply";
        public const string SystemDefaultedSupply = "system defaulted to supply";
        public const string TypeMissing = "revit type missing";
        public const string SizeNotSettable = "size not settable";
        public const string AlreadyInModel = "already in model";
        public const string CreateFailed = "creation failed";
    }
}
