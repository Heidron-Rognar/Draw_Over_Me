using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using FlowTrace.Core;
using FlowTrace.Core.Cad;
using FlowTrace.Core.Config;
using FlowTrace.Ui;

namespace FlowTrace.Commands
{
    /// <summary>
    /// Step 2b: duct and pipe sizes come from the drawing's tags. Revit cannot read text out of an
    /// imported or linked DWG, so FlowTrace reads the drawing file itself (the linked DWG, or a
    /// DXF / CSV export) and tests the join before anything is saved or built.
    /// </summary>
    // Manual, not ReadOnly: finishing this window runs the preview, whose "Build from this
    // preview" link opens RouteBuilder's transaction group - refused inside a ReadOnly command.
    [Transaction(TransactionMode.Manual)]
    public sealed class TagsCommand : IExternalCommand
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
                if (!scan.HasGeometry && (scan.Imports == null || scan.Imports.Count == 0))
                {
                    Dialogs.Info("FlowTrace - size tags",
                        "No CAD found in this view yet.\r\n\r\n"
                        + "Link or import the drawing first (a DWG on its own is enough to test the file).\r\n\r\n"
                        + string.Join("\r\n", scan.Warnings.ToArray()));
                    return Result.Cancelled;
                }

                return OpenTags(doc, scan, config);
            }
            catch (Exception ex)
            {
                Log.Error("Size tag setup failed", ex);
                message = ex.Message;
                Dialogs.Error("FlowTrace - size tags", ex.Message);
                return Result.Failed;
            }
        }

        public static Result OpenTags(Document doc, ScanResult scan, FlowTraceConfig config)
        {
            using (TagForm form = new TagForm(doc, scan, config))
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
                Log.Info("Size tag settings saved to " + savedTo);

                if (!scan.HasGeometry)
                {
                    Dialogs.Info("FlowTrace - size tags",
                        "Settings saved to:\r\n" + savedTo + "\r\n\r\n"
                        + "This view has no traced geometry yet, so nothing was previewed. "
                        + "Link or import the duct/pipe drawing, then run Scan & Detect.");
                    return Result.Succeeded;
                }

                return PreviewCommand.RunPreview(doc, updated, true);
            }
        }
    }
}
