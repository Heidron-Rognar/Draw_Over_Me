using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using FlowTrace.Core.Config;
using FlowTrace.Core.Geometry;
using FlowTrace.Core.Model;
using FlowTrace.Core.Tags;

namespace FlowTrace.Core.Cad
{
    /// <summary>
    /// A layer FlowTrace expects to trace because a size tag naming a system sits on it.
    /// Only a hint: the tag still has to land on a run for the system to stick.
    /// </summary>
    public sealed class LayerHint
    {
        public string Layer { get; set; } = "";
        public TraceSystem System { get; set; }
        public string Evidence { get; set; } = "";
        public int Labels { get; set; }
        public int Nearby { get; set; }
    }

    /// <summary>
    /// System detection for layers the rule list does not cover. Two independent, deliberately
    /// conservative sources:
    ///
    ///   1. The layer name (or a tag's text): SAD / SUPPLY, RAD / RETURN, EAD / EXHAUST,
    ///      CHWS / CHW-S, CHWR / CHW-R. Only unambiguous names are accepted; a name that could be
    ///      either side returns nothing and stays unmapped.
    ///   2. The size tags themselves: a tag that carries a system token ("600x400 SAD",
    ///      "DN150 CHWS") can name the system of the run it lands on.
    ///
    /// Nothing here is silent: every guess sets a flag on the run and a note in the preview, and an
    /// explicit layer rule in the config always wins over both.
    /// </summary>
    public static class SystemDetector
    {
        public const string GuessedMatchedBy = "guess: layer name";
        public const string TagMatchedBy = "tag text";

        private static readonly Regex SaPattern = new Regex(@"\bS\s*/\s*A\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex RaPattern = new Regex(@"\bR\s*/\s*A\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex EaPattern = new Regex(@"\bE\s*/\s*A\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        // "600x400", "600W x 400H", "600 X 400", "600*400": the W/H dimension markers are allowed
        // between the number and the separator.
        private static readonly Regex RectSizePattern = new Regex(
            @"\d{2,4}\s*[wW]?\s*[xX×*]\s*\d{2,4}",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>Name-only heuristic. True only when the name clearly says one system.</summary>
        public static bool TryFromLayerName(string layer, out TraceSystem system)
        {
            return TryDetect(layer, out system);
        }

        /// <summary>Reads a system out of a size tag's text ("600x400 SAD", "DN150 CHWS").</summary>
        public static bool TryFromTagText(string text, out TraceSystem system)
        {
            // A tag that carries a rectangular size is a duct tag, so "SUPPLY" / "EXHAUST" on it
            // (without the word "duct") is a duct side. A layer name gets no such benefit.
            bool ductTag = !string.IsNullOrWhiteSpace(text) && RectSizePattern.IsMatch(text);
            return TryDetect(text, ductTag, out system);
        }

        private static bool TryDetect(string text, out TraceSystem system)
        {
            return TryDetect(text, false, out system);
        }

        private static bool TryDetect(string text, bool ductTag, out TraceSystem system)
        {
            system = TraceSystem.Unknown;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            // Names and tags are read as upper-case tokens. A token only says something about the
            // system when it is unambiguous on its own:
            //   water     CHW / CHWS / CHWR / CHILLED / HYDRONIC / CWS / CWR
            //   duct      SAD / RAD / EAD / SA / RA / EA / S/A / R/A / E/A
            //   context   HVAC / DUCT / MECH / AIR / H-V      (says "duct", not which side)
            //   side      SUPPLY / RETURN / EXHAUST / SUP / RET / EXH / S / R
            // "SUPPLY" or "EXHAUST" alone ("ELEC-SUPPLY") is not read as a duct: it needs a duct
            // context or a duct abbreviation next to it. A lone S or R only counts after CHW.
            string upper = text.ToUpperInvariant();
            bool water = false;
            bool ductContext = ductTag;
            bool ductAbbr = false;
            bool supply = false;
            bool ret = false;
            bool exhaust = false;
            bool singleS = false;
            bool singleR = false;

            if (SaPattern.IsMatch(upper)) { ductAbbr = true; supply = true; }
            if (RaPattern.IsMatch(upper)) { ductAbbr = true; ret = true; }
            if (EaPattern.IsMatch(upper)) { ductAbbr = true; exhaust = true; }

            foreach (string token in Tokens(upper))
            {
                switch (token)
                {
                    case "CHWS":
                    case "CWS":
                    case "CHS":
                        water = true;
                        supply = true;
                        break;
                    case "CHWR":
                    case "CWR":
                    case "CHR":
                        water = true;
                        ret = true;
                        break;
                    case "CHW":
                    case "CHILLED":
                    case "CHILLER":
                    case "CHILL":
                    case "HYDRONIC":
                        water = true;
                        break;
                    case "SAD":
                    case "SA":
                        ductAbbr = true;
                        supply = true;
                        break;
                    case "RAD":
                    case "RA":
                        ductAbbr = true;
                        ret = true;
                        break;
                    case "EAD":
                    case "EA":
                        ductAbbr = true;
                        exhaust = true;
                        break;
                    case "DUCT":
                    case "DUCTS":
                    case "DUCTWORK":
                    case "HVAC":
                    case "MECH":
                    case "MECHANICAL":
                    case "AIR":
                    case "H-V":
                        ductContext = true;
                        break;
                    case "SUPPLY":
                    case "SUP":
                        supply = true;
                        break;
                    case "RETURN":
                    case "RET":
                        ret = true;
                        break;
                    case "EXHAUST":
                    case "EXH":
                        exhaust = true;
                        break;
                    case "S":
                        singleS = true;
                        break;
                    case "R":
                        singleR = true;
                        break;
                    default:
                        // Glued forms: "CHWSUP", "CHWRET", "DUCTSUP", "HVACSUP".
                        if (token.StartsWith("CHW", StringComparison.Ordinal))
                        {
                            water = true;
                            if (token.Contains("SUP")) { supply = true; }
                            else if (token.Contains("RET")) { ret = true; }
                        }
                        else if (token.StartsWith("HVAC", StringComparison.Ordinal) || token.StartsWith("DUCT", StringComparison.Ordinal))
                        {
                            ductContext = true;
                            if (token.Contains("EXH")) { exhaust = true; }
                            else if (token.Contains("RET")) { ret = true; }
                            else if (token.Contains("SUP")) { supply = true; }
                        }
                        break;
                }
            }

            // "CHW-S" / "CHW-R": a lone S or R only counts next to a water token ("H-P-CHW-R").
            if (water)
            {
                if (singleS && !singleR) { supply = true; }
                if (singleR && !singleS) { ret = true; }
            }

            if (water && ductAbbr)
            {
                // "CHW-SAD" says two different things: leave it unmapped.
                return false;
            }

            if (water)
            {
                if (exhaust || (supply && ret))
                {
                    return false;
                }
                if (ret) { system = TraceSystem.ChwReturn; return true; }
                if (supply) { system = TraceSystem.ChwSupply; return true; }
                return false;
            }

            if (!ductAbbr && !ductContext)
            {
                // "ELEC-SUPPLY", "WATER-RETURN": a side word with nothing that says it is HVAC.
                return false;
            }
            if (supply && ret) { return false; }
            if (exhaust && supply) { return false; }
            if (exhaust && ret) { return false; }
            if (exhaust) { system = TraceSystem.DuctExhaust; return true; }
            if (ret) { system = TraceSystem.DuctReturn; return true; }
            if (supply) { system = TraceSystem.DuctSupply; return true; }
            return false;
        }

        private static List<string> Tokens(string upper)
        {
            List<string> tokens = new List<string>();
            int start = -1;
            for (int i = 0; i <= upper.Length; i++)
            {
                bool alnum = i < upper.Length && char.IsLetterOrDigit(upper[i]);
                if (alnum && start < 0)
                {
                    start = i;
                }
                else if (!alnum && start >= 0)
                {
                    tokens.Add(upper.Substring(start, i - start));
                    start = -1;
                }
            }
            return tokens;
        }

        // ------------------------------------------------------------------ tag-driven layer hints

        /// <summary>
        /// Finds layers the rules do not cover that have a size tag naming a system lying next to
        /// their curves, so the trace can include them and the tag pass can decide per run. Uses
        /// tags.maxDistanceMm (not maxLeaderMm) so a tag on another part of the plan cannot pull a
        /// background layer in.
        /// </summary>
        public static Dictionary<string, LayerHint> HintLayers(
            ScanResult scan,
            LabelSet labels,
            CadImportInfo import,
            FlowTraceConfig config,
            LayerMatcher matcher)
        {
            Dictionary<string, LayerHint> hints = new Dictionary<string, LayerHint>(StringComparer.OrdinalIgnoreCase);
            if (scan == null || scan.Curves == null || scan.Curves.Count == 0
                || labels == null || labels.Items == null || labels.Items.Count == 0)
            {
                return hints;
            }
            if (matcher == null)
            {
                matcher = new LayerMatcher(config);
            }

            bool guessNames = config != null && config.Detection != null
                && config.Detection.Enabled && config.Detection.GuessLayersFromName;

            // Layers worth a second look: not ignored by a rule, not traced by a rule, not already
            // guessed from the name (the name guess is applied directly in the trace).
            HashSet<string> layerNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (scan.Layers != null)
            {
                foreach (LayerStat stat in scan.Layers)
                {
                    if (stat != null && !string.IsNullOrWhiteSpace(stat.Name))
                    {
                        layerNames.Add(stat.Name);
                    }
                }
            }
            if (layerNames.Count == 0)
            {
                foreach (CadCurve curve in scan.Curves)
                {
                    if (curve != null && !string.IsNullOrWhiteSpace(curve.Layer))
                    {
                        layerNames.Add(curve.Layer);
                    }
                }
            }

            HashSet<string> candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string layerName in layerNames)
            {
                LayerMatch match = matcher.Match(layerName);
                if (match.Ignored || TraceSystems.IsTraceable(match.System))
                {
                    continue;
                }
                TraceSystem guess;
                if (guessNames && TryFromLayerName(layerName, out guess))
                {
                    continue;
                }
                candidates.Add(layerName);
            }
            if (candidates.Count == 0)
            {
                return hints;
            }

            double maxDistance = config == null || config.Tags == null ? 500 : config.Tags.MaxDistanceMm;
            if (maxDistance <= 0)
            {
                maxDistance = 500;
            }
            double limitFeet = TracePoint.MmToFeet(maxDistance);

            // Curve boxes per candidate layer, so a far-away tag is rejected before any distance work.
            Dictionary<string, List<CurveBox>> boxes = new Dictionary<string, List<CurveBox>>(StringComparer.OrdinalIgnoreCase);
            foreach (CadCurve curve in scan.Curves)
            {
                if (curve == null || curve.Points == null || curve.Points.Count < 2 || string.IsNullOrEmpty(curve.Layer)
                    || !candidates.Contains(curve.Layer))
                {
                    continue;
                }
                List<CurveBox> list;
                if (!boxes.TryGetValue(curve.Layer, out list))
                {
                    list = new List<CurveBox>();
                    boxes.Add(curve.Layer, list);
                }
                list.Add(new CurveBox(curve));
            }
            if (boxes.Count == 0)
            {
                return hints;
            }

            // The drawing's own placement first, then raw coordinates (identity), matching the two
            // placements a tag pass normally chooses from.
            List<Func<LabelItem, TracePoint>> mappers = new List<Func<LabelItem, TracePoint>>();
            if (import != null && import.Transform != null && !import.Transform.IsIdentity)
            {
                CadTransform transform = import.Transform;
                mappers.Add(delegate(LabelItem label) { return transform.ApplyPlan(label.XMm / 304.8, label.YMm / 304.8); });
            }
            mappers.Add(delegate(LabelItem label)
            {
                return new TracePoint(TracePoint.MmToFeet(label.XMm), TracePoint.MmToFeet(label.YMm), 0);
            });

            Dictionary<string, Dictionary<TraceSystem, int>> votes = new Dictionary<string, Dictionary<TraceSystem, int>>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> evidence = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (LabelItem item in labels.Items)
            {
                if (item == null || !item.HasText)
                {
                    continue;
                }
                TraceSystem tagSystem;
                if (!TryFromTagText(item.Text, out tagSystem))
                {
                    continue;
                }
                foreach (Func<LabelItem, TracePoint> mapper in mappers)
                {
                    TracePoint point = mapper(item);
                    foreach (KeyValuePair<string, List<CurveBox>> layer in boxes)
                    {
                        List<CurveBox> list = layer.Value;
                        for (int i = 0; i < list.Count; i++)
                        {
                            if (!list[i].Near(point, limitFeet))
                            {
                                continue;
                            }
                            if (!list[i].WithinDistance(point, limitFeet))
                            {
                                continue;
                            }
                            Dictionary<TraceSystem, int> tally;
                            if (!votes.TryGetValue(layer.Key, out tally))
                            {
                                tally = new Dictionary<TraceSystem, int>();
                                votes.Add(layer.Key, tally);
                            }
                            int current;
                            tally.TryGetValue(tagSystem, out current);
                            tally[tagSystem] = current + 1;
                            if (!evidence.ContainsKey(layer.Key))
                            {
                                evidence.Add(layer.Key, item.Text ?? "");
                            }
                            break;
                        }
                    }
                }
            }

            foreach (KeyValuePair<string, Dictionary<TraceSystem, int>> pair in votes)
            {
                TraceSystem best = TraceSystem.Unknown;
                int bestCount = 0;
                int total = 0;
                bool ambiguous = false;
                foreach (KeyValuePair<TraceSystem, int> vote in pair.Value)
                {
                    total += vote.Value;
                    if (vote.Value > bestCount)
                    {
                        best = vote.Key;
                        bestCount = vote.Value;
                        ambiguous = false;
                    }
                    else if (vote.Value == bestCount && vote.Key != best)
                    {
                        ambiguous = true;
                    }
                }
                if (ambiguous || bestCount == 0 || total == 0 || (double)bestCount / total < 0.6)
                {
                    continue;
                }
                string label;
                evidence.TryGetValue(pair.Key, out label);
                hints[pair.Key] = new LayerHint
                {
                    Layer = pair.Key,
                    System = best,
                    Evidence = label ?? "",
                    Labels = bestCount,
                    Nearby = bestCount
                };
            }
            return hints;
        }

        // ------------------------------------------------------------------ after the tag pass

        /// <summary>
        /// Brings the trace up to date after tags may have named systems: levels and elevation use
        /// the resolved system, runs that stayed unmapped are dropped again (they were only traced
        /// as candidates for tag detection), and the layer list reports what was detected.
        /// </summary>
        public static void FinalizeAfterTags(TraceOutcome outcome, FlowTraceConfig config)
        {
            if (outcome == null || outcome.Segments == null)
            {
                return;
            }

            List<CadSegment> kept = new List<CadSegment>(outcome.Segments.Count);
            foreach (CadSegment segment in outcome.Segments)
            {
                if (segment == null)
                {
                    continue;
                }
                if (!TraceSystems.IsTraceable(segment.System))
                {
                    // A candidate layer that no tag resolved: it produces nothing, as before.
                    continue;
                }
                if (segment.HasFlag(SegmentFlags.SystemHinted) && !segment.HasFlag(SegmentFlags.SystemFromTag))
                {
                    // Traced only so a tag naming a system could land on it, and none did.
                    continue;
                }

                if (segment.HasFlag(SegmentFlags.SystemFromTag))
                {
                    RemoveFlag(segment, SegmentFlags.SystemGuessed);
                    RemoveFlag(segment, SegmentFlags.LayerUnmapped);
                    if (segment.State == SegmentStates.Excluded)
                    {
                        segment.State = SegmentStates.Pending;
                    }
                    if (!string.IsNullOrEmpty(outcome.LevelName) && config != null)
                    {
                        SystemProfile profile = config.ProfileFor(segment.System);
                        segment.ZMm = outcome.LevelElevationMm + profile.ElevationMm;
                    }
                    segment.SourceId = RunCleaner.BuildSourceId(segment);
                    if (segment.Confidence < 0.5 && segment.Confidence >= 0.35)
                    {
                        // The layer had no rule, but the drawing's own tag named it: raise it to the
                        // buildable floor so a tag-named layer is not skipped as low confidence.
                        segment.Confidence = 0.6;
                        RemoveFlag(segment, SegmentFlags.LowConfidence);
                    }
                }
                else if (string.IsNullOrEmpty(segment.SourceId))
                {
                    segment.SourceId = RunCleaner.BuildSourceId(segment);
                }
                kept.Add(segment);
            }
            outcome.Segments = kept;
            outcome.Layers = MergeLayerStats(outcome.Layers, kept);
        }

        /// <summary>Recomputes the per-layer list from the traced runs, keeping rule matches as they were.</summary>
        public static List<LayerStat> MergeLayerStats(IList<LayerStat> baseLayers, IList<CadSegment> segments)
        {
            List<LayerStat> list = new List<LayerStat>();
            if (baseLayers == null)
            {
                return list;
            }

            Dictionary<string, int> produced = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, Dictionary<TraceSystem, int>> systems = new Dictionary<string, Dictionary<TraceSystem, int>>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> fromTag = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> guessed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (segments != null)
            {
                foreach (CadSegment segment in segments)
                {
                    if (segment == null || string.IsNullOrEmpty(segment.Layer))
                    {
                        continue;
                    }
                    int count;
                    produced.TryGetValue(segment.Layer, out count);
                    produced[segment.Layer] = count + 1;

                    if (TraceSystems.IsTraceable(segment.System))
                    {
                        Dictionary<TraceSystem, int> tally;
                        if (!systems.TryGetValue(segment.Layer, out tally))
                        {
                            tally = new Dictionary<TraceSystem, int>();
                            systems.Add(segment.Layer, tally);
                        }
                        int current;
                        tally.TryGetValue(segment.System, out current);
                        tally[segment.System] = current + 1;
                    }
                    if (segment.HasFlag(SegmentFlags.SystemFromTag))
                    {
                        fromTag.Add(segment.Layer);
                    }
                    if (segment.HasFlag(SegmentFlags.SystemGuessed))
                    {
                        guessed.Add(segment.Layer);
                    }
                }
            }

            foreach (LayerStat stat in baseLayers)
            {
                if (stat == null)
                {
                    continue;
                }
                LayerStat copy = new LayerStat
                {
                    Name = stat.Name,
                    Curves = stat.Curves,
                    StraightSegments = stat.StraightSegments,
                    System = stat.System,
                    MatchedBy = stat.MatchedBy,
                    Confidence = stat.Confidence,
                    Ignored = stat.Ignored
                };
                int count;
                copy.SegmentsProduced = produced.TryGetValue(stat.Name ?? "", out count) ? count : 0;

                if (!copy.Ignored && !TraceSystems.IsTraceable(TraceSystems.Parse(copy.System)))
                {
                    Dictionary<TraceSystem, int> tally;
                    if (stat.Name != null && systems.TryGetValue(stat.Name, out tally) && tally.Count > 0)
                    {
                        TraceSystem best = TraceSystem.Unknown;
                        int bestCount = 0;
                        foreach (KeyValuePair<TraceSystem, int> pair in tally)
                        {
                            if (pair.Value > bestCount)
                            {
                                best = pair.Key;
                                bestCount = pair.Value;
                            }
                        }
                        if (TraceSystems.IsTraceable(best))
                        {
                            copy.System = TraceSystems.ToKey(best);
                            copy.MatchedBy = fromTag.Contains(stat.Name) ? TagMatchedBy : GuessedMatchedBy;
                            copy.Confidence = 0.5;
                        }
                    }
                }
                list.Add(copy);
            }
            return list;
        }

        private static void RemoveFlag(CadSegment segment, string flag)
        {
            if (segment == null || segment.Flags == null)
            {
                return;
            }
            for (int i = segment.Flags.Count - 1; i >= 0; i--)
            {
                if (string.Equals(segment.Flags[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    segment.Flags.RemoveAt(i);
                }
            }
        }

        private sealed class CurveBox
        {
            private readonly CadCurve _curve;
            private readonly double _minX;
            private readonly double _minY;
            private readonly double _maxX;
            private readonly double _maxY;

            public CurveBox(CadCurve curve)
            {
                _curve = curve;
                _minX = double.MaxValue;
                _minY = double.MaxValue;
                _maxX = double.MinValue;
                _maxY = double.MinValue;
                foreach (TracePoint point in curve.Points)
                {
                    if (point.X < _minX) _minX = point.X;
                    if (point.Y < _minY) _minY = point.Y;
                    if (point.X > _maxX) _maxX = point.X;
                    if (point.Y > _maxY) _maxY = point.Y;
                }
            }

            public bool Near(TracePoint point, double limitFeet)
            {
                return point.X >= _minX - limitFeet && point.X <= _maxX + limitFeet
                    && point.Y >= _minY - limitFeet && point.Y <= _maxY + limitFeet;
            }

            public bool WithinDistance(TracePoint point, double limitFeet)
            {
                List<TracePoint> points = _curve.Points;
                for (int i = 0; i + 1 < points.Count; i++)
                {
                    if (GeometryMath.PointToSegmentDistance(point, points[i], points[i + 1]) <= limitFeet)
                    {
                        return true;
                    }
                }
                return points.Count == 1 && points[0].DistanceMm2D(point) <= limitFeet * TracePoint.MmPerFoot;
            }
        }
    }
}
