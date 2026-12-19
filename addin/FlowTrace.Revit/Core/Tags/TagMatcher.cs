using System;
using System.Collections.Generic;
using System.Globalization;
using FlowTrace.Core.Cad;
using FlowTrace.Core.Config;
using FlowTrace.Core.Geometry;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Tags
{
    /// <summary>What happened when the tag file was matched against the traced runs.</summary>
    public sealed class TagMatchSummary
    {
        public string SourceFile { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Units { get; set; } = "";
        public string Alignment { get; set; } = "";

        public int LabelsRead { get; set; }
        public int LabelsWithSize { get; set; }
        public int Applied { get; set; }
        public int Conflicts { get; set; }
        public int Ambiguous { get; set; }
        public int OutsideDrawing { get; set; }
        public int Unmatched { get; set; }

        /// <summary>Runs whose system was read from the tag's own text ("600x400 SAD", "DN150 CHWS").</summary>
        public int SystemsFromTag { get; set; }

        /// <summary>Candidate runs (layer with no rule) left out because their tag did not name a system.</summary>
        public int DroppedCandidates { get; set; }

        public List<string> Notes { get; set; } = new List<string>();

        public bool HasSource
        {
            get { return !string.IsNullOrEmpty(SourceFile); }
        }

        /// <summary>Share of size labels that found a run. 1.0 when there was nothing to match.</summary>
        public double MatchRate
        {
            get { return LabelsWithSize <= 0 ? 0 : (double)Applied / LabelsWithSize; }
        }

        public string Describe()
        {
            if (!HasSource)
            {
                return "No tag file found. Link the DWG in Revit so FlowTrace can read its text directly "
                     + "(a DXF or Text,X,Y CSV next to it also works). "
                     + "Sizes fall back to layer rules and the measured width.";
            }
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0} of {1} size tag(s) applied from {2} ({3}, {4}). {5} ambiguous, {6} unmatched, {7} conflict(s).",
                Applied, LabelsWithSize, System.IO.Path.GetFileName(SourceFile),
                string.IsNullOrEmpty(Kind) ? "?" : Kind.ToUpperInvariant(),
                string.IsNullOrEmpty(Alignment) ? "?" : Alignment,
                Ambiguous, Unmatched, Conflicts);
        }
    }

    /// <summary>
    /// Joins size tags (read from the drawing file, never from Revit) to traced runs by position,
    /// and writes the tag size onto the run. A tag always wins over a layer-name or measured size,
    /// but a tag that cannot be placed unambiguously is reported instead of guessed.
    /// </summary>
    public static class TagMatcher
    {
        public const string ModeAuto = "auto";
        public const string ModeImportTransform = "import-transform";
        public const string ModeIdentity = "identity";
        public const string ModeBoundsFit = "bounds-fit";

        private sealed class Candidate
        {
            public LabelItem Label;
            public SizeParser.SizeResult Size;
        }

        private sealed class Hit
        {
            public Candidate Candidate;
            public CadSegment Segment;
            public CadSegment Second;
            public double DistanceMm;
            public double SecondMm;
        }

        public static TagMatchSummary Apply(
            IList<CadSegment> segments,
            LabelSet labels,
            CadImportInfo import,
            FlowTraceConfig config)
        {
            TagMatchSummary summary = new TagMatchSummary();
            if (labels != null)
            {
                summary.SourceFile = labels.SourceFile ?? "";
                summary.Kind = labels.Kind ?? "";
                summary.Units = labels.Units ?? "";
                if (labels.Warnings != null)
                {
                    summary.Notes.AddRange(labels.Warnings);
                }
            }

            TagsOptions options = (config == null ? null : config.Tags) ?? new TagsOptions();
            if (labels == null || labels.Items == null || labels.Items.Count == 0)
            {
                summary.Notes.Add("The tag file contained no text.");
                return summary;
            }

            summary.LabelsRead = labels.Items.Count;

            List<Candidate> candidates = new List<Candidate>();
            int noSizeNumber = 0;
            foreach (LabelItem label in labels.Items)
            {
                if (!label.HasText)
                {
                    continue;
                }
                SizeParser.SizeResult size = SizeParser.ParseTag(label.Text, false);
                if (size.IsEmpty)
                {
                    noSizeNumber++;
                    continue;
                }
                candidates.Add(new Candidate { Label = label, Size = size });
            }
            summary.LabelsWithSize = candidates.Count;
            if (candidates.Count == 0)
            {
                summary.Notes.Add("None of the " + summary.LabelsRead + " text label(s) looked like a duct or pipe size.");
                return summary;
            }
            if (noSizeNumber > 0)
            {
                summary.Notes.Add(noSizeNumber + " label(s) ignored (no size in the text).");
            }

            if (segments == null || segments.Count == 0)
            {
                // Reading still counts: this is how a tag file gets checked before any run exists.
                summary.Notes.Add("Nothing was traced, so no tag could be placed on a run.");
                return summary;
            }

            double maxDistance = options.MaxDistanceMm > 0 ? options.MaxDistanceMm : 500;
            double maxLeader = Math.Max(maxDistance, options.MaxLeaderMm > 0 ? options.MaxLeaderMm : 3000);

            // Pick the placement that puts the most tags on a run.
            string requested = NormalizeMode(options.Alignment);
            List<string> modes = new List<string>();
            if (requested == ModeAuto)
            {
                if (import != null && import.Transform != null && !import.Transform.IsIdentity)
                {
                    modes.Add(ModeImportTransform);
                }
                modes.Add(ModeIdentity);
                modes.Add(ModeBoundsFit);
            }
            else
            {
                modes.Add(requested);
            }

            List<Hit> best = null;
            string bestMode = "";
            int bestCount = -1;
            foreach (string mode in modes)
            {
                Func<LabelItem, TracePoint> map = BuildMapper(mode, import, segments, candidates, summary);
                if (map == null)
                {
                    continue;
                }
                List<Hit> hits = Match(segments, candidates, map, maxLeader);
                int count = 0;
                foreach (Hit hit in hits)
                {
                    if (hit.DistanceMm <= maxDistance)
                    {
                        count++;
                    }
                }
                if (count > bestCount)
                {
                    bestCount = count;
                    best = hits;
                    bestMode = mode;
                }
            }

            if (best == null)
            {
                summary.Notes.Add("No usable placement for the tags (alignment '" + requested + "').");
                return summary;
            }

            summary.Alignment = bestMode;
            if (requested == ModeAuto && bestMode != ModeIdentity)
            {
                summary.Notes.Add("Tags placed with the '" + bestMode + "' alignment.");
            }

            Apply(segments, best, options, config, maxDistance, maxLeader, summary);
            return summary;
        }

        private static void Apply(
            IList<CadSegment> segments,
            List<Hit> hits,
            TagsOptions options,
            FlowTraceConfig config,
            double maxDistance,
            double maxLeader,
            TagMatchSummary summary)
        {
            hits.Sort(delegate(Hit a, Hit b) { return a.DistanceMm.CompareTo(b.DistanceMm); });

            HashSet<CadSegment> used = new HashSet<CadSegment>();
            foreach (Hit hit in hits)
            {
                CadSegment segment = hit.Segment;
                bool byLeader = hit.DistanceMm > maxDistance;
                if (byLeader && hit.DistanceMm > maxLeader)
                {
                    summary.OutsideDrawing++;
                    continue;
                }

                double ambiguityFactor = byLeader ? 1.5 : 1.2;
                bool atJoint = false;
                bool ambiguous = hit.SecondMm > 0
                    && hit.SecondMm < hit.DistanceMm * ambiguityFactor + 1.0
                    && hit.SecondMm <= maxDistance;
                if (ambiguous && !options.AllowAmbiguous)
                {
                    if (hit.Second != null && IsSameRunJoint(hit.Segment, hit.Second))
                    {
                        // Two halves of one duct meeting at a joint: the tag describes both, so
                        // picking the nearer half is not a guess about the size.
                        atJoint = true;
                    }
                    else
                    {
                        summary.Ambiguous++;
                        continue;
                    }
                }

                if (used.Contains(segment))
                {
                    continue;
                }

                // A tag that names a system ("600x400 SAD", "DN150 CHWS") settles the system of a
                // run that was only guessed or traced as a candidate. An explicit layer rule still wins.
                ApplySystemFromTag(segment, hit.Candidate.Label.Text, config, summary);
                if (segment.HasFlag(SegmentFlags.SystemHinted) && !segment.HasFlag(SegmentFlags.SystemFromTag))
                {
                    // A candidate layer (no rule, no name guess) whose tag does not name a system:
                    // the run stays unresolved and is dropped after this pass; leave the tag unused.
                    summary.DroppedCandidates++;
                    continue;
                }

                SizeParser.SizeResult size = SizeParser.ParseTag(hit.Candidate.Label.Text, segment.System.IsPipe());
                if (size.IsEmpty)
                {
                    summary.Unmatched++;
                    continue;
                }

                string mismatch = ShapeMismatch(segment, size);
                if (mismatch != null)
                {
                    segment.Flags.Add(SegmentFlags.SizeConflict);
                    summary.Conflicts++;
                    summary.Notes.Add("Skipped tag '" + hit.Candidate.Label.Text + "': " + mismatch + ".");
                    used.Add(segment);
                    continue;
                }

                bool hadSize = segment.HasSize;
                // A height derived from the aspect ratio is a convention, not evidence: a tag that
                // disagrees with it is not a conflict, it is the tag doing its job.
                bool hadAspectSize = hadSize && segment.Flags != null && segment.Flags.Contains(SegmentFlags.SizeFromAspect);
                double? previousWidth = segment.WidthMm;
                double? previousHeight = segment.HeightMm;
                double? previousDiameter = segment.DiameterMm;

                if (hadSize && !options.OverrideExisting)
                {
                    continue;
                }

                SizeParser.Apply(segment, size);
                if (!segment.HasSize)
                {
                    summary.Unmatched++;
                    continue;
                }

                if (hadSize && !hadAspectSize && IsDifferent(previousWidth, previousHeight, previousDiameter, segment))
                {
                    segment.Flags.Add(SegmentFlags.SizeConflict);
                    summary.Conflicts++;
                }

                segment.SizeSource = SizeSources.Tag;
                segment.SizeText = hit.Candidate.Label.Text;
                if (hadAspectSize && segment.Flags != null)
                {
                    segment.Flags.Remove(SegmentFlags.SizeFromAspect);
                }
                if (atJoint)
                {
                    segment.Flags.Add(SegmentFlags.SizeAtJoint);
                }
                if (byLeader)
                {
                    segment.Flags.Add(SegmentFlags.SizeByLeader);
                }
                else
                {
                    segment.Flags.Add(SegmentFlags.SizeFromTag);
                }
                RemoveFlag(segment, SegmentFlags.SizeUnknown);
                used.Add(segment);
                summary.Applied++;
            }

            int orphaned = summary.LabelsWithSize - summary.Applied - summary.Ambiguous
                - summary.Conflicts - summary.OutsideDrawing - summary.Unmatched;
            summary.Unmatched += Math.Max(0, orphaned);
            if (segments != null)
            {
                int stillUnknown = 0;
                foreach (CadSegment segment in segments)
                {
                    if (!segment.HasSize)
                    {
                        stillUnknown++;
                    }
                }
                if (stillUnknown > 0)
                {
                    summary.Notes.Add(stillUnknown + " run(s) still have no size and stay flagged.");
                }
            }
        }

        private static void ApplySystemFromTag(CadSegment segment, string text, FlowTraceConfig config, TagMatchSummary summary)
        {
            if (segment == null || string.IsNullOrWhiteSpace(text) || config == null || config.Detection == null
                || !config.Detection.Enabled || !config.Detection.UseTagText)
            {
                return;
            }

            TraceSystem fromTag;
            if (!SystemDetector.TryFromTagText(text, out fromTag) || !TraceSystems.IsTraceable(fromTag))
            {
                return;
            }

            bool hinted = segment.HasFlag(SegmentFlags.SystemHinted);
            bool guessed = segment.HasFlag(SegmentFlags.SystemGuessed);
            if (!hinted && !guessed)
            {
                // The layer had an explicit rule: the draughtsman's layer wins over a tag's wording.
                return;
            }

            if (!hinted && segment.System == fromTag)
            {
                // The tag agrees with the layer-name guess: the system is now backed by evidence.
                RemoveFlag(segment, SegmentFlags.SystemGuessed);
                segment.AddFlag(SegmentFlags.SystemFromTag);
                summary.SystemsFromTag++;
                return;
            }

            if (!hinted)
            {
                summary.Notes.Add("Tag '" + text + "' names " + TraceSystems.DisplayName(fromTag)
                    + " on a layer guessed as " + TraceSystems.DisplayName(segment.System) + "; using the tag.");
            }

            if (segment.System != fromTag)
            {
                segment.System = fromTag;
            }
            RemoveFlag(segment, SegmentFlags.SystemHinted);
            RemoveFlag(segment, SegmentFlags.SystemGuessed);
            RemoveFlag(segment, SegmentFlags.LayerUnmapped);
            segment.AddFlag(SegmentFlags.SystemFromTag);
            if (segment.State == SegmentStates.Excluded)
            {
                segment.State = SegmentStates.Pending;
            }
            summary.SystemsFromTag++;
        }

        /// <summary>True when the two runs are continuations of each other (shared endpoint, same system).</summary>
        private static bool IsSameRunJoint(CadSegment first, CadSegment second)
        {
            const double snapMm = 50.0;
            if (first == null || second == null || first.System != second.System)
            {
                return false;
            }
            return first.Start.DistanceMm2D(second.Start) <= snapMm
                || first.Start.DistanceMm2D(second.End) <= snapMm
                || first.End.DistanceMm2D(second.Start) <= snapMm
                || first.End.DistanceMm2D(second.End) <= snapMm;
        }

        private static bool IsDifferent(
            double? width,
            double? height,
            double? diameter,
            CadSegment segment)
        {
            const double tolerance = 25.0;
            if (diameter.HasValue && Math.Abs(diameter.Value - (segment.DiameterMm ?? diameter.Value)) > tolerance)
            {
                return true;
            }
            if (width.HasValue && Math.Abs(width.Value - (segment.WidthMm ?? width.Value)) > tolerance)
            {
                return true;
            }
            if (height.HasValue && Math.Abs(height.Value - (segment.HeightMm ?? height.Value)) > tolerance)
            {
                return true;
            }
            return false;
        }

        /// <summary>A rectangular tag on a pipe (or a round tag on a known rectangular duct) is a warning, not a size.</summary>
        private static string ShapeMismatch(CadSegment segment, SizeParser.SizeResult size)
        {
            if (size.RectHint && segment.System.IsPipe())
            {
                return "a rectangular size on a pipe run";
            }
            if (size.DiameterHint && segment.Shape == DuctShape.Rectangular && !segment.System.IsPipe())
            {
                return "a round size on a rectangular duct run";
            }
            return null;
        }

        private static void RemoveFlag(CadSegment segment, string flag)
        {
            for (int i = segment.Flags.Count - 1; i >= 0; i--)
            {
                if (string.Equals(segment.Flags[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    segment.Flags.RemoveAt(i);
                }
            }
        }

        // ------------------------------------------------------------------ geometry

        private static List<Hit> Match(
            IList<CadSegment> segments,
            List<Candidate> candidates,
            Func<LabelItem, TracePoint> map,
            double limitMm)
        {
            List<Hit> hits = new List<Hit>(candidates.Count);
            double limitFeet = TracePoint.MmToFeet(limitMm);

            foreach (Candidate candidate in candidates)
            {
                TracePoint point = map(candidate.Label);
                CadSegment first = null;
                CadSegment second = null;
                double firstDistance = double.MaxValue;
                double secondDistance = double.MaxValue;

                foreach (CadSegment segment in segments)
                {
                    // Cheap rejection before the exact distance.
                    if (point.X < Math.Min(segment.Start.X, segment.End.X) - limitFeet
                        || point.X > Math.Max(segment.Start.X, segment.End.X) + limitFeet
                        || point.Y < Math.Min(segment.Start.Y, segment.End.Y) - limitFeet
                        || point.Y > Math.Max(segment.Start.Y, segment.End.Y) + limitFeet)
                    {
                        continue;
                    }
                    double distance = GeometryMath.PointToSegmentDistance(point, segment.Start, segment.End);
                    if (distance < firstDistance)
                    {
                        secondDistance = firstDistance;
                        second = first;
                        firstDistance = distance;
                        first = segment;
                    }
                    else if (distance < secondDistance)
                    {
                        secondDistance = distance;
                        second = segment;
                    }
                }

                if (first == null)
                {
                    continue;
                }

                hits.Add(new Hit
                {
                    Candidate = candidate,
                    Segment = first,
                    Second = second,
                    DistanceMm = TracePoint.FeetToMm(firstDistance),
                    SecondMm = second == null ? 0 : TracePoint.FeetToMm(secondDistance)
                });
            }

            return hits;
        }

        private static Func<LabelItem, TracePoint> BuildMapper(
            string mode,
            CadImportInfo import,
            IList<CadSegment> segments,
            List<Candidate> candidates,
            TagMatchSummary summary)
        {
            switch (mode)
            {
                case ModeImportTransform:
                    if (import == null || import.Transform == null)
                    {
                        return null;
                    }
                    CadTransform transform = import.Transform;
                    return delegate(LabelItem label)
                    {
                        return transform.ApplyPlan(label.XMm / 304.8, label.YMm / 304.8);
                    };

                case ModeIdentity:
                    return delegate(LabelItem label)
                    {
                        return new TracePoint(label.XMm / 304.8, label.YMm / 304.8, 0);
                    };

                case ModeBoundsFit:
                    {
                        double scale;
                        double offsetX;
                        double offsetY;
                        if (!TryFitBounds(candidates, segments, out scale, out offsetX, out offsetY))
                        {
                            summary.Notes.Add("Tags are drawn at a different scale to the traced runs; 'bounds-fit' needs two dimensions.");
                            return null;
                        }
                        summary.Notes.Add(string.Format(
                            CultureInfo.InvariantCulture,
                            "Tag positions scaled by {0:0.###} to fit the traced drawing.",
                            scale));
                        return delegate(LabelItem label)
                        {
                            double x = label.XMm / 304.8 * scale + offsetX;
                            double y = label.YMm / 304.8 * scale + offsetY;
                            return new TracePoint(x, y, 0);
                        };
                    }

                default:
                    return null;
            }
        }

        private static bool TryFitBounds(
            List<Candidate> candidates,
            IList<CadSegment> segments,
            out double scale,
            out double offsetX,
            out double offsetY)
        {
            scale = 1;
            offsetX = 0;
            offsetY = 0;

            double labelMinX = double.MaxValue;
            double labelMinY = double.MaxValue;
            double labelMaxX = double.MinValue;
            double labelMaxY = double.MinValue;
            foreach (Candidate candidate in candidates)
            {
                labelMinX = Math.Min(labelMinX, candidate.Label.XMm);
                labelMinY = Math.Min(labelMinY, candidate.Label.YMm);
                labelMaxX = Math.Max(labelMaxX, candidate.Label.XMm);
                labelMaxY = Math.Max(labelMaxY, candidate.Label.YMm);
            }

            double segMinX = double.MaxValue;
            double segMinY = double.MaxValue;
            double segMaxX = double.MinValue;
            double segMaxY = double.MinValue;
            foreach (CadSegment segment in segments)
            {
                foreach (TracePoint point in new[] { segment.Start, segment.End })
                {
                    segMinX = Math.Min(segMinX, point.X * 304.8);
                    segMinY = Math.Min(segMinY, point.Y * 304.8);
                    segMaxX = Math.Max(segMaxX, point.X * 304.8);
                    segMaxY = Math.Max(segMaxY, point.Y * 304.8);
                }
            }

            double labelWidth = labelMaxX - labelMinX;
            double labelHeight = labelMaxY - labelMinY;
            double segmentWidth = segMaxX - segMinX;
            double segmentHeight = segMaxY - segMinY;

            if (labelWidth < 1000 || labelHeight < 1000 || segmentWidth < 1000 || segmentHeight < 1000)
            {
                return false;
            }

            double scaleX = segmentWidth / labelWidth;
            double scaleY = segmentHeight / labelHeight;
            if (scaleX <= 0 || scaleY <= 0)
            {
                return false;
            }
            // Only trust a fit where both axes agree - otherwise the drawing is rotated or mirrored and
            // guessing the placement would put tags on the wrong runs.
            if (Math.Abs(scaleX - scaleY) / Math.Max(scaleX, scaleY) > 0.05)
            {
                return false;
            }

            scale = (scaleX + scaleY) / 2.0;
            offsetX = TracePoint.MmToFeet(segMinX - labelMinX * scale);
            offsetY = TracePoint.MmToFeet(segMinY - labelMinY * scale);
            return true;
        }

        public static string NormalizeMode(string mode)
        {
            if (string.IsNullOrWhiteSpace(mode))
            {
                return ModeAuto;
            }
            string value = mode.Trim().ToLowerInvariant();
            switch (value)
            {
                case ModeImportTransform:
                case ModeIdentity:
                case ModeBoundsFit:
                    return value;
                default:
                    return ModeAuto;
            }
        }

        public static string DescribeMode(string mode)
        {
            switch (NormalizeMode(mode))
            {
                case ModeImportTransform: return "As placed in Revit (CAD link transform)";
                case ModeIdentity: return "Same coordinates as the drawing (no transform)";
                case ModeBoundsFit: return "Scaled to fit the traced runs";
                default: return "Automatic (try link transform, then raw, then scaled)";
            }
        }
    }
}
