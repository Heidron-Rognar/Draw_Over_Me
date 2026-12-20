using System;
using System.Collections.Generic;

namespace FlowTrace.Core.Model
{
    /// <summary>Which MEP system a traced CAD line belongs to.</summary>
    public enum TraceSystem
    {
        Unknown = 0,
        DuctSupply = 1,
        DuctReturn = 2,
        DuctExhaust = 3,
        ChwSupply = 4,
        ChwReturn = 5,
        Ignore = 6
    }

    public static class TraceSystems
    {
        public const string DuctSupplyKey = "duct-supply";
        public const string DuctReturnKey = "duct-return";
        public const string DuctExhaustKey = "duct-exhaust";
        public const string ChwSupplyKey = "chw-supply";
        public const string ChwReturnKey = "chw-return";
        public const string IgnoreKey = "ignore";
        public const string UnknownKey = "unknown";

        private static readonly Dictionary<TraceSystem, string> Keys = new Dictionary<TraceSystem, string>
        {
            { TraceSystem.Unknown, UnknownKey },
            { TraceSystem.DuctSupply, DuctSupplyKey },
            { TraceSystem.DuctReturn, DuctReturnKey },
            { TraceSystem.DuctExhaust, DuctExhaustKey },
            { TraceSystem.ChwSupply, ChwSupplyKey },
            { TraceSystem.ChwReturn, ChwReturnKey },
            { TraceSystem.Ignore, IgnoreKey }
        };

        private static readonly Dictionary<TraceSystem, string> Names = new Dictionary<TraceSystem, string>
        {
            { TraceSystem.Unknown, "Unmapped" },
            { TraceSystem.DuctSupply, "Duct - Supply" },
            { TraceSystem.DuctReturn, "Duct - Return" },
            { TraceSystem.DuctExhaust, "Duct - Exhaust" },
            { TraceSystem.ChwSupply, "CHW - Supply" },
            { TraceSystem.ChwReturn, "CHW - Return" },
            { TraceSystem.Ignore, "Ignored" }
        };

        private static readonly Dictionary<TraceSystem, string> Colors = new Dictionary<TraceSystem, string>
        {
            { TraceSystem.Unknown, "#94a3b8" },
            { TraceSystem.DuctSupply, "#38bdf8" },
            { TraceSystem.DuctReturn, "#6366f1" },
            { TraceSystem.DuctExhaust, "#a855f7" },
            { TraceSystem.ChwSupply, "#f97316" },
            { TraceSystem.ChwReturn, "#ef4444" },
            { TraceSystem.Ignore, "#475569" }
        };

        public static IList<TraceSystem> All
        {
            get
            {
                return new List<TraceSystem>
                {
                    TraceSystem.DuctSupply,
                    TraceSystem.DuctReturn,
                    TraceSystem.DuctExhaust,
                    TraceSystem.ChwSupply,
                    TraceSystem.ChwReturn,
                    TraceSystem.Ignore
                };
            }
        }

        public static string ToKey(TraceSystem system)
        {
            string key;
            return Keys.TryGetValue(system, out key) ? key : UnknownKey;
        }

        public static string DisplayName(TraceSystem system)
        {
            string name;
            return Names.TryGetValue(system, out name) ? name : "Unmapped";
        }

        public static string Color(TraceSystem system)
        {
            string color;
            return Colors.TryGetValue(system, out color) ? color : "#94a3b8";
        }

        /// <summary>Accepts "duct-supply", "DuctSupply", "supply", "chw-r", ... Returns Unknown when unsure.</summary>
        public static TraceSystem Parse(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return TraceSystem.Unknown;
            }

            string s = value.Trim().ToLowerInvariant().Replace("_", "-").Replace(" ", "-");
            if (s == DuctSupplyKey || s == "ductsupply" || s == "supply" || s == "sa" || s == "supply-air")
            {
                return TraceSystem.DuctSupply;
            }
            if (s == DuctReturnKey || s == "ductreturn" || s == "return" || s == "ra" || s == "return-air")
            {
                return TraceSystem.DuctReturn;
            }
            if (s == DuctExhaustKey || s == "ductexhaust" || s == "exhaust" || s == "ea")
            {
                return TraceSystem.DuctExhaust;
            }
            if (s == ChwSupplyKey || s == "chwsupply" || s == "chws" || s == "chw-s" || s == "cws" || s == "chs")
            {
                return TraceSystem.ChwSupply;
            }
            if (s == ChwReturnKey || s == "chwreturn" || s == "chwr" || s == "chw-r" || s == "cwr" || s == "chr")
            {
                return TraceSystem.ChwReturn;
            }
            if (s == IgnoreKey || s == "none" || s == "skip")
            {
                return TraceSystem.Ignore;
            }
            return TraceSystem.Unknown;
        }

        public static bool IsDuct(this TraceSystem system)
        {
            return system == TraceSystem.DuctSupply || system == TraceSystem.DuctReturn || system == TraceSystem.DuctExhaust;
        }

        public static bool IsPipe(this TraceSystem system)
        {
            return system == TraceSystem.ChwSupply || system == TraceSystem.ChwReturn;
        }

        public static bool IsTraceable(TraceSystem system)
        {
            return IsDuct(system) || IsPipe(system);
        }

        public static bool IsSupplyLike(TraceSystem system)
        {
            return system == TraceSystem.DuctSupply || system == TraceSystem.ChwSupply;
        }
    }

    /// <summary>Where a run's system came from. Shown in the review page next to the system.</summary>
    public static class SystemSources
    {
        public const string None = "none";
        public const string Rule = "rule";
        public const string Guess = "guess";
        public const string Tag = "tag";

        public static string Describe(string source)
        {
            switch (source)
            {
                case Rule: return "layer rule";
                case Guess: return "layer name guess";
                case Tag: return "tag text";
                default: return "not set";
            }
        }

        /// <summary>Where a traced run's system came from, read from its flags.</summary>
        public static string Of(CadSegment segment)
        {
            if (segment == null || !TraceSystems.IsTraceable(segment.System))
            {
                return None;
            }
            if (segment.HasFlag(SegmentFlags.SystemFromTag) || segment.HasFlag(SegmentFlags.TagPropagated))
            {
                return Tag;
            }
            if (segment.HasFlag(SegmentFlags.SystemGuessed))
            {
                return Guess;
            }
            return Rule;
        }
    }
}
