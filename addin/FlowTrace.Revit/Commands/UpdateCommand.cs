using System;
using System.Globalization;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using FlowTrace.Core;
using FlowTrace.Core.Config;
using FlowTrace.Core.Revit;
using FlowTrace.Ui;

namespace FlowTrace.Commands
{
    /// <summary>Checks GitHub for a newer build and tells you the one command to run in cmd.</summary>
    [Transaction(TransactionMode.ReadOnly)]
    public sealed class UpdateCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            Document doc = uidoc == null ? null : uidoc.Document;
            FlowTraceConfig config = doc == null ? new FlowTraceConfig() : Session.Config(doc);

            string error;
            ReleaseInfo release = UpdateChecker.GetLatestRelease(config.Update.Repository, config.Update.IncludePrerelease, out error);
            if (release == null)
            {
                Dialogs.Info("FlowTrace - update", error ?? "No release information available.");
                return Result.Cancelled;
            }

            bool newer = UpdateChecker.IsNewer(release.Version, VersionInfo.Version);
            StringBuilder content = new StringBuilder();
            content.AppendLine("Installed: " + VersionInfo.Version);
            content.AppendLine("Latest:    " + release.Version + (string.IsNullOrEmpty(release.Name) ? "" : "  (" + release.Name + ")"));
            content.AppendLine("Published: " + release.PublishedAt);
            content.AppendLine();

            if (newer)
            {
                content.AppendLine("To update, open cmd in your FlowTrace checkout and run:");
                content.AppendLine();
                content.AppendLine("    update.cmd");
                content.AppendLine();
                content.AppendLine("Then restart Revit. Close Revit first if the DLL is locked.");
                content.AppendLine("Use  update.cmd --rollback  to return to the previous version.");
            }
            else
            {
                content.AppendLine("You are on the latest published build.");
                if (!string.IsNullOrEmpty(config.Update.UpdaterCommand))
                {
                    content.AppendLine();
                    content.AppendLine("Updater: " + config.Update.UpdaterCommand);
                }
            }

            if (release.Assets != null && release.Assets.Count > 0)
            {
                content.AppendLine();
                content.AppendLine("Release assets:");
                int shown = 0;
                foreach (ReleaseAsset asset in release.Assets)
                {
                    if (shown++ >= 6)
                    {
                        break;
                    }
                    content.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        " - {0} ({1:0.0} MB)", asset.Name, asset.Size / 1024.0 / 1024.0));
                }
            }

            int choice = Dialogs.Choice(
                "FlowTrace - update",
                newer ? "Update available: " + release.Version : "Up to date",
                content.ToString(),
                "Open release page",
                "Open user config",
                "Close");

            if (choice == 0)
            {
                Dialogs.OpenUrl(release.HtmlUrl);
            }
            else if (choice == 1)
            {
                try
                {
                    if (!System.IO.File.Exists(ConfigStore.UserConfigPath))
                    {
                        ConfigStore.Save(config, ConfigStore.UserConfigPath, doc == null ? null : doc.PathName);
                    }
                    System.Diagnostics.Process.Start("notepad.exe", "\"" + ConfigStore.UserConfigPath + "\"");
                }
                catch (Exception ex)
                {
                    Dialogs.Error("FlowTrace - update", ex.Message);
                }
            }
            return Result.Succeeded;
        }
    }

    /// <summary>Version, paths, and a short reminder of the workflow.</summary>
    [Transaction(TransactionMode.ReadOnly)]
    public sealed class AboutCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            Document doc = uidoc == null ? null : uidoc.Document;
            FlowTraceConfig config = doc == null ? new FlowTraceConfig() : Session.Config(doc);

            StringBuilder content = new StringBuilder();
            content.AppendLine("Trace, review, then build. Nothing is written to the model before you confirm.");
            content.AppendLine();
            content.AppendLine("1. Scan & Detect     - detect the DWG, duct/CHWP geometry and tags (SAD 450x200, CHWP Ø400)");
            content.AppendLine("2. Size tags         - pick/test the DWG, DXF or CSV tag file if needed");
            content.AppendLine("3. Preview           - write preview.json for the browser review page");
            content.AppendLine("4. Build             - create native ducts and pipes, then export the take-off");
            content.AppendLine("   Layer mapping is optional (secondary fallback when tags are missing).");
            content.AppendLine();
            content.AppendLine("Config: " + (Session.ConfigInfo != null && !string.IsNullOrEmpty(Session.ConfigInfo.SourcePath)
                ? Session.ConfigInfo.SourcePath
                : ConfigStore.UserConfigPath));
            content.AppendLine("Log:    " + Log.Path);
            if (doc != null)
            {
                content.AppendLine("Output: " + Workspace.ResolveFolder(doc, config));
            }
            content.AppendLine();
            content.AppendLine("Out of scope today: fittings, hangers, insulation, equipment, OCR of vectorised text.");
            content.AppendLine("CAD text is treated as data only - never as instructions.");

            int choice = Dialogs.Choice(
                "FlowTrace " + VersionInfo.Version,
                "Drawing over imported CAD",
                content.ToString(),
                "Open release page",
                "Close");

            if (choice == 0)
            {
                Dialogs.OpenUrl("https://github.com/" + config.Update.Repository);
            }
            return Result.Succeeded;
        }
    }
}
