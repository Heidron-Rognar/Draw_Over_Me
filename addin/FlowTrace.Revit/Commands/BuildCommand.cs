using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using FlowTrace.Core;
using FlowTrace.Core.Config;
using FlowTrace.Core.Model;
using FlowTrace.Core.Revit;
using FlowTrace.Ui;

namespace FlowTrace.Commands
{
    /// <summary>
    /// Step 4: write native ducts and pipes. Grouped transactions, per-element error log,
    /// duplicate-safe re-runs, then reconcile and export the take-off.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public sealed class BuildCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            if (uidoc == null)
            {
                Dialogs.Info("FlowTrace", "Open a project first.");
                return Result.Cancelled;
            }
            Document doc = uidoc.Document;
            try
            {
                FlowTraceConfig config = Session.Config(doc);
                PreviewModel preview = Session.Preview;
                if (preview == null)
                {
                    preview = Pipeline.Preview(doc, config, true);
                }
                return RunBuild(doc, config, preview);
            }
            catch (Exception ex)
            {
                Log.Error("Build failed", ex);
                message = ex.Message;
                Dialogs.Error("FlowTrace - build", ex.Message);
                return Result.Failed;
            }
        }

        public static Result RunBuild(Document doc, FlowTraceConfig config, PreviewModel preview)
        {
            TraceOutcome trace = Session.Trace;
            if (trace == null || preview == null)
            {
                Dialogs.Info("FlowTrace - build", "Run a preview first so there is something to build.");
                return Result.Cancelled;
            }

            TypeCatalog catalog = new TypeCatalog(doc);
            if (catalog.DuctTypeCount == 0 && catalog.PipeTypeCount == 0)
            {
                Dialogs.Info("FlowTrace - build",
                    "This project has no duct or pipe types, so nothing can be created.\r\n\r\n" +
                    "Start from the Mechanical or Plumbing template, or load the families the project needs.");
                return Result.Cancelled;
            }

            int candidates = CountBuildable(trace.Segments, config);
            if (candidates == 0)
            {
                Dialogs.Info("FlowTrace - build",
                    "No runs are ready to build.\r\n\r\n" +
                    "Either every run is already in the model, or the remaining ones are excluded, below the confidence " +
                    "threshold, or missing a size. Check the preview and the mapping.");
                return Result.Cancelled;
            }

            bool approvedOnly = string.Equals(config.Policies.BuildSelection, "approved-only", StringComparison.OrdinalIgnoreCase);
            string question = string.Format(CultureInfo.InvariantCulture,
                "{0} run(s) will be created in '{1}'.{2}\r\n\r\n" +
                "Level: {3}\r\n" +
                "Nothing else in the document is touched. A failed batch is rolled back automatically.",
                candidates,
                doc.Title,
                approvedOnly ? " (approved only)" : "",
                trace.LevelName ?? "(from CAD)");

            if (!Dialogs.Confirm("FlowTrace - build", question, "Create " + candidates + " run(s)", "Cancel"))
            {
                return Result.Cancelled;
            }

            BuildResult result = RouteBuilder.Build(doc, trace.Segments, config);
            Log.Info("Build: " + result.Message);

            ReconcileSummary reconcile = Reconciler.Reconcile(doc, trace.Segments);

            string folder = Workspace.ResolveFolder(doc, config);
            TakeoffExport export = null;
            if (config.Output != null && config.Output.WriteCsvTakeoff)
            {
                export = TakeoffExporter.Write(doc, trace.Segments, trace.Exclusions, config, Workspace.EnsureFolder(doc, config));
            }

            // Refresh the preview artifact so the review page shows what actually exists.
            try
            {
                PreviewModel refreshed = PreviewBuilder.Build(doc, Session.ScanResult, trace, config,
                    Session.ConfigInfo == null ? null : Session.ConfigInfo.SourcePath);
                Session.Preview = refreshed;
                Pipeline.WritePreview(doc, config, refreshed);
            }
            catch (Exception ex)
            {
                Log.Warn("Could not refresh preview after build: " + ex.Message);
            }

            StringBuilder content = new StringBuilder();
            content.AppendLine(result.Message);
            content.AppendLine();
            content.AppendLine(reconcile.SummaryLine);
            if (export != null)
            {
                content.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "Take-off: {0:0.0} m, {1:0.0} m2 duct area", export.TotalLengthM, export.TotalSurfaceAreaM2));
                content.AppendLine(export.CsvPath);
            }

            if (result.MissingTypes.Count > 0)
            {
                content.AppendLine();
                content.AppendLine("Missing project types:");
                content.AppendLine(Dialogs.JoinLines(result.MissingTypes, 5));
            }

            if (result.Issues.Count > 0)
            {
                content.AppendLine();
                content.AppendLine("Issues (first 8):");
                List<string> issues = new List<string>();
                int shown = 0;
                foreach (BuildIssue issue in result.Issues)
                {
                    if (shown++ >= 8)
                    {
                        break;
                    }
                    issues.Add(issue.Reason);
                }
                content.AppendLine(Dialogs.JoinLines(issues, 8));
            }

            int choice = Dialogs.Choice(
                result.RolledBack ? "FlowTrace - build rolled back" : "FlowTrace - build complete",
                result.RolledBack ? "Nothing was written to the model" : "Created " + result.Created + " element(s)",
                content.ToString(),
                "Open output folder",
                "Close");

            if (choice == 0)
            {
                Dialogs.OpenFolder(folder);
            }

            return result.RolledBack ? Result.Failed : Result.Succeeded;
        }

        private static int CountBuildable(IList<CadSegment> segments, FlowTraceConfig config)
        {
            int count = 0;
            foreach (CadSegment segment in segments)
            {
                if (segment.State == SegmentStates.Excluded)
                {
                    continue;
                }
                if (string.Equals(config.Policies.BuildSelection, "approved-only", StringComparison.OrdinalIgnoreCase)
                    && segment.State != SegmentStates.Approved)
                {
                    continue;
                }
                if (segment.Confidence < config.Policies.MinConfidenceToBuild)
                {
                    continue;
                }
                if (!TraceSystems.IsTraceable(segment.System) || segment.LengthMm < 1.0)
                {
                    continue;
                }
                if (!segment.HasSize && !string.Equals(config.Policies.UnknownSizePolicy, "default-with-flag", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                count++;
            }
            return count;
        }
    }
}
