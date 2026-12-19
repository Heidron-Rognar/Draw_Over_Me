using System;
using System.Globalization;
using System.IO;
using Autodesk.Revit.DB;
using FlowTrace.Core.Config;

namespace FlowTrace.Core
{
    /// <summary>
    /// Where FlowTrace writes its artifacts. Next to the .rvt by default so they travel with the project
    /// (and can be committed or handed to an estimator), with a temp fallback for unsaved documents.
    /// </summary>
    public static class Workspace
    {
        public const string DefaultFolderName = "FlowTrace";

        public static string ResolveFolder(Document doc, FlowTraceConfig config)
        {
            if (config != null && config.Output != null && !string.IsNullOrWhiteSpace(config.Output.Folder))
            {
                string configured = config.Output.Folder;
                if (configured.StartsWith("%"))
                {
                    configured = Environment.ExpandEnvironmentVariables(configured);
                }
                return configured;
            }

            if (doc != null && !string.IsNullOrWhiteSpace(doc.PathName))
            {
                string directory = Path.GetDirectoryName(doc.PathName);
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    return Path.Combine(directory, DefaultFolderName);
                }
            }

            string temp = Path.Combine(Path.GetTempPath(), "FlowTrace", SafeName(doc == null ? "unsaved" : doc.Title));
            return temp;
        }

        public static string EnsureFolder(Document doc, FlowTraceConfig config)
        {
            string folder = ResolveFolder(doc, config);
            if (!Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
            }
            return folder;
        }

        public static string Timestamp()
        {
            return DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        }

        public static string PathFor(string folder, string baseName, string extension, bool timestamped)
        {
            string name = timestamped ? baseName + "-" + Timestamp() + extension : baseName + extension;
            return Path.Combine(folder, name);
        }

        public static string ScanPath(string folder)
        {
            return Path.Combine(folder, "scan.json");
        }

        public static string LatestPreviewPath(string folder)
        {
            return Path.Combine(folder, "preview-latest.json");
        }

        public static string DecisionsPath(string folder)
        {
            return Path.Combine(folder, "preview-latest.decisions.json");
        }

        public static string TakeoffPath(string folder)
        {
            return PathFor(folder, "takeoff", ".csv", true);
        }

        public static string SafeName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return "document";
            }
            char[] invalid = Path.GetInvalidFileNameChars();
            char[] chars = raw.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                foreach (char bad in invalid)
                {
                    if (chars[i] == bad)
                    {
                        chars[i] = '-';
                    }
                }
            }
            string cleaned = new string(chars).Trim();
            return cleaned.Length == 0 ? "document" : cleaned;
        }
    }
}
