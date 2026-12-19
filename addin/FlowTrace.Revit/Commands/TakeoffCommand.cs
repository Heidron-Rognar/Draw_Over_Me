using System;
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
    /// <summary>Quantities by level, system and size, reconciled against the elements that exist.</summary>
    [Transaction(TransactionMode.ReadOnly)]
    public sealed class TakeoffCommand : IExternalCommand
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
                TraceOutcome trace = Session.Trace;
                if (trace == null)
                {
                    Pipeline.Preview(doc, config, true);
                    trace = Session.Trace;
                }
                if (trace == null || trace.Segments.Count == 0)
                {
                    Dialogs.Info("FlowTrace - take-off", "There is nothing traced yet. Run a preview first.");
                    return Result.Cancelled;
                }

                ReconcileSummary reconcile = Reconciler.Reconcile(doc, trace.Segments);
                string folder = Workspace.EnsureFolder(doc, config);
                TakeoffExport export = TakeoffExporter.Write(doc, trace.Segments, trace.Exclusions, config, folder);

                StringBuilder content = new StringBuilder();
                content.AppendLine(reconcile.SummaryLine);
                content.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0} row(s), {1:0.0} m, {2:0.0} m2 duct surface area.",
                    export.Rows.Count, export.TotalLengthM, export.TotalSurfaceAreaM2));
                content.AppendLine();
                content.AppendLine("CSV: " + export.CsvPath);
                if (!string.IsNullOrEmpty(export.ExclusionsPath))
                {
                    content.AppendLine("Exclusions: " + export.ExclusionsPath);
                }
                content.AppendLine();
                content.AppendLine("Fittings, hangers, insulation and equipment are out of scope - only straight runs are measured.");

                int choice = Dialogs.Choice(
                    "FlowTrace - take-off",
                    "Export written",
                    content.ToString(),
                    "Open output folder",
                    "Close");

                if (choice == 0)
                {
                    Dialogs.OpenFolder(folder);
                }
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("Take-off failed", ex);
                message = ex.Message;
                Dialogs.Error("FlowTrace - take-off", ex.Message);
                return Result.Failed;
            }
        }
    }

    /// <summary>Where the config lives, what the project can build, and a shortcut to edit the JSON.</summary>
    [Transaction(TransactionMode.ReadOnly)]
    public sealed class ConfigCommand : IExternalCommand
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
                string sourcePath = Session.ConfigInfo == null ? null : Session.ConfigInfo.SourcePath;
                string targetPath = sourcePath;
                if (string.IsNullOrEmpty(targetPath))
                {
                    targetPath = ConfigStore.ProjectConfigPath(doc.PathName) ?? ConfigStore.UserConfigPath;
                }

                StringBuilder content = new StringBuilder();
                content.AppendLine("Profile: " + config.ProfileName);
                content.AppendLine("Config: " + targetPath);
                content.AppendLine("User config: " + ConfigStore.UserConfigPath);
                content.AppendLine("Log: " + Log.Path);
                content.AppendLine();
                content.AppendLine("Project types:");
                content.AppendLine(new TypeCatalog(doc).Describe());

                int choice = Dialogs.Choice(
                    "FlowTrace - configuration",
                    "Settings and project inventory",
                    content.ToString(),
                    "Edit config JSON",
                    "Open output folder",
                    "Close");

                if (choice == 0)
                {
                    if (!System.IO.File.Exists(targetPath))
                    {
                        ConfigStore.Save(config, targetPath, doc.PathName);
                    }
                    System.Diagnostics.Process.Start("notepad.exe", "\"" + targetPath + "\"");
                }
                else if (choice == 1)
                {
                    Dialogs.OpenFolder(Workspace.EnsureFolder(doc, config));
                }
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("Config command failed", ex);
                message = ex.Message;
                Dialogs.Error("FlowTrace - configuration", ex.Message);
                return Result.Failed;
            }
        }
    }
}
