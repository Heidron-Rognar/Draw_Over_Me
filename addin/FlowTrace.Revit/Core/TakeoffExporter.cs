using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Autodesk.Revit.DB;
using FlowTrace.Core.Config;
using FlowTrace.Core.Model;

namespace FlowTrace.Core
{
    public sealed class TakeoffRow
    {
        public string Level { get; set; }
        public string System { get; set; }
        public string Size { get; set; }
        public string Shape { get; set; }
        public int Count { get; set; }
        public double LengthM { get; set; }
        public double SurfaceAreaM2 { get; set; }
        public int Flagged { get; set; }
        public int Built { get; set; }
    }

    public sealed class TakeoffExport
    {
        public string CsvPath { get; set; }
        public string ExclusionsPath { get; set; }
        public List<TakeoffRow> Rows { get; set; } = new List<TakeoffRow>();
        public int ExclusionCount { get; set; }
        public double TotalLengthM { get; set; }
        public double TotalSurfaceAreaM2 { get; set; }
    }

    /// <summary>
    /// Writes the estimator facing take-off: quantities by level, system and size, plus a separate
    /// exclusion list so nothing disappears silently. Rates, waste and fittings stay out of scope.
    /// </summary>
    public static class TakeoffExporter
    {
        public static TakeoffExport Write(
            Document doc,
            IList<CadSegment> segments,
            IList<TraceExclusion> exclusions,
            FlowTraceConfig config,
            string folder)
        {
            TakeoffExport export = new TakeoffExport();
            if (string.IsNullOrWhiteSpace(folder))
            {
                return export;
            }
            if (!Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
            }

            Dictionary<string, TakeoffRow> rows = new Dictionary<string, TakeoffRow>(StringComparer.OrdinalIgnoreCase);
            foreach (CadSegment segment in segments)
            {
                if (segment == null)
                {
                    continue;
                }
                string level = segment.LevelName ?? "";
                string system = TraceSystems.DisplayName(segment.System);
                string size = segment.SizeLabel;
                string shape = segment.System.IsPipe() ? "pipe" : (segment.IsRound ? "round" : "rectangular");
                string key = level + "|" + system + "|" + size + "|" + shape;

                TakeoffRow row;
                if (!rows.TryGetValue(key, out row))
                {
                    row = new TakeoffRow { Level = level, System = system, Size = size, Shape = shape };
                    rows.Add(key, row);
                }
                row.Count++;
                row.LengthM += segment.LengthMm / 1000.0;
                row.SurfaceAreaM2 += segment.DuctSurfaceAreaM2;
                if (segment.Flags != null && segment.Flags.Count > 0)
                {
                    row.Flagged++;
                }
                if (!string.IsNullOrEmpty(segment.ElementUniqueId))
                {
                    row.Built++;
                }
            }

            List<TakeoffRow> ordered = new List<TakeoffRow>(rows.Values);
            ordered.Sort(delegate(TakeoffRow a, TakeoffRow b)
            {
                int byLevel = string.Compare(a.Level, b.Level, StringComparison.OrdinalIgnoreCase);
                if (byLevel != 0) return byLevel;
                int bySystem = string.Compare(a.System, b.System, StringComparison.OrdinalIgnoreCase);
                if (bySystem != 0) return bySystem;
                return string.Compare(a.Size, b.Size, StringComparison.OrdinalIgnoreCase);
            });

            string timestamp = Workspace.Timestamp();
            string csvPath = Path.Combine(folder, "takeoff-" + timestamp + ".csv");

            StringBuilder builder = new StringBuilder();
            builder.AppendLine("FlowTrace take-off");
            AppendRow(builder, "Document", doc == null ? "" : doc.Title);
            AppendRow(builder, "Project number", doc == null || doc.ProjectInformation == null ? "" : doc.ProjectInformation.Number);
            AppendRow(builder, "Generated (UTC)", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
            AppendRow(builder, "FlowTrace version", VersionInfo.Version);
            AppendRow(builder, "Units", "length m, area m2, sizes mm");
            builder.AppendLine();
            AppendRow(builder, "Level", "System", "Size", "Shape", "Count", "Length (m)", "Duct area (m2)", "Built", "Flagged");

            double totalLength = 0;
            double totalArea = 0;
            foreach (TakeoffRow row in ordered)
            {
                AppendRow(builder,
                    row.Level,
                    row.System,
                    row.Size,
                    row.Shape,
                    row.Count.ToString(CultureInfo.InvariantCulture),
                    row.LengthM.ToString("0.00", CultureInfo.InvariantCulture),
                    row.SurfaceAreaM2.ToString("0.00", CultureInfo.InvariantCulture),
                    row.Built.ToString(CultureInfo.InvariantCulture),
                    row.Flagged.ToString(CultureInfo.InvariantCulture));
                totalLength += row.LengthM;
                totalArea += row.SurfaceAreaM2;
            }

            builder.AppendLine();
            AppendRow(builder, "TOTAL", "", "", "", ordered.Count.ToString(CultureInfo.InvariantCulture),
                totalLength.ToString("0.00", CultureInfo.InvariantCulture),
                totalArea.ToString("0.00", CultureInfo.InvariantCulture));
            builder.AppendLine();
            builder.AppendLine("Notes:");
            builder.AppendLine(" - Fittings, hangers, equipment and insulation are excluded - only straight runs are traced.");
            builder.AppendLine(" - Runs flagged in the review page are included in these totals; check the exclusions file.");
            builder.AppendLine(" - Confirm quantities against a manual take-off before pricing.");

            File.WriteAllText(csvPath, builder.ToString(), new UTF8Encoding(true));

            export.CsvPath = csvPath;
            export.Rows = ordered;
            export.TotalLengthM = totalLength;
            export.TotalSurfaceAreaM2 = totalArea;
            export.ExclusionCount = exclusions == null ? 0 : exclusions.Count;

            if (exclusions != null && exclusions.Count > 0)
            {
                string exclusionPath = Path.Combine(folder, "exclusions-" + timestamp + ".csv");
                StringBuilder exclusionBuilder = new StringBuilder();
                AppendRow(exclusionBuilder, "Layer", "System", "Reason", "Length (m)", "SourceId");
                foreach (TraceExclusion exclusion in exclusions)
                {
                    AppendRow(exclusionBuilder,
                        exclusion.Layer,
                        TraceSystems.DisplayName(exclusion.System),
                        exclusion.Reason,
                        (exclusion.LengthMm / 1000.0).ToString("0.00", CultureInfo.InvariantCulture),
                        exclusion.SourceId ?? "");
                }
                File.WriteAllText(exclusionPath, exclusionBuilder.ToString(), new UTF8Encoding(true));
                export.ExclusionsPath = exclusionPath;
            }

            return export;
        }

        private static void AppendRow(StringBuilder builder, params string[] cells)
        {
            for (int i = 0; i < cells.Length; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }
                builder.Append(Escape(cells[i]));
            }
            builder.AppendLine();
        }

        private static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "";
            }
            bool needsQuotes = value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0;
            if (!needsQuotes)
            {
                return value;
            }
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
    }
}
