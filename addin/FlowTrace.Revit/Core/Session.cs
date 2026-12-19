using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.Revit.DB;
using FlowTrace.Core.Cad;
using FlowTrace.Core.Config;
using FlowTrace.Core.Model;
using FlowTrace.Core.Tags;

namespace FlowTrace.Core
{
    /// <summary>
    /// In-memory state for the current document, so Scan -> Mapping -> Preview -> Build does not
    /// re-read the CAD each time. Everything important is also written to disk.
    /// </summary>
    public static class Session
    {
        private static readonly object Sync = new object();
        private static Document _document;
        private static ScanResult _scan;
        private static TraceOutcome _trace;
        private static PreviewModel _preview;
        private static FlowTraceConfig _config;
        private static ConfigLoadResult _configInfo;

        public static ScanResult ScanResult
        {
            get { lock (Sync) { return _scan; } }
            set { lock (Sync) { _scan = value; } }
        }

        public static TraceOutcome Trace
        {
            get { lock (Sync) { return _trace; } }
            set { lock (Sync) { _trace = value; } }
        }

        public static PreviewModel Preview
        {
            get { lock (Sync) { return _preview; } }
            set { lock (Sync) { _preview = value; } }
        }

        public static ConfigLoadResult ConfigInfo
        {
            get { lock (Sync) { return _configInfo; } }
        }

        public static FlowTraceConfig Config(Document doc)
        {
            lock (Sync)
            {
                if (_config != null && _document != null && doc != null && _document.PathName == doc.PathName)
                {
                    return _config;
                }
                _configInfo = ConfigStore.Load(doc == null ? null : doc.PathName);
                _config = _configInfo.Config;
                _document = doc;
                return _config;
            }
        }

        public static void SetConfig(Document doc, FlowTraceConfig config, string sourcePath)
        {
            lock (Sync)
            {
                _config = config;
                _configInfo = new ConfigLoadResult
                {
                    Config = config,
                    SourcePath = sourcePath,
                    LoadedFromDisk = !string.IsNullOrEmpty(sourcePath)
                };
                _document = doc;
            }
        }

        public static string Folder(Document doc)
        {
            FlowTraceConfig config = Config(doc);
            return Workspace.EnsureFolder(doc, config);
        }

        public static void ClearScan()
        {
            lock (Sync)
            {
                _scan = null;
                _trace = null;
                _preview = null;
            }
        }

        public static void Reset()
        {
            lock (Sync)
            {
                _document = null;
                _scan = null;
                _trace = null;
                _preview = null;
                _config = null;
                _configInfo = null;
            }
        }

        /// <summary>Read from the user config without needing an open document (used at startup).</summary>
        public static bool UpdateCheckWanted()
        {
            try
            {
                ConfigLoadResult info = ConfigStore.Load(null);
                return info != null && info.Config != null && info.Config.Update != null && info.Config.Update.CheckOnStartup;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool HasScan(Document doc)
        {
            lock (Sync)
            {
                return _scan != null && _document != null && doc != null && _document.PathName == doc.PathName;
            }
        }
    }

    /// <summary>Thin pipeline used by the ribbon commands. Read-only until Build is called.</summary>
    public static class Pipeline
    {
        public static ScanResult Scan(Document doc, FlowTraceConfig config, bool force)
        {
            if (!force && Session.HasScan(doc) && Session.ScanResult != null)
            {
                return Session.ScanResult;
            }
            ScanResult result = CadScanner.Scan(doc, config);
            Session.ScanResult = result;
            Session.Trace = null;
            Session.Preview = null;
            WriteScan(doc, config, result);
            return result;
        }

        public static PreviewModel Preview(Document doc, FlowTraceConfig config, bool force)
        {
            ScanResult scan = Scan(doc, config, force);
            if (!scan.HasGeometry)
            {
                throw new InvalidOperationException("Nothing to trace: " + string.Join(" ", scan.Warnings));
            }

            // Layers the rules do not cover that a size tag naming a system sits on are traced as
            // candidates, so the tag pass can settle each run's system (see SystemDetector).
            Dictionary<string, LayerHint> hints = TagPipeline.HintLayers(config, scan);
            TraceOutcome trace = TraceEngine.Run(doc, scan, config, hints);

            // Sizes come from the drawing's tags; Revit cannot hand us that text, so the tag file is
            // read separately and joined by position before the preview is built.
            TagMatchSummary tags = TagPipeline.Apply(config, scan, trace);
            if (tags == null)
            {
                // Tags switched off: make sure no candidate layer left behind a run.
                SystemDetector.FinalizeAfterTags(trace, config);
            }
            PreviewModel preview = PreviewBuilder.Build(doc, scan, trace, config, Session.ConfigInfo == null ? null : Session.ConfigInfo.SourcePath);
            Session.Trace = trace;
            Session.Preview = preview;

            DecisionsFile decisions = TryLoadDecisions(doc, config, preview);
            if (decisions != null)
            {
                List<string> warnings = new List<string>();
                int applied = DecisionsApplier.Apply(preview, decisions, warnings);
                DecisionsApplier.ApplyToSegments(trace.Segments, decisions, warnings);
                preview.Notes.Add("Applied " + applied + " review decision(s) from " + Workspace.DecisionsPath(Workspace.ResolveFolder(doc, config)));
                preview.Notes.AddRange(warnings);
            }

            if (tags != null && tags.HasSource)
            {
                TagPipeline.WriteSummary(tags, Workspace.ResolveFolder(doc, config));
            }

            WritePreview(doc, config, preview);
            return preview;
        }

        public static DecisionsFile TryLoadDecisions(Document doc, FlowTraceConfig config, PreviewModel preview)
        {
            try
            {
                string folder = Workspace.ResolveFolder(doc, config);
                string path = Workspace.DecisionsPath(folder);
                if (!File.Exists(path))
                {
                    return null;
                }
                DecisionsFile decisions = Json.Json.ReadFile<DecisionsFile>(path);
                return decisions;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private const int MaxScanCurvesToPersist = 25000;

        public static string WriteScan(Document doc, FlowTraceConfig config, ScanResult scan)
        {
            if (config.Output != null && !config.Output.WriteScanJson)
            {
                return null;
            }
            if (scan.CurveCount > MaxScanCurvesToPersist)
            {
                Log.Info("scan.json skipped: " + scan.CurveCount + " curves is above the " + MaxScanCurvesToPersist + " limit.");
                return null;
            }
            try
            {
                string folder = Workspace.EnsureFolder(doc, config);
                string path = Workspace.ScanPath(folder);
                Json.Json.WriteFile(path, scan);
                return path;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static string WritePreview(Document doc, FlowTraceConfig config, PreviewModel preview)
        {
            if (config.Output == null || !config.Output.WritePreviewJson)
            {
                return null;
            }
            try
            {
                string folder = Workspace.EnsureFolder(doc, config);
                string latest = Workspace.LatestPreviewPath(folder);
                Json.Json.WriteFile(latest, preview);
                string stamped = Workspace.PathFor(folder, "preview", ".json", true);
                Json.Json.WriteFile(stamped, preview);
                return latest;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
