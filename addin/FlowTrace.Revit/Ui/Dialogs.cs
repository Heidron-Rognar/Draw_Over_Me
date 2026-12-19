using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Autodesk.Revit.UI;

namespace FlowTrace.Ui
{
    /// <summary>TaskDialog wrappers so every command reports the same way.</summary>
    public static class Dialogs
    {
        public static void Info(string title, string message)
        {
            TaskDialog.Show(title, message ?? "");
        }

        public static void Error(string title, string message)
        {
            TaskDialog dialog = new TaskDialog(title);
            dialog.MainIcon = TaskDialogIcon.TaskDialogIconWarning;
            dialog.MainInstruction = "FlowTrace could not finish";
            dialog.MainContent = message ?? "";
            dialog.CommonButtons = TaskDialogCommonButtons.Close;
            dialog.Show();
        }

        public static bool Confirm(string title, string message, string confirmText, string cancelText)
        {
            TaskDialog dialog = new TaskDialog(title);
            dialog.MainInstruction = "Continue?";
            dialog.MainContent = message ?? "";
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, confirmText);
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, cancelText);
            dialog.CommonButtons = TaskDialogCommonButtons.None;
            TaskDialogResult result = dialog.Show();
            return result == TaskDialogResult.CommandLink1;
        }

        /// <summary>Shows up to three command links and returns the zero based index, or -1.</summary>
        public static int Choice(string title, string instruction, string content, params string[] links)
        {
            TaskDialog dialog = new TaskDialog(title);
            dialog.MainInstruction = instruction ?? "";
            dialog.MainContent = content ?? "";
            int count = links == null ? 0 : Math.Min(3, links.Length);
            if (count > 0) { dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, links[0]); }
            if (count > 1) { dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, links[1]); }
            if (count > 2) { dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink3, links[2]); }
            dialog.CommonButtons = TaskDialogCommonButtons.Cancel;

            TaskDialogResult result = dialog.Show();
            if (result == TaskDialogResult.CommandLink1) return 0;
            if (result == TaskDialogResult.CommandLink2) return 1;
            if (result == TaskDialogResult.CommandLink3) return 2;
            return -1;
        }

        public static void OpenFolder(string folder)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
                {
                    Process.Start("explorer.exe", "\"" + folder + "\"");
                }
            }
            catch (Exception)
            {
                // opening explorer is a convenience only
            }
        }

        public static void OpenUrl(string url)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(url))
                {
                    Process.Start(url);
                }
            }
            catch (Exception)
            {
                // ignore
            }
        }

        public static string JoinLines(IEnumerable<string> lines, int max)
        {
            if (lines == null)
            {
                return "";
            }
            List<string> buffer = new List<string>();
            int count = 0;
            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }
                if (count >= max)
                {
                    buffer.Add("...");
                    break;
                }
                buffer.Add(" - " + line);
                count++;
            }
            return string.Join(Environment.NewLine, buffer.ToArray());
        }
    }
}
