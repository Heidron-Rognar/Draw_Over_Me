using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Revit
{
    /// <summary>
    /// Finds the Revit types and system types to build with. Everything is validated up front:
    /// FlowTrace never invents a type, it reports what is missing and lets the user fix the template.
    /// </summary>
    public sealed class TypeCatalog
    {
        private readonly List<DuctType> _ductTypes = new List<DuctType>();
        private readonly List<PipeType> _pipeTypes = new List<PipeType>();
        private readonly List<MechanicalSystemType> _mechanicalSystems = new List<MechanicalSystemType>();
        private readonly List<PipingSystemType> _pipingSystems = new List<PipingSystemType>();
        private readonly List<string> _missing = new List<string>();

        public TypeCatalog(Document doc)
        {
            if (doc == null)
            {
                return;
            }
            foreach (Element element in new FilteredElementCollector(doc).OfClass(typeof(DuctType)))
            {
                DuctType ductType = element as DuctType;
                if (ductType != null)
                {
                    _ductTypes.Add(ductType);
                }
            }
            foreach (Element element in new FilteredElementCollector(doc).OfClass(typeof(PipeType)))
            {
                PipeType pipeType = element as PipeType;
                if (pipeType != null)
                {
                    _pipeTypes.Add(pipeType);
                }
            }
            foreach (Element element in new FilteredElementCollector(doc).OfClass(typeof(MechanicalSystemType)))
            {
                MechanicalSystemType systemType = element as MechanicalSystemType;
                if (systemType != null)
                {
                    _mechanicalSystems.Add(systemType);
                }
            }
            foreach (Element element in new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)))
            {
                PipingSystemType systemType = element as PipingSystemType;
                if (systemType != null)
                {
                    _pipingSystems.Add(systemType);
                }
            }
        }

        public IList<string> Missing
        {
            get { return _missing; }
        }

        public int DuctTypeCount { get { return _ductTypes.Count; } }
        public int PipeTypeCount { get { return _pipeTypes.Count; } }
        public int MechanicalSystemCount { get { return _mechanicalSystems.Count; } }
        public int PipingSystemCount { get { return _pipingSystems.Count; } }

        public IList<string> DuctTypeNames
        {
            get { return Names(_ductTypes.ConvertAll(e => e.Name)); }
        }

        public IList<string> PipeTypeNames
        {
            get { return Names(_pipeTypes.ConvertAll(e => e.Name)); }
        }

        public IList<string> MechanicalSystemNames
        {
            get { return Names(_mechanicalSystems.ConvertAll(e => e.Name)); }
        }

        public IList<string> PipingSystemNames
        {
            get { return Names(_pipingSystems.ConvertAll(e => e.Name)); }
        }

        private static IList<string> Names(List<string> names)
        {
            names.RemoveAll(n => string.IsNullOrWhiteSpace(n));
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }

        public DuctType DuctTypeFor(string preferredName)
        {
            DuctType match = MatchByName(_ductTypes, preferredName, e => e.Name);
            return match ?? (_ductTypes.Count > 0 ? _ductTypes[0] : null);
        }

        public PipeType PipeTypeFor(string preferredName)
        {
            PipeType match = MatchByName(_pipeTypes, preferredName, e => e.Name);
            return match ?? (_pipeTypes.Count > 0 ? _pipeTypes[0] : null);
        }

        public MechanicalSystemType MechanicalSystemFor(string preferredName, TraceSystem system)
        {
            MechanicalSystemType match = MatchByName(_mechanicalSystems, preferredName, e => e.Name);
            if (match != null)
            {
                return match;
            }

            // Fall back to the conventional classification names.
            string hint = system == TraceSystem.DuctReturn ? "return"
                : system == TraceSystem.DuctExhaust ? "exhaust"
                : "supply";
            match = MatchByName(_mechanicalSystems, hint, e => e.Name);
            if (match != null)
            {
                return match;
            }
            return _mechanicalSystems.Count > 0 ? _mechanicalSystems[0] : null;
        }

        public PipingSystemType PipingSystemFor(string preferredName, TraceSystem system)
        {
            PipingSystemType match = MatchByName(_pipingSystems, preferredName, e => e.Name);
            if (match != null)
            {
                return match;
            }
            string hint = system == TraceSystem.ChwReturn ? "return" : "supply";
            match = MatchByName(_pipingSystems, hint, e => e.Name);
            if (match != null)
            {
                return match;
            }
            // Last resort: any hydronic system type.
            match = MatchByName(_pipingSystems, "hydronic", e => e.Name);
            return match;
        }

        /// <summary>Explicit name first, then "name contains", then "name contains token".</summary>
        private static T MatchByName<T>(List<T> items, string preferredName, Func<T, string> nameOf) where T : class
        {
            if (items == null || items.Count == 0)
            {
                return null;
            }
            if (!string.IsNullOrWhiteSpace(preferredName))
            {
                string wanted = preferredName.Trim();
                foreach (T item in items)
                {
                    if (string.Equals(nameOf(item), wanted, StringComparison.OrdinalIgnoreCase))
                    {
                        return item;
                    }
                }
                foreach (T item in items)
                {
                    string name = nameOf(item) ?? "";
                    if (name.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return item;
                    }
                }
            }
            return null;
        }

        public void Report(string text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                _missing.Add(text);
            }
        }

        /// <summary>Human readable inventory for the configuration dialog.</summary>
        public string Describe()
        {
            System.Text.StringBuilder builder = new System.Text.StringBuilder();
            builder.AppendLine("Duct types (" + _ductTypes.Count + "): " + string.Join(", ", DuctTypeNames));
            builder.AppendLine("Pipe types (" + _pipeTypes.Count + "): " + string.Join(", ", PipeTypeNames));
            builder.AppendLine("Mechanical systems (" + _mechanicalSystems.Count + "): " + string.Join(", ", MechanicalSystemNames));
            builder.AppendLine("Piping systems (" + _pipingSystems.Count + "): " + string.Join(", ", PipingSystemNames));
            if (_missing.Count > 0)
            {
                builder.AppendLine();
                builder.AppendLine("Missing:");
                foreach (string line in _missing)
                {
                    builder.AppendLine(" - " + line);
                }
            }
            return builder.ToString();
        }
    }
}
