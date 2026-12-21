using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Config
{
    /// <summary>
    /// Everything the tracer is allowed to assume. Persisted as JSON so a project profile can be
    /// committed next to the .rvt and reviewed like any other project document.
    /// </summary>
    public sealed class FlowTraceConfig
    {
        public int SchemaVersion { get; set; } = ConfigStore.CurrentSchemaVersion;
        public string ProfileName { get; set; } = "default";

        public GeometryOptions Geometry { get; set; } = new GeometryOptions();
        public ToleranceOptions Tolerances { get; set; } = new ToleranceOptions();
        public List<LayerRule> Layers { get; set; } = LayerRule.DefaultRules();
        public List<SystemProfile> Systems { get; set; } = SystemProfile.DefaultProfiles();
        public TagsOptions Tags { get; set; } = new TagsOptions();
        public PolicyOptions Policies { get; set; } = new PolicyOptions();
        public OutputOptions Output { get; set; } = new OutputOptions();
        public UpdateOptions Update { get; set; } = new UpdateOptions();
        public DetectionOptions Detection { get; set; } = new DetectionOptions();

        public void Normalize()
        {
            if (Geometry == null) Geometry = new GeometryOptions();
            if (Tolerances == null) Tolerances = new ToleranceOptions();
            if (Layers == null) Layers = new List<LayerRule>();
            if (Systems == null) Systems = new List<SystemProfile>();
            if (Tags == null) Tags = new TagsOptions();
            if (Policies == null) Policies = new PolicyOptions();
            if (Output == null) Output = new OutputOptions();
            if (Update == null) Update = new UpdateOptions();
            if (Detection == null) Detection = new DetectionOptions();

            foreach (SystemProfile profile in Systems)
            {
                profile.System = TraceSystems.ToKey(TraceSystems.Parse(profile.System));
            }

            // Guarantee one profile per traceable system so a lookup can never miss.
            foreach (TraceSystem system in TraceSystems.All)
            {
                if (system == TraceSystem.Ignore || system == TraceSystem.Unknown)
                {
                    continue;
                }
                if (!Systems.Any(p => p.System == TraceSystems.ToKey(system)))
                {
                    Systems.Add(SystemProfile.CreateDefault(system));
                }
            }

            Tolerances.Clamp();
            Tags.Clamp();
            Detection.Clamp();
        }

        public SystemProfile ProfileFor(TraceSystem system)
        {
            string key = TraceSystems.ToKey(system);
            SystemProfile profile = Systems.FirstOrDefault(p => string.Equals(p.System, key, StringComparison.OrdinalIgnoreCase));
            if (profile == null)
            {
                profile = SystemProfile.CreateDefault(system);
                Systems.Add(profile);
            }
            return profile;
        }

        public FlowTraceConfig Clone()
        {
            FlowTraceConfig copy = ConfigStore.Deserialize(ConfigStore.Serialize(this));
            copy.Normalize();
            return copy;
        }
    }

    public sealed class GeometryOptions
    {
        /// <summary>auto | centerline | paired-edges. "auto" decides per layer from the pairing ratio.</summary>
        public string Mode { get; set; } = "auto";

        /// <summary>Trace curves that sit inside blocks/block references (usually true).</summary>
        public bool IncludeNestedBlocks { get; set; } = true;

        /// <summary>Ignore CAD geometry that is not roughly horizontal in plan (e.g. 3D pipe risers).</summary>
        public bool PlanarOnly { get; set; } = true;

        /// <summary>Layer name used when a curve carries no graphics style (rare).</summary>
        public string UnknownLayerName { get; set; } = "<no layer>";

        /// <summary>Force the host level by name. Empty = take the level of the CAD import, else nearest.</summary>
        public string LevelName { get; set; } = "";

        /// <summary>
        /// Width:height ratio for rectangular ducts when the plan gives only the width (the gap
        /// between the two long edges). 2.0 means height = width / 2, 1.0 means square. 0 = off,
        /// which leaves those runs flagged "size unknown" instead of building them.
        /// A height derived this way is a convention, not a measurement, so it is always flagged.
        /// </summary>
        public double DuctAspectRatio { get; set; } = 0;
    }

    public sealed class ToleranceOptions
    {
        /// <summary>Parallel edges closer than this are never treated as duct/pipe sides.</summary>
        public double MinPairWidthMm { get; set; } = 80;

        /// <summary>Parallel edges further apart than this are never treated as duct/pipe sides.</summary>
        public double MaxPairWidthMm { get; set; } = 3000;

        /// <summary>Max angle difference (degrees) for two edges to count as parallel.</summary>
        public double ParallelAngleDeg { get; set; } = 1.5;

        /// <summary>Min overlap ratio between two edges before they can be paired.</summary>
        public double MinPairOverlapRatio { get; set; } = 0.6;

        /// <summary>Endpoints within this distance are snapped together when cleaning runs.</summary>
        public double SnapToleranceMm { get; set; } = 25;

        /// <summary>Collinear runs separated by less than this are merged.</summary>
        public double MaxGapMm { get; set; } = 60;

        /// <summary>Runs shorter than this are dropped as CAD noise.</summary>
        public double MinSegmentLengthMm { get; set; } = 150;

        /// <summary>Two runs closer than this on every axis are treated as duplicates.</summary>
        public double DuplicateToleranceMm { get; set; } = 5;

        /// <summary>Angle (degrees) under which two collinear runs are merged.</summary>
        public double CollinearAngleDeg { get; set; } = 1.5;

        /// <summary>Segments below this confidence are flagged for review.</summary>
        public double LowConfidenceThreshold { get; set; } = 0.5;

        public void Clamp()
        {
            MinPairWidthMm = Math.Max(20, MinPairWidthMm);
            MaxPairWidthMm = Math.Max(MinPairWidthMm + 10, MaxPairWidthMm);
            ParallelAngleDeg = Clamp(ParallelAngleDeg, 0.1, 15);
            MinPairOverlapRatio = Clamp(MinPairOverlapRatio, 0.1, 1.0);
            SnapToleranceMm = Math.Max(0, SnapToleranceMm);
            MaxGapMm = Math.Max(0, MaxGapMm);
            MinSegmentLengthMm = Math.Max(0, MinSegmentLengthMm);
            DuplicateToleranceMm = Math.Max(0, DuplicateToleranceMm);
            CollinearAngleDeg = Clamp(CollinearAngleDeg, 0.1, 30);
            LowConfidenceThreshold = Clamp(LowConfidenceThreshold, 0, 1);
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }

    public sealed class LayerRule
    {
        /// <summary>wildcard | contains | exact | regex</summary>
        public string Match { get; set; } = "wildcard";
        public string Pattern { get; set; } = "";
        public string System { get; set; } = TraceSystems.UnknownKey;

        /// <summary>Optional fixed size for everything on this layer, e.g. "600x400" or "DN150".</summary>
        public string Size { get; set; } = "";
        public bool Enabled { get; set; } = true;
        public string Note { get; set; } = "";

        public static List<LayerRule> DefaultRules()
        {
            // Ordered: first match wins. Generic "DUCT" catch-alls stay at the bottom.
            return new List<LayerRule>
            {
                new LayerRule { Pattern = "*CHWS*", System = TraceSystems.ChwSupplyKey, Note = "chilled water supply" },
                new LayerRule { Pattern = "*CHW-S*", System = TraceSystems.ChwSupplyKey },
                new LayerRule { Pattern = "*CHWR*", System = TraceSystems.ChwReturnKey, Note = "chilled water return" },
                new LayerRule { Pattern = "*CHW-R*", System = TraceSystems.ChwReturnKey },
                new LayerRule { Pattern = "*CHW*SUP*", System = TraceSystems.ChwSupplyKey },
                new LayerRule { Pattern = "*CHW*RET*", System = TraceSystems.ChwReturnKey },
                new LayerRule { Pattern = "*CHILLED*SUP*", System = TraceSystems.ChwSupplyKey },
                new LayerRule { Pattern = "*CHILLED*RET*", System = TraceSystems.ChwReturnKey },
                new LayerRule { Pattern = "*SUPPLY*DUCT*", System = TraceSystems.DuctSupplyKey },
                new LayerRule { Pattern = "*DUCT*SUPPLY*", System = TraceSystems.DuctSupplyKey },
                new LayerRule { Pattern = "*DUC-S*", System = TraceSystems.DuctSupplyKey },
                new LayerRule { Pattern = "*DUCT*RETURN*", System = TraceSystems.DuctReturnKey },
                new LayerRule { Pattern = "*RETURN*DUCT*", System = TraceSystems.DuctReturnKey },
                new LayerRule { Pattern = "*DUC-R*", System = TraceSystems.DuctReturnKey },
                new LayerRule { Pattern = "*DUCT*EXHAUST*", System = TraceSystems.DuctExhaustKey },
                new LayerRule { Pattern = "*EXHAUST*", System = TraceSystems.DuctExhaustKey },
                new LayerRule { Pattern = "*H-V*SUP*", System = TraceSystems.DuctSupplyKey, Note = "common HVAC layer convention" },
                new LayerRule { Pattern = "*H-V*RET*", System = TraceSystems.DuctReturnKey },
                new LayerRule { Pattern = "*H-V*EXH*", System = TraceSystems.DuctExhaustKey },
                new LayerRule { Pattern = "*H-P*CHW*", System = TraceSystems.ChwSupplyKey },
                new LayerRule { Pattern = "*A-ANNO*", System = TraceSystems.IgnoreKey, Note = "annotations" },
                new LayerRule { Pattern = "*TEXT*", System = TraceSystems.IgnoreKey },
                new LayerRule { Pattern = "*DIM*", System = TraceSystems.IgnoreKey },
                new LayerRule { Pattern = "*GRID*", System = TraceSystems.IgnoreKey },
                new LayerRule { Pattern = "*HATCH*", System = TraceSystems.IgnoreKey },
                new LayerRule { Pattern = "DEFPOINTS", System = TraceSystems.IgnoreKey },
                new LayerRule { Pattern = "0", System = TraceSystems.IgnoreKey, Note = "auto-cad default layer" }
            };
        }
    }

    public sealed class SystemProfile
    {
        /// <summary>duct-supply | duct-return | duct-exhaust | chw-supply | chw-return</summary>
        public string System { get; set; } = TraceSystems.UnknownKey;

        /// <summary>Revit duct type / pipe type name. Empty = first type found in the project.</summary>
        public string TypeName { get; set; } = "";

        /// <summary>Revit system type name, e.g. "Supply Air", "Chilled Water Supply".</summary>
        public string SystemTypeName { get; set; } = "";

        /// <summary>Offset above the host level, in mm.</summary>
        public double ElevationMm { get; set; } = 3000;

        /// <summary>Used only when Policies.UnknownSizePolicy == "default-with-flag".</summary>
        public string DefaultSize { get; set; } = "";

        public bool Enabled { get; set; } = true;

        public static SystemProfile CreateDefault(TraceSystem system)
        {
            switch (system)
            {
                case TraceSystem.DuctSupply:
                    return new SystemProfile { System = TraceSystems.DuctSupplyKey, SystemTypeName = "Supply Air", ElevationMm = 3200, DefaultSize = "600x400" };
                case TraceSystem.DuctReturn:
                    return new SystemProfile { System = TraceSystems.DuctReturnKey, SystemTypeName = "Return Air", ElevationMm = 3200, DefaultSize = "600x400" };
                case TraceSystem.DuctExhaust:
                    return new SystemProfile { System = TraceSystems.DuctExhaustKey, SystemTypeName = "Exhaust Air", ElevationMm = 3200, DefaultSize = "400x300" };
                case TraceSystem.ChwSupply:
                    return new SystemProfile { System = TraceSystems.ChwSupplyKey, SystemTypeName = "Chilled Water Supply", ElevationMm = 3600, DefaultSize = "DN100" };
                case TraceSystem.ChwReturn:
                    return new SystemProfile { System = TraceSystems.ChwReturnKey, SystemTypeName = "Chilled Water Return", ElevationMm = 3600, DefaultSize = "DN100" };
                default:
                    return new SystemProfile { System = TraceSystems.UnknownKey };
            }
        }

        public static List<SystemProfile> DefaultProfiles()
        {
            return new List<SystemProfile>
            {
                CreateDefault(TraceSystem.DuctSupply),
                CreateDefault(TraceSystem.DuctReturn),
                CreateDefault(TraceSystem.DuctExhaust),
                CreateDefault(TraceSystem.ChwSupply),
                CreateDefault(TraceSystem.ChwReturn)
            };
        }
    }

    /// <summary>
    /// Size tags: the drawing's own annotations are the primary size source.
    /// Revit never exposes text from an imported or linked DWG, so the text is read from the
    /// drawing file itself (DWG, or a DXF / CSV export) and joined to the traced runs by position.
    /// </summary>
    public sealed class TagsOptions
    {
        /// <summary>When false, sizes come from layer rules only (the old behaviour).</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Path to the .dwg (or a .dxf / .csv) of labels. Empty = the linked DWG, then a DXF / CSV next to it, then the .rvt.</summary>
        public string SourceFile { get; set; } = "";

        /// <summary>auto | dwg | dxf | csv</summary>
        public string SourceKind { get; set; } = "auto";

        /// <summary>auto | mm | cm | m | inch | ft. "auto" uses the drawing header ($INSUNITS), then mm.</summary>
        public string LabelUnits { get; set; } = "auto";

        /// <summary>auto | import-transform | identity | bounds-fit</summary>
        public string Alignment { get; set; } = "auto";

        /// <summary>A tag this close to a run is taken to belong to it (mm).</summary>
        public double MaxDistanceMm { get; set; } = 500;

        /// <summary>A tag further than this is never used, even with a leader (mm).</summary>
        public double MaxLeaderMm { get; set; } = 3000;

        /// <summary>Let a tag replace a size that came from a layer rule or from measured edges.</summary>
        public bool OverrideExisting { get; set; } = true;

        /// <summary>Allow a tag that is almost as close to a second run. Off by default: no silent guesses.</summary>
        public bool AllowAmbiguous { get; set; } = false;

        public void Clamp()
        {
            SourceKind = NormalizeChoice(SourceKind, "auto", "auto", "dwg", "dxf", "csv");
            LabelUnits = FlowTrace.Core.Tags.LabelUnits.Normalize(LabelUnits);
            Alignment = NormalizeChoice(Alignment, "auto", "auto", "import-transform", "identity", "bounds-fit");
            MaxDistanceMm = Clamp(MaxDistanceMm, 50, 5000);
            MaxLeaderMm = Clamp(MaxLeaderMm, MaxDistanceMm, 20000);
            if (SourceFile == null)
            {
                SourceFile = "";
            }
        }

        private static string NormalizeChoice(string value, string fallback, params string[] allowed)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return fallback;
            }
            string trimmed = value.Trim().ToLowerInvariant();
            foreach (string candidate in allowed)
            {
                if (candidate == trimmed)
                {
                    return trimmed;
                }
            }
            return fallback;
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min)
            {
                return min;
            }
            return value > max ? max : value;
        }
    }

    public sealed class DetectionOptions
    {
        /// <summary>
        /// Detect systems automatically without requiring layer rules first.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Geometry-and-tags first (default): detect duct-like (paired parallel edges) and pipe-like
        /// (single straight lines) geometry across all CAD curves regardless of layer, then classify
        /// and size them from nearby drawing tags ("SAD 450 x 200", "CHWP 400 dia", "CHWP Ø400").
        /// Layer rules are kept as a secondary fallback. Set false for the older layer-first mode.
        /// </summary>
        public bool GeometryFirst { get; set; } = true;

        /// <summary>
        /// Tag-anchored tracing (default, schema v6): read the drawing's tags FIRST and draw only
        /// over the geometry a tag actually names - a rectangular duct tag seeds the paired edges
        /// whose gap matches the tag, a CHWP/CHWS/CHWR tag seeds the single pipe line (or the one
        /// edge of a double-line pipe pair) it sits on - then grow that tagged run along its own
        /// elbows/continuations. Every other line in the drawing (walls, grids, doors, untagged
        /// ducts) is left alone instead of becoming a duct/pipe candidate. Set false to go back to
        /// the older geometry-first sweep, which candidates every line and falls back to layer
        /// rules for runs no tag settled.
        /// </summary>
        public bool TagAnchored { get; set; } = true;

        /// <summary>Secondary fallback: guess a system from the layer name (SAD / SUPPLY, RAD / RETURN, CHWS, ...).</summary>
        public bool GuessLayersFromName { get; set; } = true;

        /// <summary>Let a size tag's text ("SAD 450 x 200", "CHWP 400 dia", "DN150 CHWS") set the system of the run it lands on.</summary>
        public bool UseTagText { get; set; } = true;

        /// <summary>
        /// In geometry-first mode, drop candidate runs that received no tag, no tag propagation and
        /// no secondary layer rule/name guess, so walls, grids and background lines are not drawn.
        /// </summary>
        public bool RequireTagOrRule { get; set; } = true;

        /// <summary>
        /// In geometry-first mode, propagate a tag's system and size to connected untagged runs of
        /// matching geometry (paired edges of matching width, or collinear / unbranched single lines).
        /// Every propagated run is flagged 'propagated from tagged run'.
        /// </summary>
        public bool PropagateTagsAlongRuns { get; set; } = true;

        /// <summary>Max endpoint-to-endpoint hops when propagating a tag along a continuous run.</summary>
        public int MaxPropagationHops { get; set; } = 12;

        public void Clamp()
        {
            if (MaxPropagationHops < 0) MaxPropagationHops = 0;
            if (MaxPropagationHops > 50) MaxPropagationHops = 50;
        }
    }

    public sealed class PolicyOptions
    {
        /// <summary>skip | default-with-flag. Skip is the honest default.</summary>
        public string UnknownSizePolicy { get; set; } = "skip";

        /// <summary>all-resolved | approved-only. "all-resolved" still respects explicit exclusions.</summary>
        public string BuildSelection { get; set; } = "all-resolved";

        /// <summary>Segments under this confidence are never built automatically.</summary>
        public double MinConfidenceToBuild { get; set; } = 0.5;

        /// <summary>Roll the whole build back when more than this fraction of elements fail.</summary>
        public double AbortOnFailureRatio { get; set; } = 0.25;

        /// <summary>Elements per transaction inside the build transaction group.</summary>
        public int TransactionChunkSize { get; set; } = 150;

        /// <summary>Skip segments whose SourceId already exists in the model.</summary>
        public bool SkipExistingSourceIds { get; set; } = true;

        /// <summary>Write the FlowTrace SourceId into each created element (recommended).</summary>
        public bool TagCreatedElements { get; set; } = true;
    }

    public sealed class OutputOptions
    {
        /// <summary>Empty = "FlowTrace" folder next to the .rvt (or %TEMP% when the document is unsaved).</summary>
        public string Folder { get; set; } = "";

        public bool WriteCsvTakeoff { get; set; } = true;

        /// <summary>Write scan.json (raw curves). Skipped automatically for very large CAD imports.</summary>
        public bool WriteScanJson { get; set; } = true;
        public bool WritePreviewJson { get; set; } = true;
        public bool OpenFolderAfterExport { get; set; } = false;
        public string ReviewPageUrl { get; set; } = "";
    }

    public sealed class UpdateOptions
    {
        /// <summary>"owner/repo" used by the in-Revit update check.</summary>
        public string Repository { get; set; } = "Heidron-Rognar/Draw_Over_Me";
        public bool CheckOnStartup { get; set; } = false;
        public bool IncludePrerelease { get; set; } = false;

        /// <summary>Path to update.cmd; shown to the user when an update exists.</summary>
        public string UpdaterCommand { get; set; } = "";
    }

    public sealed class ConfigLoadResult
    {
        public FlowTraceConfig Config { get; set; }
        public string SourcePath { get; set; }
        public bool LoadedFromDisk { get; set; }
        public string Error { get; set; }
    }

    public static class ConfigStore
    {
        public const int CurrentSchemaVersion = 6;
        public const string ProjectConfigFileName = "flowtrace.config.json";

        public static string UserConfigPath
        {
            get
            {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(root, "FlowTrace", "config.json");
            }
        }

        public static string UserRoot
        {
            get
            {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(root, "FlowTrace");
            }
        }

        public static string ProjectConfigPath(string documentPath)
        {
            if (string.IsNullOrWhiteSpace(documentPath))
            {
                return null;
            }
            string folder = Path.GetDirectoryName(documentPath);
            if (string.IsNullOrWhiteSpace(folder))
            {
                return null;
            }
            return Path.Combine(folder, ProjectConfigFileName);
        }

        /// <summary>Project profile first, then user profile, then defaults.</summary>
        public static ConfigLoadResult Load(string documentPath)
        {
            ConfigLoadResult result = new ConfigLoadResult();
            string projectPath = ProjectConfigPath(documentPath);
            if (!string.IsNullOrEmpty(projectPath) && File.Exists(projectPath))
            {
                FlowTraceConfig project = TryRead(projectPath, result);
                if (project != null)
                {
                    result.Config = project;
                    result.SourcePath = projectPath;
                    result.LoadedFromDisk = true;
                    return result;
                }
            }
            if (File.Exists(UserConfigPath))
            {
                FlowTraceConfig user = TryRead(UserConfigPath, result);
                if (user != null)
                {
                    result.Config = user;
                    result.SourcePath = UserConfigPath;
                    result.LoadedFromDisk = true;
                    return result;
                }
            }
            FlowTraceConfig defaults = new FlowTraceConfig();
            defaults.Normalize();
            result.Config = defaults;
            result.SourcePath = null;
            return result;
        }

        private static FlowTraceConfig TryRead(string path, ConfigLoadResult result)
        {
            try
            {
                FlowTraceConfig config = Deserialize(File.ReadAllText(path));
                config.Normalize();
                return config;
            }
            catch (Exception ex)
            {
                result.Error = "Could not read " + path + ": " + ex.Message;
                return null;
            }
        }

        public static FlowTraceConfig Deserialize(string json)
        {
            FlowTraceConfig config = Json.Json.Read<FlowTraceConfig>(json);
            if (config == null)
            {
                config = new FlowTraceConfig();
            }
            if (config.SchemaVersion < CurrentSchemaVersion)
            {
                Migrate(config);
            }
            config.Normalize();
            return config;
        }

        private static void Migrate(FlowTraceConfig config)
        {
            // v1 -> v2: paired-edge tolerances + policy block were introduced.
            // v2 -> v3: size tags (Tags block). Defaults fill both in, so no data moves.
            // v3 -> v4: system detection (Detection block). Defaults fill it in, so no data moves.
            // v4 -> v5: geometry-and-tags-first mode (layers secondary). Defaults fill it in.
            // v5 -> v6: tag-anchored mode (Detection.TagAnchored, default on). Defaults fill it in;
            // an older saved profile keeps every other setting exactly as it was.
            config.SchemaVersion = CurrentSchemaVersion;
        }

        public static string Serialize(FlowTraceConfig config)
        {
            if (config == null)
            {
                return "{}";
            }
            config.SchemaVersion = CurrentSchemaVersion;
            return Json.Json.Write(config);
        }

        public static void Save(FlowTraceConfig config, string preferredPath, string documentPath)
        {
            string path = preferredPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                path = ProjectConfigPath(documentPath);
            }
            if (string.IsNullOrWhiteSpace(path))
            {
                path = UserConfigPath;
            }
            string folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(folder) && !Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
            }
            File.WriteAllText(path, Serialize(config));
        }
    }
}
