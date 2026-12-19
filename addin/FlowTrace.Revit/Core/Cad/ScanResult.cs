using System;
using System.Collections.Generic;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Cad
{
    /// <summary>Raw, read-only snapshot of the CAD overlay. Nothing here touches the model.</summary>
    public sealed class CadCurve
    {
        public string Layer { get; set; }
        public List<TracePoint> Points { get; set; } = new List<TracePoint>();
        public string Kind { get; set; }
        public string ImportName { get; set; }
        public int ImportId { get; set; }

        public bool IsClosed
        {
            get
            {
                if (Points.Count < 3)
                {
                    return false;
                }
                return Points[0].DistanceMm2D(Points[Points.Count - 1]) <= 1.0;
            }
        }

        public int StraightSegmentCount
        {
            get { return Math.Max(1, Points.Count - 1); }
        }
    }

    public sealed class CadImportInfo
    {
        public int ElementId { get; set; }
        public string Name { get; set; }
        public string CategoryName { get; set; }
        public bool IsLinked { get; set; }
        public bool IsPinned { get; set; }
        public string LevelName { get; set; }
        public int LevelId { get; set; }
        public string ViewName { get; set; }
        public double ScaleFactor { get; set; } = 1;

        /// <summary>CAD feet -> project feet. Needed to place size tags read from the source DWG/DXF.</summary>
        public CadTransform Transform { get; set; } = CadTransform.Identity();

        /// <summary>Source file path when the CAD is a linked DWG (imports do not keep one).</summary>
        public string SourcePath { get; set; } = "";
        public int CurveCount { get; set; }
        public int NestedInstanceCount { get; set; }
        public bool GeometryMissing { get; set; }
        public string Note { get; set; }
    }

    public sealed class LayerStat
    {
        public string Name { get; set; }
        public int Curves { get; set; }
        public int StraightSegments { get; set; }
        public string System { get; set; } = TraceSystems.UnknownKey;
        public string MatchedBy { get; set; } = "";
        public double Confidence { get; set; }
        public bool Ignored { get; set; }

        /// <summary>Filled in after tracing: how many buildable runs this layer produced.</summary>
        public int SegmentsProduced { get; set; }
    }

    public sealed class ScanResult
    {
        public string DocumentPath { get; set; }
        public string DocumentTitle { get; set; }
        public string RevitVersion { get; set; }
        public string ViewName { get; set; }
        public string ScannedUtc { get; set; }
        public List<CadImportInfo> Imports { get; set; } = new List<CadImportInfo>();
        public List<CadCurve> Curves { get; set; } = new List<CadCurve>();
        public List<LayerStat> Layers { get; set; } = new List<LayerStat>();
        public List<string> Warnings { get; set; } = new List<string>();

        public int CurveCount
        {
            get { return Curves == null ? 0 : Curves.Count; }
        }

        public bool HasGeometry
        {
            get { return CurveCount > 0; }
        }

        public string SummaryLine
        {
            get
            {
                return string.Format("{0} CAD source(s), {1} curves, {2} layer(s)",
                    Imports == null ? 0 : Imports.Count,
                    CurveCount,
                    Layers == null ? 0 : Layers.Count);
            }
        }
    }
}
