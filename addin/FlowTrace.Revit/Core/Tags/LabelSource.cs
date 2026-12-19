using System;
using System.Collections.Generic;
using System.IO;
using FlowTrace.Core.Cad;
using FlowTrace.Core.Config;

namespace FlowTrace.Core.Tags
{
    public sealed class LabelSourceResult
    {
        public string Path { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Note { get; set; } = "";

        public bool Found
        {
            get { return !string.IsNullOrEmpty(Path) && File.Exists(Path); }
        }
    }

    /// <summary>
    /// Finds the file that carries the drawing's size tags. Revit gives us the CAD link path (and
    /// nothing else about its text), so the rules are: configured file, then the linked DWG itself,
    /// then a DXF / labels CSV next to it, then anything obvious in the .rvt folder.
    /// </summary>
    public static class LabelSource
    {
        public static LabelSourceResult Resolve(FlowTrace.Core.Config.FlowTraceConfig config, ScanResult scan)
        {
            LabelSourceResult result = new LabelSourceResult();
            TagsOptions options = (config == null ? null : config.Tags) ?? new TagsOptions();

            string documentFolder = "";
            if (scan != null && !string.IsNullOrWhiteSpace(scan.DocumentPath))
            {
                try
                {
                    documentFolder = Path.GetDirectoryName(scan.DocumentPath) ?? "";
                }
                catch (Exception)
                {
                    documentFolder = "";
                }
            }

            // 1. Explicitly configured file wins.
            if (options != null && !string.IsNullOrWhiteSpace(options.SourceFile))
            {
                string configured = Expand(options.SourceFile.Trim());
                if (!Path.IsPathRooted(configured) && !string.IsNullOrEmpty(documentFolder))
                {
                    configured = Path.Combine(documentFolder, configured);
                }
                if (File.Exists(configured))
                {
                    result.Path = configured;
                    result.Kind = KindFromPath(configured, options.SourceKind);
                    result.Note = "Configured in flowtrace.config.json.";
                    return result;
                }
                result.Note = "Configured tag file not found: " + configured;
            }

            // 2. The linked DWG itself: FlowTrace reads its text directly, no DXF export needed.
            //    A sibling DXF / labels CSV is only used when the DWG file is not on disk.
            if (scan != null && scan.Imports != null)
            {
                foreach (CadImportInfo import in scan.Imports)
                {
                    if (import == null || string.IsNullOrWhiteSpace(import.SourcePath))
                    {
                        continue;
                    }
                    if (import.SourcePath.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)
                        && File.Exists(import.SourcePath))
                    {
                        result.Path = import.SourcePath;
                        result.Kind = "dwg";
                        result.Note = "Read directly from the linked DWG: " + Path.GetFileName(import.SourcePath);
                        return result;
                    }
                }
                foreach (CadImportInfo import in scan.Imports)
                {
                    if (import == null || string.IsNullOrWhiteSpace(import.SourcePath))
                    {
                        continue;
                    }
                    string fromLink = SiblingLabels(import.SourcePath);
                    if (fromLink != null)
                    {
                        result.Path = fromLink;
                        result.Kind = KindFromPath(fromLink, "auto");
                        result.Note = "Found next to the linked CAD: " + Path.GetFileName(import.SourcePath);
                        return result;
                    }
                }
            }

            // 3. Anything obvious in the project folder.
            if (!string.IsNullOrEmpty(documentFolder) && Directory.Exists(documentFolder))
            {
                string[] names = { "flowtrace-labels.csv", "flowtrace-labels.dxf", "labels.csv", "tags.csv" };
                foreach (string name in names)
                {
                    string candidate = Path.Combine(documentFolder, name);
                    if (File.Exists(candidate))
                    {
                        result.Path = candidate;
                        result.Kind = KindFromPath(candidate, "auto");
                        result.Note = "Found in the project folder.";
                        return result;
                    }
                }

                string[] dxfs = Directory.GetFiles(documentFolder, "*.dxf");
                if (dxfs.Length == 1)
                {
                    result.Path = dxfs[0];
                    result.Kind = "dxf";
                    result.Note = "The only DXF in the project folder.";
                    return result;
                }
            }

            if (string.IsNullOrEmpty(result.Note))
            {
                result.Note = "No CAD link to read tags from. Link the DWG in Revit, put a labels CSV next to the .rvt, "
                    + "or set tags.sourceFile in flowtrace.config.json.";
            }
            return result;
        }

        /// <summary>All places worth offering as a starting point in the tags window (the linked DWG first).</summary>
        public static List<string> Candidates(ScanResult scan)
        {
            List<string> paths = new List<string>();
            if (scan == null)
            {
                return paths;
            }

            if (scan.Imports != null)
            {
                foreach (CadImportInfo import in scan.Imports)
                {
                    if (import != null && !string.IsNullOrWhiteSpace(import.SourcePath))
                    {
                        Add(paths, import.SourcePath);
                        Add(paths, Path.ChangeExtension(import.SourcePath, ".dxf"));
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(scan.DocumentPath))
            {
                string folder = Path.GetDirectoryName(scan.DocumentPath) ?? "";
                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                {
                    Add(paths, Path.Combine(folder, "flowtrace-labels.dxf"));
                    Add(paths, Path.Combine(folder, "flowtrace-labels.csv"));
                    Add(paths, Path.Combine(folder, "labels.csv"));
                }
            }
            return paths;
        }

        private static string SiblingLabels(string cadPath)
        {
            try
            {
                string directory = Path.GetDirectoryName(cadPath);
                string name = Path.GetFileNameWithoutExtension(cadPath);
                if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(name))
                {
                    return null;
                }

                string[] probes =
                {
                    Path.Combine(directory, name + ".dwg"),
                    Path.Combine(directory, name + ".dxf"),
                    Path.Combine(directory, name + "-labels.csv"),
                    Path.Combine(directory, name + ".labels.csv"),
                    Path.Combine(directory, name + "-tags.csv"),
                    Path.Combine(directory, name + ".csv")
                };
                foreach (string probe in probes)
                {
                    if (File.Exists(probe))
                    {
                        return probe;
                    }
                }
            }
            catch (Exception)
            {
                return null;
            }
            return null;
        }

        private static void Add(List<string> paths, string path)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path) && !paths.Contains(path))
            {
                paths.Add(path);
            }
        }

        public static string KindFromPath(string path, string configured)
        {
            string kind = string.IsNullOrWhiteSpace(configured) ? "auto" : configured.Trim().ToLowerInvariant();
            if (kind == "dwg" || kind == "dxf" || kind == "csv")
            {
                return kind;
            }
            string extension = Path.GetExtension(path ?? "").ToLowerInvariant();
            if (extension == ".csv" || extension == ".txt")
            {
                return "csv";
            }
            if (extension == ".dxf")
            {
                return "dxf";
            }
            if (extension == ".dwg")
            {
                return "dwg";
            }
            return "unknown";
        }

        private static string Expand(string path)
        {
            try
            {
                return Environment.ExpandEnvironmentVariables(path);
            }
            catch (Exception)
            {
                return path;
            }
        }
    }
}
