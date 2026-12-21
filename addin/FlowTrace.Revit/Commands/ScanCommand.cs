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
    /// <summary>
    /// Step 1: detect the imported / linked DWG, read the drawing's tags (e.g. "SAD 450 x 200",
    /// "CHWP 400 dia" / "CHWP Ø400"), draw over only the duct/CHWP geometry those tags name, and
    /// offer to draw them straight away. Layer mapping stays available as a secondary fallback.
    /// Command is Manual because "Draw ducts &amp; pipes" chains into BuildCommand.RunBuild.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public sealed class ScanCommand : IExternalCommand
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
                ScanResult scan = Pipeline.Scan(doc, config, true);
                Log.Info("Scan: " + scan.SummaryLine);

                if (scan.Imports.Count == 0)
                {
                    Dialogs.Info("FlowTrace - scan",
                        "No imported or linked CAD was found in this model.\r\n\r\n" +
                        "Insert > Link CAD (or Import CAD) and place it on the level you are tracing, then scan again.");
                    return Result.Cancelled;
                }

                bool geometryFirst = config.Detection == null || (config.Detection.Enabled && config.Detection.GeometryFirst);
                if (geometryFirst && scan.HasGeometry)
                {
                    return RunGeometryFirstScan(doc, uidoc, config, scan);
                }

                StringBuilder content = new StringBuilder();
                content.AppendLine(scan.SummaryLine);
                if (!string.IsNullOrEmpty(scan.ViewName))
                {
                    content.AppendLine("View: " + scan.ViewName);
                }
                content.AppendLine();
                foreach (CadImportInfo info in scan.Imports)
                {
                    content.AppendFormat(CultureInfo.InvariantCulture,
                        "{0}  [{1}]  {2} curves{3}\r\n",
                        info.Name,
                        info.IsLinked ? "link" : "import",
                        info.CurveCount,
                        string.IsNullOrEmpty(info.LevelName) ? "" : "  on " + info.LevelName);
                }

                int unmapped = 0;
                foreach (LayerStat layer in scan.Layers)
                {
                    if (!TraceSystems.IsTraceable(TraceSystems.Parse(layer.System)) && !layer.Ignored)
                    {
                        unmapped++;
                    }
                }
                content.AppendLine();
                content.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0} traced layer(s), {1} layer(s) still unmapped.", scan.Layers.Count - unmapped, unmapped));

                if (scan.Warnings.Count > 0)
                {
                    content.AppendLine();
                    content.AppendLine("Warnings:");
                    content.AppendLine(Dialogs.JoinLines(scan.Warnings, 6));
                }

                content.AppendLine();
                content.AppendLine("Next: map the layers, then run Preview.");

                int choice = Dialogs.Choice(
                    "FlowTrace - scan",
                    "CAD read: " + scan.CurveCount + " curves",
                    content.ToString(),
                    "Map layers now",
                    "Just close");

                if (choice == 0)
                {
                    return MappingCommand.OpenMapping(doc, config, scan, uidoc);
                }
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("Scan failed", ex);
                message = ex.Message;
                Dialogs.Error("FlowTrace - scan", ex.Message);
                return Result.Failed;
            }
        }

        private static Result RunGeometryFirstScan(Document doc, UIDocument uidoc, FlowTraceConfig config, ScanResult scan)
        {
            PreviewModel preview = Pipeline.Preview(doc, config, false);
            string folder = Workspace.ResolveFolder(doc, config);

            StringBuilder content = new StringBuilder();
            content.AppendLine(scan.SummaryLine);
            foreach (CadImportInfo info in scan.Imports)
            {
                content.AppendFormat(CultureInfo.InvariantCulture,
                    " - {0}  [{1}]  {2} curves{3}\r\n",
                    info.Name,
                    info.IsLinked ? "link" : "import",
                    info.CurveCount,
                    string.IsNullOrEmpty(info.LevelName) ? "" : "  on " + info.LevelName);
            }

            content.AppendLine();
            if (preview.Tags != null && preview.Tags.HasSource)
            {
                content.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "Tags: {0} ({1} read, {2} size tags, {3} applied)",
                    System.IO.Path.GetFileName(preview.Tags.SourceFile),
                    preview.Tags.LabelsRead,
                    preview.Tags.LabelsWithSize,
                    preview.Tags.Applied));
                if (preview.Tags.MatchedByLeaderArrow > 0)
                {
                    content.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "Pinned {0} tag(s) directly by DWG leader arrow tips.", preview.Tags.MatchedByLeaderArrow));
                }
                if (preview.Tags.ConcentricElbows > 0 || preview.Tags.DuctReducers > 0 || preview.Tags.HvacBlocksMatched > 0)
                {
                    content.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "Topology: {0} elbow(s), {1} reducer(s), {2} HVAC block(s) matched.",
                        preview.Tags.ConcentricElbows, preview.Tags.DuctReducers, preview.Tags.HvacBlocksMatched));
                }
                if (preview.Tags.DoorLeavesRejected > 0 || preview.Tags.ColumnStubsFlagged > 0)
                {
                    content.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "Filtered: {0} door leaf(s), {1} column stub(s).",
                        preview.Tags.DoorLeavesRejected, preview.Tags.ColumnStubsFlagged));
                }
                if (preview.Tags.GlobalSwapsResolved > 0)
                {
                    content.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "Resolved {0} crowded-corridor tag conflict(s) globally.", preview.Tags.GlobalSwapsResolved));
                }
                if (preview.Tags.LearnedMemoryHits > 0 || preview.Tags.StyleCalibrationHits > 0)
                {
                    content.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "Self-learning: {0} run(s) from memory, {1} from drawing style.",
                        preview.Tags.LearnedMemoryHits, preview.Tags.StyleCalibrationHits));
                }
                if (preview.Tags.Propagated > 0)
                {
                    content.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "Propagated to {0} connected run(s).", preview.Tags.Propagated));
                }
                if (preview.Settings.TagAnchored)
                {
                    content.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "Tag-anchored: {0} run(s) seeded directly from drawing tags; untagged lines (walls, grids) were not drawn.",
                        preview.Tags.AnchoredSeeds));
                }
            }
            else
            {
                content.AppendLine("Tags: no readable DWG/DXF/CSV tag file found (using layer fallback only).");
            }

            content.AppendLine();
            if (preview.Counts.Segments > 0)
            {
                content.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "Detected {0} duct / CHW run(s) ({1:0.0} m total, {2} flagged):",
                    preview.Counts.Segments, preview.Counts.TotalLengthM, preview.Counts.Flagged));
                foreach (PreviewSystemSummary system in preview.Systems)
                {
                    if (system.Count > 0)
                    {
                        content.AppendFormat(CultureInfo.InvariantCulture,
                            " - {0}: {1} run(s), {2:0.0} m\r\n", system.Name, system.Count, system.LengthM);
                    }
                }
            }
            else
            {
                content.AppendLine("No duct or CHW runs were confirmed yet.");
            }

            if (preview.Notes.Count > 0)
            {
                content.AppendLine();
                content.AppendLine(Dialogs.JoinLines(preview.Notes, 5));
            }

            if (preview.Counts.Segments > 0)
            {
                int choice = Dialogs.Choice(
                    "FlowTrace - scan & detect",
                    "Detected " + preview.Counts.Segments + " duct / CHW run(s)",
                    content.ToString(),
                    "Draw ducts & pipes",
                    "Open output folder (preview)",
                    "Tags & options");

                if (choice == 0)
                {
                    return BuildCommand.RunBuild(doc, config, preview);
                }
                if (choice == 1)
                {
                    Dialogs.OpenFolder(folder);
                }
                else if (choice == 2)
                {
                    return TagsCommand.OpenTags(doc, scan, config);
                }
                return Result.Succeeded;
            }
            else
            {
                int choice = Dialogs.Choice(
                    "FlowTrace - scan & detect",
                    "No runs confirmed from geometry + tags",
                    content.ToString(),
                    "Pick DWG tag file",
                    "Layer mapping (optional)",
                    "Close");

                if (choice == 0)
                {
                    return TagsCommand.OpenTags(doc, scan, config);
                }
                if (choice == 1)
                {
                    return MappingCommand.OpenMapping(doc, config, scan, uidoc);
                }
                return Result.Succeeded;
            }
        }
    }
}
