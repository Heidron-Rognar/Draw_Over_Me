using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using FlowTrace.Core;
using FlowTrace.Core.Cad;
using FlowTrace.Core.Config;
using FlowTrace.Core.Model;
using FlowTrace.Ui;

namespace FlowTrace.Commands
{
    /// <summary>Step 2: decide which CAD layer becomes supply duct, return duct, CHW supply, CHW return...</summary>
    // Manual, not ReadOnly: "Preview now" chains into BuildCommand.RunBuild, and Revit throws
    // "Cannot modify the document for either a read-only external command is being executed, or
    // changes to the document are temporarily disabled" when RouteBuilder starts its transaction
    // group inside a ReadOnly command. Manual opens no transaction by itself - RouteBuilder still
    // owns every write.
    [Transaction(TransactionMode.Manual)]
    public sealed class MappingCommand : IExternalCommand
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
                ScanResult scan = Pipeline.Scan(doc, config, false);
                if (!scan.HasGeometry)
                {
                    Dialogs.Info("FlowTrace - mapping",
                        "Nothing to map yet.\r\n\r\n" + string.Join("\r\n", scan.Warnings.ToArray()));
                    return Result.Cancelled;
                }
                return OpenMapping(doc, config, scan, uidoc);
            }
            catch (Exception ex)
            {
                Log.Error("Mapping failed", ex);
                message = ex.Message;
                Dialogs.Error("FlowTrace - mapping", ex.Message);
                return Result.Failed;
            }
        }

        public static Result OpenMapping(Document doc, FlowTraceConfig config, ScanResult scan, UIDocument uidoc)
        {
            using (MappingForm form = new MappingForm(scan, config))
            {
                if (form.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                {
                    return Result.Cancelled;
                }

                FlowTraceConfig updated = form.Config;
                string sourcePath = Session.ConfigInfo == null ? null : Session.ConfigInfo.SourcePath;
                ConfigStore.Save(updated, sourcePath, doc.PathName);
                string savedTo = sourcePath ?? ConfigStore.ProjectConfigPath(doc.PathName) ?? ConfigStore.UserConfigPath;
                Session.SetConfig(doc, updated, savedTo);
                Pipeline.Scan(doc, updated, true);
                Log.Info("Mapping saved to " + savedTo);

                bool preview = Dialogs.Confirm(
                    "FlowTrace - mapping saved",
                    "Mapping saved to:\r\n" + savedTo + "\r\n\r\nRun the preview now?",
                    "Preview now",
                    "Later");

                if (preview)
                {
                    return PreviewCommand.RunPreview(doc, updated, true);
                }
                return Result.Succeeded;
            }
        }
    }

    /// <summary>Step 3: trace the CAD, apply policies, write preview.json + open the review page.</summary>
    // Manual, not ReadOnly: the "Build from this preview" link calls BuildCommand.RunBuild, and
    // Revit refuses RouteBuilder's transaction group inside a ReadOnly command - every build
    // launched from this dialog rolled back with "Cannot modify the document ... read-only
    // external command ...". Manual opens no transaction by itself.
    [Transaction(TransactionMode.Manual)]
    public sealed class PreviewCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            if (uidoc == null)
            {
                Dialogs.Info("FlowTrace", "Open a project first.");
                return Result.Cancelled;
            }
            try
            {
                return RunPreview(uidoc.Document, Session.Config(uidoc.Document), true);
            }
            catch (Exception ex)
            {
                Log.Error("Preview failed", ex);
                message = ex.Message;
                Dialogs.Error("FlowTrace - preview", ex.Message);
                return Result.Failed;
            }
        }

        public static Result RunPreview(Document doc, FlowTraceConfig config, bool showDialog)
        {
            PreviewModel preview = Pipeline.Preview(doc, config, true);
            Log.Info(string.Format(CultureInfo.InvariantCulture,
                "Preview: {0} runs, {1} excluded, {2} flagged", preview.Counts.Segments, preview.Counts.Excluded, preview.Counts.Flagged));

            if (!showDialog)
            {
                return Result.Succeeded;
            }

            StringBuilder content = new StringBuilder();
            content.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "{0} run(s) traced ({1}), {2:0.0} m total, {3:0.0} m2 duct area.",
                preview.Counts.Segments,
                preview.Settings != null && preview.Settings.GeometryFirst ? "geometry + tags first" : "layer rules first",
                preview.Counts.TotalLengthM,
                preview.Counts.DuctSurfaceAreaM2));
            content.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "{0} flagged for review, {1} excluded.",
                preview.Counts.Flagged, preview.Counts.Excluded));

            List<string> lines = new List<string>();
            foreach (PreviewSystemSummary system in preview.Systems)
            {
                if (system.Count > 0)
                {
                    lines.Add(string.Format(CultureInfo.InvariantCulture,
                        "{0}: {1} runs, {2:0.0} m", system.Name, system.Count, system.LengthM));
                }
            }
            if (lines.Count > 0)
            {
                content.AppendLine();
                content.AppendLine(string.Join("\r\n", lines.ToArray()));
            }

            if (preview.Tags != null && preview.Tags.HasSource)
            {
                content.AppendLine();
                content.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "Sizes from tags: {0} of {1} applied ({2:0}%) - {3}",
                    preview.Tags.Applied, preview.Tags.LabelsWithSize,
                    preview.Tags.MatchRate * 100,
                    System.IO.Path.GetFileName(preview.Tags.SourceFile)));
            }

            int detectedLayers = 0;
            if (preview.Layers != null)
            {
                foreach (PreviewLayerSummary layer in preview.Layers)
                {
                    if (layer.Detected)
                    {
                        detectedLayers++;
                    }
                }
            }
            if (detectedLayers > 0 || (preview.Tags != null && preview.Tags.SystemsFromTag > 0))
            {
                content.AppendLine();
                content.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "Systems detected without a rule: {0} layer(s) guessed from their name, {1} run(s) from a tag's text (flagged).",
                    detectedLayers, preview.Tags == null ? 0 : preview.Tags.SystemsFromTag));
            }

            if (preview.Notes.Count > 0)
            {
                content.AppendLine();
                content.AppendLine(Dialogs.JoinLines(preview.Notes, 5));
            }

            string folder = Workspace.ResolveFolder(doc, config);
            content.AppendLine();
            content.AppendLine("Review file: " + Workspace.LatestPreviewPath(folder));

            string reviewUrl = config.Output == null ? "" : (config.Output.ReviewPageUrl ?? "");
            bool hasReviewPage = !string.IsNullOrWhiteSpace(reviewUrl);

            int choice;
            if (hasReviewPage)
            {
                choice = Dialogs.Choice(
                    "FlowTrace - preview",
                    "Nothing has been written to the model yet",
                    content.ToString(),
                    "Open output folder",
                    "Open review page",
                    "Build from this preview");

                if (choice == 0)
                {
                    Dialogs.OpenFolder(folder);
                }
                else if (choice == 1)
                {
                    Dialogs.OpenUrl(reviewUrl);
                }
                else if (choice == 2)
                {
                    return BuildCommand.RunBuild(doc, config, preview);
                }
            }
            else
            {
                choice = Dialogs.Choice(
                    "FlowTrace - preview",
                    "Nothing has been written to the model yet",
                    content.ToString(),
                    "Open output folder",
                    "Build from this preview",
                    "Close");

                if (choice == 0)
                {
                    Dialogs.OpenFolder(folder);
                }
                else if (choice == 1)
                {
                    return BuildCommand.RunBuild(doc, config, preview);
                }
            }
            return Result.Succeeded;
        }
    }
}
