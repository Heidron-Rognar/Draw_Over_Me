using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Revit
{
    /// <summary>Picks the host level for traced runs. Explicit request first, then geometry, then lowest level.</summary>
    public sealed class LevelResolver
    {
        private readonly List<Level> _levels = new List<Level>();

        public LevelResolver(Document doc)
        {
            if (doc == null)
            {
                return;
            }
            FilteredElementCollector collector = new FilteredElementCollector(doc).OfClass(typeof(Level));
            foreach (Element element in collector)
            {
                Level level = element as Level;
                if (level != null)
                {
                    _levels.Add(level);
                }
            }
            _levels.Sort(delegate(Level a, Level b) { return a.Elevation.CompareTo(b.Elevation); });
        }

        public int Count
        {
            get { return _levels.Count; }
        }

        public IList<Level> Levels
        {
            get { return _levels; }
        }

        public Level FindByName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }
            foreach (Level level in _levels)
            {
                if (string.Equals(level.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return level;
                }
            }
            return null;
        }

        public Level FindById(ElementId id)
        {
            if (!Ids.IsValid(id))
            {
                return null;
            }
            foreach (Level level in _levels)
            {
                if (level.Id == id)
                {
                    return level;
                }
            }
            return null;
        }

        /// <summary>Nearest level at or below the given elevation (internal units).</summary>
        public Level NearestBelow(double elevationFeet)
        {
            Level best = null;
            foreach (Level level in _levels)
            {
                if (level.Elevation <= elevationFeet + 0.001)
                {
                    best = level;
                }
            }
            return best ?? (_levels.Count > 0 ? _levels[0] : null);
        }

        /// <summary>
        /// Resolves the host level for a trace: explicit configured name, else the level of the CAD import,
        /// else the level nearest the CAD elevation, else the lowest level in the model.
        /// </summary>
        public Level Resolve(string configuredName, ElementId importLevelId, double fallbackElevationFeet)
        {
            Level explicitLevel = FindByName(configuredName);
            if (explicitLevel != null)
            {
                return explicitLevel;
            }
            Level importLevel = FindById(importLevelId);
            if (importLevel != null)
            {
                return importLevel;
            }
            return NearestBelow(fallbackElevationFeet);
        }

        public static double ElevationMm(Level level)
        {
            return level == null ? 0 : TracePoint.FeetToMm(level.Elevation);
        }
    }
}
