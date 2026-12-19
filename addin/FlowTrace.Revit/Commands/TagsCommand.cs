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
    /// imported or linked DWG, so this window pairs the drawing with a DXF/CSV of the same labels and
    /// tests the join before anything is saved or built.
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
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
                if (!scan.HasGeometry)
                {
                    Dialogs.Info("FlowTrace - size tags",
                        "No CAD geometry found yet, so there is nothing to attach tags to.\r\n\r\n"
                        + string.Join("\r\n", scan.Warnings.ToArray()));
                    return Result.Cancelled;
                }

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

                    return PreviewCommand.RunPreview(doc, updated, true);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Size tag setup failed", ex);
                message = ex.Message;
                Dialogs.Error("FlowTrace - size tags", ex.Message);
                return Result.Failed;
            }
        }
    }
}
