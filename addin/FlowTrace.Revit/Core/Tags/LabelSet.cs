using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using FlowTrace.Core.Config;

namespace FlowTrace.Core.Tags
{
    /// <summary>A pointer target (arrowhead tip) in drawing millimetres belonging to a CAD label.</summary>
    public sealed class LabelPoint
    {
        public double XMm { get; set; }
        public double YMm { get; set; }
        /// <summary>mleader | leader | polyline-leader</summary>
        public string Source { get; set; } = "mleader";
    }

    /// <summary>A leader polyline (classic LEADER or loose short LINE/LWPOLYLINE chain) in drawing millimetres.</summary>
    public sealed class CadLeaderPath
    {
        /// <summary>LEADER | LINE | LWPOLYLINE | POLYLINE</summary>
        public string Kind { get; set; } = "LEADER";
        public string Layer { get; set; } = "";
        public List<LabelPoint> Vertices { get; set; } = new List<LabelPoint>();
    }

    /// <summary>DWG line semantics lost when Revit reads an ImportInstance (linetype, color, lineweight).</summary>
    public sealed class CadLineMeta
    {
        public double X1Mm { get; set; }
        public double Y1Mm { get; set; }
        public double X2Mm { get; set; }
        public double Y2Mm { get; set; }
        public string Layer { get; set; } = "";
        public string LineType { get; set; } = "";
        public short ColorIndex { get; set; } = -1;
        public int LineWeight { get; set; } = -1;
    }

    /// <summary>Compact bounding box of a DWG HATCH entity (used to spot solid/concrete filled walls and columns).</summary>
    public sealed class CadHatchBox
    {
        public double MinXMm { get; set; }
        public double MinYMm { get; set; }
        public double MaxXMm { get; set; }
        public double MaxYMm { get; set; }
        public string Layer { get; set; } = "";
        public string PatternName { get; set; } = "";
        public bool IsSolid { get; set; }
    }

    /// <summary>A CAD ARC entity in drawing millimetres (used to detect concentric duct elbows and door swings).</summary>
    public sealed class CadArcMeta
    {
        public double CenterXMm { get; set; }
        public double CenterYMm { get; set; }
        public double RadiusMm { get; set; }
        public double StartAngleDeg { get; set; }
        public double EndAngleDeg { get; set; }
        public string Layer { get; set; } = "";
    }

    /// <summary>A classified CAD INSERT block reference (duct fittings/diffusers, pipe valves/pumps, or arch blocks).</summary>
    public sealed class CadBlockRef
    {
        public string Name { get; set; } = "";
        public double XMm { get; set; }
        public double YMm { get; set; }
        public string Layer { get; set; } = "";
        /// <summary>duct-fitting | pipe-fitting | arch-block</summary>
        public string Kind { get; set; } = "";
    }

    /// <summary>One piece of CAD annotation text with its position in millimetres (source drawing units normalised).</summary>
    public sealed class LabelItem
    {
        public double XMm { get; set; }
        public double YMm { get; set; }
        public string Text { get; set; } = "";
        public double HeightMm { get; set; }
        public double RotationDeg { get; set; }

        /// <summary>TEXT | MTEXT | ATTRIB | ATTDEF | MLEADER | COMBINED</summary>
        public string Entity { get; set; } = "TEXT";
        public string BlockName { get; set; } = "";

        /// <summary>
        /// Arrowhead tip locations attached to this label (from MLEADER roots, classic LEADERs, or
        /// verified loose polyline leaders). When present, tag matching pins to these tips instead
        /// of guessing from text-box proximity.
        /// </summary>
        public List<LabelPoint> AnchorPoints { get; set; } = new List<LabelPoint>();

        public bool HasAnchor
        {
            get { return AnchorPoints != null && AnchorPoints.Count > 0; }
        }

        public bool HasText
        {
            get { return !string.IsNullOrWhiteSpace(Text); }
        }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} @ ({1:0},{2:0})", Text, XMm, YMm);
        }
    }

    public sealed class LabelSet
    {
        public string SourceFile { get; set; } = "";
        public string Kind { get; set; } = "";       // dwg | dxf | csv
        public string Units { get; set; } = "mm";    // units the coordinates were converted from
        public double UnitToMmFactor { get; set; } = 1;
        public List<LabelItem> Items { get; set; } = new List<LabelItem>();
        public List<CadLeaderPath> LeaderPaths { get; set; } = new List<CadLeaderPath>();
        public List<CadLineMeta> LineSemantics { get; set; } = new List<CadLineMeta>();
        public List<CadHatchBox> HatchBoxes { get; set; } = new List<CadHatchBox>();
        public List<CadArcMeta> Arcs { get; set; } = new List<CadArcMeta>();
        public List<CadBlockRef> BlockRefs { get; set; } = new List<CadBlockRef>();
        public int MultiLeaderArrowCount { get; set; }
        public int LeaderPathCount { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();

        public int Count
        {
            get { return Items == null ? 0 : Items.Count; }
        }
    }

    /// <summary>Drawing units -> millimetres. Kept explicit so a wrong guess is visible in the report.</summary>
    public static class LabelUnits
    {
        public const string Auto = "auto";

        public static string Normalize(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return Auto;
            }
            string s = value.Trim().ToLowerInvariant();
            switch (s)
            {
                case "mm":
                case "millimetre":
                case "millimeter":
                    return "mm";
                case "cm":
                case "centimetre":
                case "centimeter":
                    return "cm";
                case "m":
                case "metre":
                case "meter":
                    return "m";
                case "in":
                case "inch":
                case "inches":
                    return "inch";
                case "ft":
                case "feet":
                case "foot":
                    return "ft";
                default:
                    return Auto;
            }
        }

        public static double ToMillimetres(string units)
        {
            switch (Normalize(units))
            {
                case "cm": return 10.0;
                case "m": return 1000.0;
                case "inch": return 25.4;
                case "ft": return 304.8;
                default: return 1.0;
            }
        }

        /// <summary>Drawing $INSUNITS (DXF group 70 / DWG header). 0 = unitless, which we report as unknown.</summary>
        public static string FromInsUnits(int code)
        {
            switch (code)
            {
                case 1: return "inch";
                case 2: return "ft";
                case 4: return "mm";
                case 5: return "cm";
                case 6: return "m";
                case 10: return "ft";
                default: return Auto;
            }
        }

        public static int ToInsUnits(string units)
        {
            switch (Normalize(units))
            {
                case "inch": return 1;
                case "ft": return 2;
                case "mm": return 4;
                case "cm": return 5;
                case "m": return 6;
                default: return 0;
            }
        }
    }

    /// <summary>
    /// Reads tags from the drawing file itself: DWG (native binary reader), DXF or a CSV of labels.
    /// The DWG linked into Revit is the normal source; DXF and CSV remain available as exports.
    /// </summary>
    public static class LabelReader
    {
        public static LabelSet Read(string path, TagsOptions options)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                LabelSet missing = new LabelSet { SourceFile = path ?? "" };
                missing.Warnings.Add("Label file not found: " + path);
                return missing;
            }

            string extension = Path.GetExtension(path).ToLowerInvariant();
            string kind = options == null ? "auto" : (options.SourceKind ?? "auto").Trim().ToLowerInvariant();
            string units = options == null ? LabelUnits.Auto : LabelUnits.Normalize(options.LabelUnits);

            LabelSet result;
            if (kind == "csv" || (kind == "auto" && (extension == ".csv" || extension == ".txt")))
            {
                result = CsvLabelReader.Read(path, units);
            }
            else if (kind == "dxf" || (kind == "auto" && (extension == ".dxf" || extension == ".dxb")))
            {
                result = DxfLabelReader.Read(path, units);
            }
            else if (kind == "dwg" || (kind == "auto" && extension == ".dwg"))
            {
                result = DwgLabelReader.Read(path, units);
            }
            else
            {
                result = new LabelSet { SourceFile = path, Kind = "unknown" };
                result.Warnings.Add("Unsupported label file type: " + extension);
            }

            if (result.Items.Count > 0)
            {
                result.Items = Dedupe(result.Items);
            }
            return result;
        }

        /// <summary>A tag block can contribute both its ATTDEF and its ATTRIB: keep one copy of identical text.</summary>
        private static List<LabelItem> Dedupe(List<LabelItem> items)
        {
            List<LabelItem> unique = new List<LabelItem>(items.Count);
            Dictionary<string, List<LabelItem>> byText = new Dictionary<string, List<LabelItem>>(StringComparer.OrdinalIgnoreCase);
            foreach (LabelItem item in items)
            {
                List<LabelItem> sameText;
                if (!byText.TryGetValue(item.Text, out sameText))
                {
                    sameText = new List<LabelItem>();
                    byText.Add(item.Text, sameText);
                }

                bool duplicate = false;
                foreach (LabelItem other in sameText)
                {
                    double dx = other.XMm - item.XMm;
                    double dy = other.YMm - item.YMm;
                    if (Math.Sqrt(dx * dx + dy * dy) < 60.0)
                    {
                        duplicate = true;
                        // Prefer the ATTRIB (the value actually shown on the drawing).
                        if (item.Entity == "ATTRIB" && other.Entity != "ATTRIB")
                        {
                            sameText.Remove(other);
                            unique.Remove(other);
                            break;
                        }
                    }
                }
                if (duplicate)
                {
                    continue;
                }
                sameText.Add(item);
                unique.Add(item);
            }
            return unique;
        }
    }
}
