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
    /// Step 1: read the CAD overlay and show what is there. The scan itself changes nothing, but
    /// "Map layers now" chains into mapping, preview and build, so the command must be Manual:
    /// Revit refuses to open the build's transaction group inside a ReadOnly command.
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
    }
}
