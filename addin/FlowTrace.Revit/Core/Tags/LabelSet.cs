using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using FlowTrace.Core.Config;

namespace FlowTrace.Core.Tags
{
    /// <summary>One piece of CAD annotation text with its position in millimetres (source drawing units normalised).</summary>
    public sealed class LabelItem
    {
        public double XMm { get; set; }
        public double YMm { get; set; }
        public string Text { get; set; } = "";
        public double HeightMm { get; set; }
        public double RotationDeg { get; set; }

        /// <summary>TEXT | MTEXT | ATTRIB | ATTDEF</summary>
        public string Entity { get; set; } = "TEXT";
        public string BlockName { get; set; } = "";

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
        public string Kind { get; set; } = "";       // dxf | csv
        public string Units { get; set; } = "mm";    // units the coordinates were converted from
        public double UnitToMmFactor { get; set; } = 1;
        public List<LabelItem> Items { get; set; } = new List<LabelItem>();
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

        /// <summary>DXF header $INSUNITS (group 70). 0 = unitless, which we report as unknown.</summary>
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

    /// <summary>Reads tags from a DXF or a CSV of labels. DWG itself is not a text format - see the docs.</summary>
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
            else if (extension == ".dwg")
            {
                result = new LabelSet { SourceFile = path, Kind = "dwg" };
                result.Warnings.Add(
                    "DWG is a binary format and its text is not exposed by the Revit API. Save the drawing as DXF " +
                    "next to the DWG (SAVEAS > DXF), or run DATAEXTRACTION in AutoCAD to a CSV of Text/X/Y.");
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
