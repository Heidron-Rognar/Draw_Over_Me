using System;
using Autodesk.Revit.UI;

namespace FlowTrace.Ribbon
{
    /// <summary>Ribbon tab: three trace buttons, two build/export buttons, and a small help panel.</summary>
    public static class FlowTraceRibbon
    {
        public const string TabName = "FlowTrace";
        private const string TracePanel = "Trace";
        private const string OutputPanel = "Review & build";
        private const string HelpPanel = "Help";

        public static void Build(UIControlledApplication application, string assemblyPath)
        {
            if (application == null)
            {
                return;
            }

            try
            {
                application.CreateRibbonTab(TabName);
            }
            catch (Exception)
            {
                // Tab already exists (add-in reloaded, or another copy is installed).
            }

            AddPanel(application, TracePanel,
                MakeButton("FlowTraceScan", "Scan &\nDetect", assemblyPath, "FlowTrace.Commands.ScanCommand",
                    "Detect imported DWG, duct/CHWP geometry and tags",
                    "Finds the imported or linked DWG, detects duct-like (paired edges) and pipe-like (single-line) geometry across all layers, reads tags (e.g. SAD 450 x 200, CHWP 400 dia / Ø400), and prepares runs to draw. Layers are optional."),
                MakeButton("FlowTraceTags", "Size\ntags", assemblyPath, "FlowTrace.Commands.TagsCommand",
                    "Tags and sizes from the drawing",
                    "Reads duct and pipe tags straight from the linked or imported DWG (DXF and CSV also work) and joins them to the detected geometry by position. Test the match before drawing."),
                MakeButton("FlowTracePreview", "Preview", assemblyPath, "FlowTrace.Commands.PreviewCommand",
                    "Re-trace and write preview.json",
                    "Detects geometry and tags (layers are secondary), snaps, merges and writes preview.json for the review page. Nothing is written to the model until you confirm a build."),
                MakeButton("FlowTraceMap", "Layer\nmapping\n(optional)", assemblyPath, "FlowTrace.Commands.MappingCommand",
                    "Optional secondary layer rules and tolerances",
                    "Secondary fallback when tags are missing or ambiguous, plus geometry tolerances and workflow mode (geometry + tags first vs layer rules first)."));

            AddPanel(application, OutputPanel,
                MakeButton("FlowTraceBuild", "Build", assemblyPath, "FlowTrace.Commands.BuildCommand",
                    "Create ducts and pipes",
                    "Creates native duct and pipe elements on the host level using only types that exist in the project. Grouped transactions, per-run error log, duplicate-safe."),
                MakeButton("FlowTraceTakeoff", "Take-off", assemblyPath, "FlowTrace.Commands.TakeoffCommand",
                    "Export quantities",
                    "Writes a CSV of lengths and duct surface area by level, system and size, plus an exclusions file."));

            AddPanel(application, HelpPanel,
                MakeButton("FlowTraceConfig", "Config", assemblyPath, "FlowTrace.Commands.ConfigCommand",
                    "Configuration and project types",
                    "Shows where the config lives, what types the project has, and opens the JSON for editing."),
                MakeButton("FlowTraceUpdate", "Check for\nupdate", assemblyPath, "FlowTrace.Commands.UpdateCommand",
                    "Check GitHub for a newer build",
                    "Compares the installed version with the latest release. Update with update.cmd in cmd, then restart Revit."),
                MakeButton("FlowTraceAbout", "Help", assemblyPath, "FlowTrace.Commands.AboutCommand",
                    "Workflow and version",
                    "Version, paths and the four step workflow."));
        }

        private static RibbonPanel AddPanel(UIControlledApplication application, string name, params RibbonItemData[] items)
        {
            RibbonPanel panel = application.CreateRibbonPanel(TabName, name);
            foreach (RibbonItemData item in items)
            {
                panel.AddItem(item);
            }
            return panel;
        }

        private static PushButtonData MakeButton(
            string name,
            string text,
            string assemblyPath,
            string className,
            string tooltip,
            string longDescription)
        {
            PushButtonData data = new PushButtonData(name, text, assemblyPath, className);
            data.ToolTip = tooltip;
            data.LongDescription = longDescription;
            return data;
        }
    }
}
