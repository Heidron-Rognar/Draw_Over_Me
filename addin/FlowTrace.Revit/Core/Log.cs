using System;
using System.Globalization;
using System.IO;
using System.Text;
using FlowTrace.Core.Config;

namespace FlowTrace.Core
{
    /// <summary>Very small append-only log. Enough to answer "what did it do last time?".</summary>
    public static class Log
    {
        private static readonly object Sync = new object();
        private const long MaxBytes = 2 * 1024 * 1024;

        public static string Path
        {
            get { return System.IO.Path.Combine(ConfigStore.UserRoot, "flowtrace.log"); }
        }

        public static void Info(string message)
        {
            Write("INFO", message);
        }

        public static void Warn(string message)
        {
            Write("WARN", message);
        }

        public static void Error(string message, Exception exception)
        {
            string text = message;
            if (exception != null)
            {
                text += " | " + exception.GetType().Name + ": " + exception.Message;
            }
            Write("ERROR", text);
        }

        private static void Write(string level, string message)
        {
            try
            {
                lock (Sync)
                {
                    string path = Path;
                    string folder = System.IO.Path.GetDirectoryName(path);
                    if (!Directory.Exists(folder))
                    {
                        Directory.CreateDirectory(folder);
                    }
                    Rotate(path);
                    string line = string.Format(
                        CultureInfo.InvariantCulture,
                        "{0:yyyy-MM-dd HH:mm:ss} [{1}] {2}{3}",
                        DateTime.Now, level, message, Environment.NewLine);
                    File.AppendAllText(path, line, new UTF8Encoding(false));
                }
            }
            catch (Exception)
            {
                // Logging must never break a command.
            }
        }

        private static void Rotate(string path)
        {
            try
            {
                FileInfo info = new FileInfo(path);
                if (info.Exists && info.Length > MaxBytes)
                {
                    string backup = path + ".1";
                    if (File.Exists(backup))
                    {
                        File.Delete(backup);
                    }
                    File.Move(path, backup);
                }
            }
            catch (Exception)
            {
                // ignore rotation problems
            }
        }
    }
}
