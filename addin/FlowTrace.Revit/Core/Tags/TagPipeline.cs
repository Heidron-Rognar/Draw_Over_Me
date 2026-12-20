using System;
using System.Collections.Generic;
using System.IO;
using FlowTrace.Core.Cad;
using FlowTrace.Core.Config;
using FlowTrace.Core.Model;
using FlowTrace.Core.Tags;

namespace FlowTrace.Core
{
    /// <summary>
    /// The "sizes from tags" stage. Runs after tracing and before the preview is built:
    /// find the label file, read the text, place it on the traced runs, record where every size came from.
    /// </summary>
    public static class TagPipeline
    {
        public const string SummaryFileName = "tags.json";

        /// <summary>
        /// Layers the rules do not cover that have a size tag naming a system lying next to their
        /// curves. Empty when tags or detection are off, or when there is nothing to read.
        /// Only a hint: the trace uses it to include the layer, the tag pass decides each run.
        /// </summary>
        public static Dictionary<string, LayerHint> HintLayers(FlowTraceConfig config, ScanResult scan)
        {
            Dictionary<string, LayerHint> empty = new Dictionary<string, LayerHint>(StringComparer.OrdinalIgnoreCase);
            if (config == null || config.Tags == null || !config.Tags.Enabled
                || config.Detection == null || !config.Detection.Enabled
                || scan == null || scan.Curves == null || scan.Curves.Count == 0)
            {
                return empty;
            }

            try
            {
                LabelSourceResult source = LabelSource.Resolve(config, scan);
                if (!source.Found)
                {
                    return empty;
                }
                LabelSet labels = LabelReader.Read(source.Path, config.Tags);
                if (labels == null || labels.Items == null || labels.Items.Count == 0)
                {
                    return empty;
                }
                CadImportInfo import = PickImport(scan, source.Path);
                return SystemDetector.HintLayers(scan, labels, import, config, new LayerMatcher(config));
            }
            catch (Exception)
            {
                return empty;
            }
        }

        /// <summary>
        /// Resolves and reads the label file (linked DWG, imported DWG matched by name, DXF or CSV)
        /// without modifying any segments. Shared by geometry-first and layer-first pipelines.
        /// </summary>
        public static LabelSet ReadLabels(FlowTraceConfig config, ScanResult scan, out LabelSourceResult source, out CadImportInfo import, out string error)
        {
            source = LabelSource.Resolve(config, scan);
            import = null;
            error = null;
            if (!source.Found)
            {
                return null;
            }
            try
            {
                LabelSet labels = LabelReader.Read(source.Path, config.Tags);
                import = PickImport(scan, source.Path);
                return labels;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        public static TagMatchSummary Apply(FlowTraceConfig config, ScanResult scan, TraceOutcome outcome)
        {
            if (outcome == null)
            {
                return null;
            }
            if (config == null || config.Tags == null || !config.Tags.Enabled)
            {
                return null;
            }

            TagMatchSummary summary = new TagMatchSummary();
            LabelSourceResult source;
            CadImportInfo import;
            string error;
            LabelSet labels = ReadLabels(config, scan, out source, out import, out error);
            if (!source.Found)
            {
                summary.SourceFile = "";
                summary.Notes.Add(source.Note);
                outcome.Tags = summary;
                SystemDetector.FinalizeAfterTags(outcome, config);
                return summary;
            }

            summary.SourceFile = source.Path;
            summary.Kind = source.Kind;
            if (!string.IsNullOrEmpty(source.Note))
            {
                summary.Notes.Add(source.Note);
            }

            if (error != null || labels == null)
            {
                summary.Notes.Add("Reading the tag file failed: " + (error ?? "empty result"));
                outcome.Tags = summary;
                SystemDetector.FinalizeAfterTags(outcome, config);
                return summary;
            }

            summary.Units = labels.Units;
            if (import != null && string.IsNullOrEmpty(import.SourcePath))
            {
                summary.Notes.Add("The CAD is imported (not linked), so the drawing's own placement is unknown; "
                    + "tag positions are placed as-is.");
            }

            TagMatchSummary matched = TagMatcher.Apply(outcome.Segments, labels, import, config);
            matched.SourceFile = source.Path;
            matched.Kind = source.Kind;
            if (string.IsNullOrEmpty(matched.Units))
            {
                matched.Units = labels.Units;
            }
            matched.Notes.InsertRange(0, summary.Notes);

            outcome.Tags = matched;

            // Tags may have settled the system of a guessed or candidate layer: drop candidates no
            // tag resolved, move the resolved runs to their system's elevation, refresh the layers.
            SystemDetector.FinalizeAfterTags(outcome, config);

            if (outcome.Notes != null)
            {
                outcome.Notes.Add(matched.Describe());
                foreach (string note in matched.Notes)
                {
                    if (note.StartsWith("Skipped tag", StringComparison.OrdinalIgnoreCase)
                        || note.StartsWith("Tag '", StringComparison.OrdinalIgnoreCase))
                    {
                        outcome.Notes.Add(note);
                    }
                }
            }
            return matched;
        }

        /// <summary>Which CAD import the labels belong to: name match first, then the only import, then the first.</summary>
        public static CadImportInfo PickImport(ScanResult scan, string labelPath)
        {
            if (scan == null || scan.Imports == null || scan.Imports.Count == 0)
            {
                return null;
            }
            if (scan.Imports.Count == 1)
            {
                return scan.Imports[0];
            }

            string stem = SafeStem(labelPath);
            if (!string.IsNullOrEmpty(stem))
            {
                foreach (CadImportInfo import in scan.Imports)
                {
                    if (import == null || string.IsNullOrEmpty(import.SourcePath))
                    {
                        continue;
                    }
                    string importStem = SafeStem(import.SourcePath);
                    if (!string.IsNullOrEmpty(importStem)
                        && (importStem.Equals(stem, StringComparison.OrdinalIgnoreCase)
                            || importStem.StartsWith(stem, StringComparison.OrdinalIgnoreCase)
                            || stem.StartsWith(importStem, StringComparison.OrdinalIgnoreCase)))
                    {
                        return import;
                    }
                }
            }
            return scan.Imports[0];
        }

        /// <summary>Writes the tag summary next to the preview so a reviewer can see what was read.</summary>
        public static string WriteSummary(TagMatchSummary summary, string folder)
        {
            if (summary == null || string.IsNullOrEmpty(folder))
            {
                return null;
            }
            try
            {
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, SummaryFileName);
                File.WriteAllText(path, Json.Json.Write(summary));
                return path;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string SafeStem(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return "";
            }
            try
            {
                return Path.GetFileNameWithoutExtension(path).Trim();
            }
            catch (Exception)
            {
                return "";
            }
        }
    }
}
