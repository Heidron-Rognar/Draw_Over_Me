using System;
using System.Reflection;

namespace FlowTrace.Core
{
    /// <summary>Single source of truth for the running version, surfaced in the ribbon and in artifacts.</summary>
    public static class VersionInfo
    {
        public const string ProductName = "FlowTrace";

        public static string Version
        {
            get
            {
                try
                {
                    Assembly assembly = typeof(VersionInfo).Assembly;
                    AssemblyInformationalVersionAttribute informational =
                        (AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(assembly, typeof(AssemblyInformationalVersionAttribute));
                    if (informational != null && !string.IsNullOrWhiteSpace(informational.InformationalVersion))
                    {
                        // Strip the source-revision suffix that the SDK appends ("0.2.0+abc123").
                        string value = informational.InformationalVersion;
                        int plus = value.IndexOf('+');
                        return plus > 0 ? value.Substring(0, plus) : value;
                    }
                    Version version = assembly.GetName().Version;
                    return version == null ? "0.0.0" : version.ToString(3);
                }
                catch (Exception)
                {
                    return "0.0.0";
                }
            }
        }

        public static string Display
        {
            get { return ProductName + " " + Version; }
        }
    }
}
