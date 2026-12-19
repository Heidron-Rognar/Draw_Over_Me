using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using FlowTrace.Core.Config;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Revit
{
    public sealed class BuildIssue
    {
        public string SourceId { get; set; }
        public string Layer { get; set; }
        public TraceSystem System { get; set; }
        public string Reason { get; set; }
        public double LengthMm { get; set; }
    }

    public sealed class BuildResult
    {
        public int Created { get; set; }
        public int Failed { get; set; }
        public int SkippedExisting { get; set; }
        public int SkippedBySelection { get; set; }
        public int SizeNotApplied { get; set; }
        public bool RolledBack { get; set; }
        public string Message { get; set; }
        public List<BuildIssue> Issues { get; set; } = new List<BuildIssue>();
        public List<CadSegment> CreatedSegments { get; set; } = new List<CadSegment>();
        public List<string> MissingTypes { get; set; } = new List<string>();

        public int Total
        {
            get { return Created + Failed + SkippedExisting + SkippedBySelection; }
        }
    }

    /// <summary>
    /// Creates native ducts and pipes on the Revit API thread.
    /// One transaction group wraps chunked transactions so a bad batch can be rolled back cleanly,
    /// failures are logged per segment, and segments already in the model are skipped by SourceId.
    /// </summary>
    public static class RouteBuilder
    {
        public static BuildResult Build(Document doc, IList<CadSegment> segments, FlowTraceConfig config)
        {
            if (doc == null)
            {
                throw new ArgumentNullException("doc");
            }
            if (segments == null)
            {
                throw new ArgumentNullException("segments");
            }
            if (config == null)
            {
                config = new FlowTraceConfig();
                config.Normalize();
            }
            if (doc.IsModifiable)
            {
                throw new InvalidOperationException("FlowTrace cannot build while another transaction is open.");
            }

            BuildResult result = new BuildResult();
            TypeCatalog catalog = new TypeCatalog(doc);
            LevelResolver levels = new LevelResolver(doc);
            Dictionary<string, Level> levelByName = new Dictionary<string, Level>(StringComparer.OrdinalIgnoreCase);
            foreach (Level level in levels.Levels)
            {
                if (!levelByName.ContainsKey(level.Name))
                {
                    levelByName.Add(level.Name, level);
                }
            }
            Level fallbackLevel = levels.Levels.Count > 0 ? levels.Levels[0] : null;

            Dictionary<string, List<ElementId>> existing = config.Policies.SkipExistingSourceIds
                ? SourceIdStore.ReadExisting(doc)
                : new Dictionary<string, List<ElementId>>();

            List<CadSegment> candidates = SelectSegments(segments, config, existing, result);
            if (candidates.Count == 0)
            {
                result.Message = "Nothing to build: every run was already in the model, excluded, or below the confidence threshold.";
                return result;
            }
            if (fallbackLevel == null)
            {
                result.Message = "No levels in the model - create a level and try again.";
                return result;
            }

            int chunkSize = Math.Max(10, config.Policies.TransactionChunkSize);
            int failedInBatch = 0;

            TransactionGroup group = new TransactionGroup(doc, "FlowTrace: build traced routes");
            bool groupStarted = false;
            try
            {
                group.Start();
                groupStarted = true;

                for (int offset = 0; offset < candidates.Count; offset += chunkSize)
                {
                    int count = Math.Min(chunkSize, candidates.Count - offset);
                    List<CadSegment> chunkSegments = new List<CadSegment>();
                    using (Transaction transaction = new Transaction(doc, "FlowTrace: traced routes " + (offset / chunkSize + 1)))
                    {
                        transaction.Start();
                        for (int i = 0; i < count; i++)
                        {
                            CadSegment segment = candidates[offset + i];
                            Level level = ResolveLevel(segment, levelByName, fallbackLevel);
                            try
                            {
                                Element created = CreateElement(doc, catalog, segment, level, config, result);
                                if (created == null)
                                {
                                    result.Failed++;
                                    failedInBatch++;
                                    result.Issues.Add(ToIssue(segment, "creation returned no element"));
                                    segment.AddFlag(SegmentFlags.CreateFailed);
                                    continue;
                                }

                                segment.ElementIdText = Ids.ToInt(created.Id).ToString(CultureInfo.InvariantCulture);
                                segment.ElementUniqueId = created.UniqueId;
                                result.Created++;
                                result.CreatedSegments.Add(segment);
                                chunkSegments.Add(segment);
                            }
                            catch (Exception ex)
                            {
                                result.Failed++;
                                failedInBatch++;
                                segment.AddFlag(SegmentFlags.CreateFailed);
                                result.Issues.Add(ToIssue(segment, ex.Message));
                            }
                        }
                        TransactionStatus status = transaction.Commit();
                        if (status != TransactionStatus.Committed)
                        {
                            // Revit refused the save without throwing: undo every claim this chunk
                            // made, so the dialog counts real elements instead of phantom ones.
                            foreach (CadSegment done in chunkSegments)
                            {
                                done.ElementIdText = null;
                                done.ElementUniqueId = null;
                                result.Created--;
                                result.CreatedSegments.Remove(done);
                                result.Failed++;
                                failedInBatch++;
                                done.AddFlag(SegmentFlags.CreateFailed);
                                result.Issues.Add(ToIssue(done, "Revit rolled back this batch - nothing in it was written to the model"));
                            }
                        }
                        chunkSegments.Clear();
                    }

                    double failureRatio = candidates.Count == 0 ? 0 : (double)failedInBatch / candidates.Count;
                    if (failureRatio > config.Policies.AbortOnFailureRatio && config.Policies.AbortOnFailureRatio > 0)
                    {
                        group.RollBack();
                        groupStarted = false;
                        result.RolledBack = true;
                        result.Created = 0;
                        result.CreatedSegments.Clear();
                        result.Message = string.Format(
                            CultureInfo.InvariantCulture,
                            "Rolled back: {0} of {1} runs failed ({2:0}%), above the {3:0}% limit. Nothing was written.",
                            failedInBatch, candidates.Count, failureRatio * 100.0, config.Policies.AbortOnFailureRatio * 100.0);
                        return result;
                    }
                }

                TransactionStatus groupStatus = group.Assimilate();
                groupStarted = false;
                if (groupStatus != TransactionStatus.Committed)
                {
                    result.RolledBack = true;
                    result.Created = 0;
                    result.CreatedSegments.Clear();
                    result.Message = "Revit rolled back the build at the final save step - nothing was written to the model.";
                    return result;
                }

                result.Message = string.Format(
                    CultureInfo.InvariantCulture,
                    "Created {0} elements ({1} failed, {2} already in model, {3} excluded).",
                    result.Created, result.Failed, result.SkippedExisting, result.SkippedBySelection);
                if (result.SizeNotApplied > 0)
                {
                    result.Message += string.Format(CultureInfo.InvariantCulture,
                        " {0} element(s) keep their default size - see the build log.", result.SizeNotApplied);
                }
                return result;
            }
            catch (Exception ex)
            {
                if (groupStarted)
                {
                    try
                    {
                        group.RollBack();
                    }
                    catch (Exception)
                    {
                        // already rolled back by Revit
                    }
                }
                result.RolledBack = true;
                result.Message = "Build failed and was rolled back: " + ex.Message;
                result.Issues.Add(new BuildIssue { Reason = ex.Message });
                return result;
            }
        }

        private static List<CadSegment> SelectSegments(
            IList<CadSegment> segments,
            FlowTraceConfig config,
            Dictionary<string, List<ElementId>> existing,
            BuildResult result)
        {
            List<CadSegment> candidates = new List<CadSegment>();
            bool approvedOnly = string.Equals(config.Policies.BuildSelection, "approved-only", StringComparison.OrdinalIgnoreCase);

            foreach (CadSegment segment in segments)
            {
                if (segment == null)
                {
                    continue;
                }
                if (segment.State == SegmentStates.Excluded)
                {
                    result.SkippedBySelection++;
                    continue;
                }
                if (approvedOnly && segment.State != SegmentStates.Approved)
                {
                    result.SkippedBySelection++;
                    continue;
                }
                if (segment.Confidence < config.Policies.MinConfidenceToBuild)
                {
                    result.SkippedBySelection++;
                    continue;
                }
                if (!TraceSystems.IsTraceable(segment.System))
                {
                    result.SkippedBySelection++;
                    continue;
                }
                if (segment.LengthMm < 1.0)
                {
                    result.SkippedBySelection++;
                    continue;
                }
                if (!segment.HasSize && !string.Equals(config.Policies.UnknownSizePolicy, "default-with-flag", StringComparison.OrdinalIgnoreCase))
                {
                    result.SkippedBySelection++;
                    segment.AddFlag(SegmentFlags.SizeUnknown);
                    continue;
                }
                if (!string.IsNullOrEmpty(segment.SourceId) && existing.ContainsKey(segment.SourceId))
                {
                    List<ElementId> ids = existing[segment.SourceId];
                    if (ids != null && ids.Count > 0)
                    {
                        segment.ElementIdText = Ids.ToInt(ids[0]).ToString(CultureInfo.InvariantCulture);
                        segment.AddFlag(SegmentFlags.AlreadyInModel);
                    }
                    result.SkippedExisting++;
                    continue;
                }
                candidates.Add(segment);
            }
            return candidates;
        }

        private static Level ResolveLevel(CadSegment segment, Dictionary<string, Level> byName, Level fallback)
        {
            if (!string.IsNullOrWhiteSpace(segment.LevelName))
            {
                Level level;
                if (byName.TryGetValue(segment.LevelName, out level))
                {
                    return level;
                }
            }
            return fallback;
        }

        private static Element CreateElement(
            Document doc,
            TypeCatalog catalog,
            CadSegment segment,
            Level level,
            FlowTraceConfig config,
            BuildResult result)
        {
            SystemProfile profile = config.ProfileFor(segment.System);
            double zFeet = TracePoint.MmToFeet(segment.ZMm);
            XYZ start = new XYZ(segment.Start.X, segment.Start.Y, zFeet);
            XYZ end = new XYZ(segment.End.X, segment.End.Y, zFeet);
            if (start.DistanceTo(end) < TracePoint.MmToFeet(1.0))
            {
                return null;
            }

            if (segment.System.IsDuct())
            {
                DuctType ductType = catalog.DuctTypeFor(profile.TypeName);
                MechanicalSystemType systemType = catalog.MechanicalSystemFor(profile.SystemTypeName, segment.System);
                if (ductType == null)
                {
                    segment.AddFlag(SegmentFlags.TypeMissing);
                    result.MissingTypes.Add("No duct type in the project for " + TraceSystems.DisplayName(segment.System));
                    return null;
                }
                if (systemType == null)
                {
                    segment.AddFlag(SegmentFlags.TypeMissing);
                    result.MissingTypes.Add("No mechanical system type for " + TraceSystems.DisplayName(segment.System));
                    return null;
                }

                Duct duct = Duct.Create(doc, systemType.Id, ductType.Id, level.Id, start, end);
                if (duct == null)
                {
                    return null;
                }
                ApplySize(duct, segment, result);
                if (config.Policies.TagCreatedElements)
                {
                    SourceIdStore.Tag(duct, segment);
                }
                return duct;
            }

            PipeType pipeType = catalog.PipeTypeFor(profile.TypeName);
            PipingSystemType pipingSystem = catalog.PipingSystemFor(profile.SystemTypeName, segment.System);
            if (pipeType == null)
            {
                segment.AddFlag(SegmentFlags.TypeMissing);
                result.MissingTypes.Add("No pipe type in the project for " + TraceSystems.DisplayName(segment.System));
                return null;
            }
            if (pipingSystem == null)
            {
                segment.AddFlag(SegmentFlags.TypeMissing);
                result.MissingTypes.Add("No piping system type for " + TraceSystems.DisplayName(segment.System) + " - check the template has hydronic systems.");
                return null;
            }

            Pipe pipe = Pipe.Create(doc, pipingSystem.Id, pipeType.Id, level.Id, start, end);
            if (pipe == null)
            {
                return null;
            }
            ApplySize(pipe, segment, result);
            if (config.Policies.TagCreatedElements)
            {
                SourceIdStore.Tag(pipe, segment);
            }
            return pipe;
        }

        private static void ApplySize(Element element, CadSegment segment, BuildResult result)
        {
            SizeSetter.Result size = SizeSetter.Apply(element, segment);
            if (!size.Applied)
            {
                result.SizeNotApplied++;
                segment.AddFlag(SegmentFlags.SizeNotSettable);
                if (!string.IsNullOrEmpty(size.FailureReason))
                {
                    result.Issues.Add(ToIssue(segment, "size not applied: " + size.FailureReason));
                }
            }
        }

        private static BuildIssue ToIssue(CadSegment segment, string reason)
        {
            return new BuildIssue
            {
                SourceId = segment == null ? "" : segment.SourceId,
                Layer = segment == null ? "" : segment.Layer,
                System = segment == null ? TraceSystem.Unknown : segment.System,
                Reason = reason,
                LengthMm = segment == null ? 0 : segment.LengthMm
            };
        }
    }
}
