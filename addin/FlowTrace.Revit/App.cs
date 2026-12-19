using System;
using System.IO;
using System.Reflection;
using Autodesk.Revit.UI;
using FlowTrace.Core;

namespace FlowTrace
{
    /// <summary>Add-in entry point. Registers the ribbon tab and gets out of the way.</summary>
    public class App : IExternalApplication
    {
        public static string AssemblyPath
        {
            get
            {
                try
                {
                    return Assembly.GetExecutingAssembly().Location;
                }
                catch (Exception)
                {
                    return "";
                }
            }
        }

        static App()
        {
            // Revit may not probe the add-in folder for our dependencies on .NET Framework builds.
            AppDomain.CurrentDomain.AssemblyResolve += ResolveFromAddinFolder;
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs args)
            {
                Log.Error("Unhandled exception", args.ExceptionObject as Exception);
            };
        }

        public Result OnStartup(UIControlledApplication application)
        {
            try
            {
                Ribbon.FlowTraceRibbon.Build(application, AssemblyPath);
                Log.Info("Started " + VersionInfo.Display + " (" + AssemblyPath + ")");

                if (Session.UpdateCheckWanted())
                {
                    Log.Info("Update check requested but skipped: run 'update.cmd -check' from cmd for the full report.");
                }
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("OnStartup failed", ex);
                // A failed ribbon should not stop Revit from starting.
                return Result.Succeeded;
            }
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            Session.Reset();
            Log.Info("Shutdown");
            return Result.Succeeded;
        }

        private static Assembly ResolveFromAddinFolder(object sender, ResolveEventArgs args)
        {
            try
            {
                if (args == null || string.IsNullOrEmpty(args.Name))
                {
                    return null;
                }
                string folder = Path.GetDirectoryName(AssemblyPath);
                if (string.IsNullOrEmpty(folder))
                {
                    return null;
                }
                string fileName = new AssemblyName(args.Name).Name + ".dll";
                string candidate = Path.Combine(folder, fileName);
                if (File.Exists(candidate))
                {
                    return Assembly.LoadFrom(candidate);
                }
            }
            catch (Exception)
            {
                // fall through to the default resolution
            }
            return null;
        }
    }
}
