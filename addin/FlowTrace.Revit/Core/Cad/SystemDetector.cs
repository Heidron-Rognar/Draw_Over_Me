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

        private static readonly Regex PipeSizeCuePattern = new Regex(
            @"(?:Ø|⌀|ø|∅|Φ|φ|ϕ)\s*\d{2,4}|\b(?:DN|DIA\.?|NB)\s*\d{2,4}|\d{2,4}\s*(?:mm)?\s*(?:Ø|⌀|ø|∅|Φ|φ|ϕ|dia\.?|diameter)|(?:CHWP[SR]?|CHW[SR]P|CHW-?P|CHW-?[SR]|CHWS|CHWR|CHW)\s*[-:.]?\s*\(?\s*\d{2,4}\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Regex GluedDuctTokenPattern = new Regex(
            @"^(?<abbr>SAD|RAD|EAD|SA|RA|EA)\d",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>Name-only heuristic. True only when the name clearly says one system.</summary>
        public static bool TryFromLayerName(string layer, out TraceSystem system)
        {
            bool sideAssumed;
            return TryDetect(layer, false, false, out system, out sideAssumed);
        }

        /// <summary>Reads a system out of a size tag's text ("SAD 450 x 200", "CHWP 400 dia", "DN150 CHWS").</summary>
        public static bool TryFromTagText(string text, out TraceSystem system)
        {
            bool sideAssumed;
            return TryFromTagText(text, out system, out sideAssumed);
        }

        /// <summary>
        /// Reads a system out of a size tag's text. Sets <paramref name="sideAssumed"/> true when a
        /// CHW/CHWP pipe tag had a size but no supply/return marker (defaults to ChwSupply so the
        /// pipe can still be drawn and flagged honestly).
        /// </summary>
        public static bool TryFromTagText(string text, out TraceSystem system, out bool sideAssumed)
        {
            // A tag that carries a rectangular size is a duct tag, so "SUPPLY" / "EXHAUST" on it
            // (without the word "duct") is a duct side. A layer name gets no such benefit.
            bool ductTag = !string.IsNullOrWhiteSpace(text) && RectSizePattern.IsMatch(text);
            bool pipeSize = !string.IsNullOrWhiteSpace(text) && PipeSizeCuePattern.IsMatch(text);
            return TryDetect(text, ductTag, pipeSize, out system, out sideAssumed);
        }

        private static bool TryDetect(string text, bool ductTag, bool allowChwDefault, out TraceSystem system, out bool sideAssumed)
        {
            system = TraceSystem.Unknown;
            sideAssumed = false;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            // Names and tags are read as upper-case tokens. A token only says something about the
            // system when it is unambiguous on its own:
            //   water     CHW / CHWP / CHWS / CHWR / CHILLED / HYDRONIC / CWS / CWR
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
                    case "CHWPS":
                    case "CHWSP":
                    case "CWS":
                    case "CHS":
                        water = true;
                        supply = true;
                        break;
                    case "CHWR":
                    case "CHWPR":
                    case "CHWRP":
                    case "CWR":
                    case "CHR":
                        water = true;
                        ret = true;
                        break;
                    case "CHWP":
                    case "CHWPIPE":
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
                        // Glued forms: "CHWSUP", "CHWRET", "CHWP400", "CHWS150", "SAD450X200", "DUCTSUP".
                        if (token.StartsWith("CHW", StringComparison.Ordinal))
                        {
                            water = true;
                            if (token.Contains("SUP") || token.StartsWith("CHWPS", StringComparison.Ordinal)
                                || token.StartsWith("CHWSP", StringComparison.Ordinal)
                                || token.StartsWith("CHWS", StringComparison.Ordinal))
                            {
                                supply = true;
                            }
                            else if (token.Contains("RET") || token.StartsWith("CHWPR", StringComparison.Ordinal)
                                || token.StartsWith("CHWRP", StringComparison.Ordinal)
                                || token.StartsWith("CHWR", StringComparison.Ordinal))
                            {
                                ret = true;
                            }
                        }
                        else if (token.StartsWith("HVAC", StringComparison.Ordinal) || token.StartsWith("DUCT", StringComparison.Ordinal))
                        {
                            ductContext = true;
                            if (token.Contains("EXH")) { exhaust = true; }
                            else if (token.Contains("RET")) { ret = true; }
                            else if (token.Contains("SUP")) { supply = true; }
                        }
                        else
                        {
                            Match glued = GluedDuctTokenPattern.Match(token);
                            if (glued.Success)
                            {
                                string abbr = glued.Groups["abbr"].Value;
                                // SAD450X200 / RAD600X300 / EAD300X200 always count; short SA/RA/EA
                                // only count when the tag also carries a duct/pipe size cue so SA1 stays ignored.
                                if (abbr.Length == 3 || ductTag || allowChwDefault)
                                {
                                    ductAbbr = true;
                                    if (abbr == "SAD" || abbr == "SA") supply = true;
                                    else if (abbr == "RAD" || abbr == "RA") ret = true;
                                    else if (abbr == "EAD" || abbr == "EA") exhaust = true;
                                }
                            }
                        }
                        break;
                }
            }

            // "CHW-S" / "CHW-R" / "CHWP(S)" / "CHWP(R)": a lone S or R only counts next to a water token.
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
                if (allowChwDefault)
                {
                    // "CHWP 400 dia" / "CHWP Ø400" names a chilled-water pipe and its size without
                    // saying supply or return: default to ChwSupply and flag it clearly.
                    system = TraceSystem.ChwSupply;
                    sideAssumed = true;
                    return true;
                }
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

        // ------------------------------------------------------------------ geometry-first propagation & fallback

        /// <summary>
        /// Propagates tag-resolved system and size along connected untagged continuations of the
        /// same geometry kind (paired edges of matching width, or collinear / unbranched single lines).
        /// Crossings are never joined, directly tagged runs are never overwritten, and conflicting
        /// incoming propagations are refused. Every propagated run carries 'propagated from tagged run'.
        /// </summary>
        public static int PropagateTagsAlongRuns(IList<CadSegment> segments, FlowTraceConfig config, TagMatchSummary summary)
        {
            if (segments == null || segments.Count == 0 || config == null || config.Detection == null
                || !config.Detection.Enabled || !config.Detection.PropagateTagsAlongRuns)
            {
                return 0;
            }

            int maxHops = config.Detection.MaxPropagationHops;
            if (maxHops <= 0)
            {
                return 0;
            }

            double snapMm = Math.Max(25.0, config.Tolerances == null ? 25.0 : config.Tolerances.SnapToleranceMm);
            double cellSizeFeet = TracePoint.MmToFeet(Math.Max(snapMm * 2.0, 10.0));
            double snapFeet = TracePoint.MmToFeet(snapMm);
            double collinearDeg = Math.Max(5.0, config.Tolerances == null ? 1.5 : config.Tolerances.CollinearAngleDeg);

            // Map every segment endpoint to a shared node id so touching runs share a node.
            List<TracePoint> nodePoints = new List<TracePoint>();
            Dictionary<long, List<int>> cells = new Dictionary<long, List<int>>();
            List<List<int>> nodeSegments = new List<List<int>>();
            int[] startNode = new int[segments.Count];
            int[] endNode = new int[segments.Count];

            for (int i = 0; i < segments.Count; i++)
            {
                CadSegment seg = segments[i];
                if (seg == null)
                {
                    startNode[i] = -1;
                    endNode[i] = -1;
                    continue;
                }
                int a = GetOrAddNode(seg.Start, nodePoints, cells, nodeSegments, cellSizeFeet, snapFeet);
                int b = GetOrAddNode(seg.End, nodePoints, cells, nodeSegments, cellSizeFeet, snapFeet);
                startNode[i] = a;
                endNode[i] = b;
                nodeSegments[a].Add(i);
                if (b != a)
                {
                    nodeSegments[b].Add(i);
                }
            }

            // Initial frontier: runs directly tagged with both system and size.
            List<int> frontier = new List<int>();
            bool[] locked = new bool[segments.Count];
            for (int i = 0; i < segments.Count; i++)
            {
                CadSegment seg = segments[i];
                if (seg == null)
                {
                    locked[i] = true;
                    continue;
                }
                bool tagged = (seg.HasFlag(SegmentFlags.SystemFromTag) || seg.SizeSource == SizeSources.Tag)
                    && TraceSystems.IsTraceable(seg.System) && seg.HasSize;
                if (tagged)
                {
                    locked[i] = true;
                    frontier.Add(i);
                }
            }

            int propagated = 0;
            for (int hop = 0; hop < maxHops && frontier.Count > 0; hop++)
            {
                Dictionary<int, CadSegment> proposal = new Dictionary<int, CadSegment>();
                HashSet<int> contested = new HashSet<int>();

                foreach (int srcIndex in frontier)
                {
                    CadSegment src = segments[srcIndex];
                    if (src == null)
                    {
                        continue;
                    }
                    int[] endpoints = startNode[srcIndex] == endNode[srcIndex]
                        ? new[] { startNode[srcIndex] }
                        : new[] { startNode[srcIndex], endNode[srcIndex] };

                    foreach (int node in endpoints)
                    {
                        if (node < 0)
                        {
                            continue;
                        }
                        List<int> neighbors = nodeSegments[node];
                        int degree = neighbors.Count;
                        if (degree < 2)
                        {
                            continue;
                        }

                        TracePoint srcAway = node == startNode[srcIndex]
                            ? GeometryMath.Direction(src.Start, src.End)
                            : GeometryMath.Direction(src.End, src.Start);

                        foreach (int nbIndex in neighbors)
                        {
                            if (nbIndex == srcIndex || locked[nbIndex] || contested.Contains(nbIndex))
                            {
                                continue;
                            }
                            CadSegment nb = segments[nbIndex];
                            if (nb == null || TraceSystems.IsTraceable(nb.System))
                            {
                                continue;
                            }
                            if (!string.Equals(nb.Origin ?? "", src.Origin ?? "", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            if (!CanPropagate(src, nb, srcAway, node == startNode[nbIndex], degree, collinearDeg))
                            {
                                continue;
                            }

                            CadSegment existing;
                            if (proposal.TryGetValue(nbIndex, out existing))
                            {
                                if (existing.System != src.System || !SameNominalSize(existing, src))
                                {
                                    contested.Add(nbIndex);
                                    proposal.Remove(nbIndex);
                                }
                            }
                            else
                            {
                                proposal[nbIndex] = src;
                            }
                        }
                    }
                }

                List<int> nextFrontier = new List<int>();
                foreach (KeyValuePair<int, CadSegment> pair in proposal)
                {
                    int targetIndex = pair.Key;
                    CadSegment src = pair.Value;
                    CadSegment target = segments[targetIndex];
                    target.System = src.System;
                    target.Shape = src.Shape;
                    target.WidthMm = src.WidthMm;
                    target.HeightMm = src.HeightMm;
                    target.DiameterMm = src.DiameterMm;
                    target.SizeText = src.SizeText;
                    target.SizeSource = SizeSources.Tag;
                    target.Confidence = Math.Min(src.Confidence > 0 ? src.Confidence : 0.85, 0.72);
                    RemoveFlag(target, SegmentFlags.SizeUnknown);
                    RemoveFlag(target, SegmentFlags.LayerUnmapped);
                    RemoveFlag(target, SegmentFlags.SystemGuessed);
                    RemoveFlag(target, SegmentFlags.SystemHinted);
                    target.AddFlag(SegmentFlags.TagPropagated);
                    if (src.HasFlag(SegmentFlags.ChwSideAssumed))
                    {
                        target.AddFlag(SegmentFlags.ChwSideAssumed);
                    }
                    if (target.State == SegmentStates.Excluded)
                    {
                        target.State = SegmentStates.Pending;
                    }
                    locked[targetIndex] = true;
                    nextFrontier.Add(targetIndex);
                    propagated++;
                }

                frontier = nextFrontier;
            }

            if (summary != null)
            {
                summary.Propagated += propagated;
                if (propagated > 0)
                {
                    summary.Notes.Add(string.Format(
                        CultureInfo.InvariantCulture,
                        "Propagated system and size from tagged runs onto {0} connected run(s) (flagged 'propagated from tagged run').",
                        propagated));
                }
            }
            return propagated;
        }

        private static bool CanPropagate(
            CadSegment src,
            CadSegment nb,
            TracePoint srcAway,
            bool nbStartsAtNode,
            int degree,
            double collinearDeg)
        {
            if (nb.IsArchBackground)
            {
                // Never propagate a duct/CHW tag into a hatched wall, column, or halftone background run.
                return false;
            }
            if (DwgCompanionEngine.AreSemanticsConflicting(src, nb))
            {
                // Distinct DWG linetype (CONTINUOUS vs DASHED/HIDDEN) or active ACI color: do not
                // bleed a tag across parallel or touching supply/return runs.
                return false;
            }

            TracePoint nbAway = nbStartsAtNode
                ? GeometryMath.Direction(nb.Start, nb.End)
                : GeometryMath.Direction(nb.End, nb.Start);
            double angle = GeometryMath.AngleDeg(srcAway, nbAway);
            bool collinear = Math.Abs(180.0 - angle) <= collinearDeg;

            if (string.Equals(src.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase))
            {
                // Paired-edge duct/pipe: require the neighbor's measured width to match the tagged
                // run so propagation never jumps onto a wall or a totally different duct branch.
                if (!nb.WidthMm.HasValue || nb.WidthMm.Value <= 0)
                {
                    return false;
                }
                double nw = nb.WidthMm.Value;
                bool match = false;
                if (src.WidthMm.HasValue && Math.Abs(nw - src.WidthMm.Value) <= Math.Max(45.0, src.WidthMm.Value * 0.20))
                {
                    match = true;
                }
                // Match HeightMm ONLY when collinear (e.g. a duct rolling into side-view elevation),
                // never on a perpendicular crossing where a 200 mm wall meets a 450 x 200 duct!
                if (!match && collinear && src.HeightMm.HasValue && Math.Abs(nw - src.HeightMm.Value) <= Math.Max(30.0, src.HeightMm.Value * 0.12))
                {
                    match = true;
                }
                if (!match && src.DiameterMm.HasValue && Math.Abs(nw - src.DiameterMm.Value) <= Math.Max(45.0, src.DiameterMm.Value * 0.20))
                {
                    match = true;
                }
                if (!match)
                {
                    return false;
                }
                return degree <= 4;
            }

            // Single-line run (pipe or schematic duct): be strict so we never bleed into walls/grids
            // that merely touch a pipe endpoint on layer 0.
            if (collinear)
            {
                return true;
            }
            if (degree == 2)
            {
                return true;
            }
            bool sameNonZeroLayer = !string.IsNullOrWhiteSpace(src.Layer)
                && !string.Equals(src.Layer, "0", StringComparison.OrdinalIgnoreCase)
                && string.Equals(src.Layer, nb.Layer, StringComparison.OrdinalIgnoreCase);
            return sameNonZeroLayer && degree <= 3;
        }

        private static bool SameNominalSize(CadSegment a, CadSegment b)
        {
            if (a.DiameterMm.HasValue && b.DiameterMm.HasValue)
            {
                return Math.Abs(a.DiameterMm.Value - b.DiameterMm.Value) <= 10.0;
            }
            if (a.WidthMm.HasValue && b.WidthMm.HasValue && a.HeightMm.HasValue && b.HeightMm.HasValue)
            {
                return Math.Abs(a.WidthMm.Value - b.WidthMm.Value) <= 10.0
                    && Math.Abs(a.HeightMm.Value - b.HeightMm.Value) <= 10.0;
            }
            return a.HasSize == b.HasSize;
        }

        private static int GetOrAddNode(
            TracePoint point,
            List<TracePoint> points,
            Dictionary<long, List<int>> cells,
            List<List<int>> nodeSegments,
            double cellSizeFeet,
            double snapFeet)
        {
            long cx = (long)Math.Floor(point.X / cellSizeFeet);
            long cy = (long)Math.Floor(point.Y / cellSizeFeet);
            double snapMm = snapFeet * TracePoint.MmPerFoot;
            for (long dx = -1; dx <= 1; dx++)
            {
                for (long dy = -1; dy <= 1; dy++)
                {
                    List<int> bucket;
                    if (!cells.TryGetValue(NodeCellKey(cx + dx, cy + dy), out bucket))
                    {
                        continue;
                    }
                    foreach (int idx in bucket)
                    {
                        if (points[idx].DistanceMm2D(point) <= snapMm)
                        {
                            return idx;
                        }
                    }
                }
            }
            int id = points.Count;
            points.Add(point);
            nodeSegments.Add(new List<int>());
            long key = NodeCellKey(cx, cy);
            List<int> list;
            if (!cells.TryGetValue(key, out list))
            {
                list = new List<int>();
                cells.Add(key, list);
            }
            list.Add(id);
            return id;
        }

        private static long NodeCellKey(long cx, long cy)
        {
            return (cx * 73856093L) ^ (cy * 19349663L);
        }

        /// <summary>
        /// Secondary layer fallback for geometry-first tracing: any run NOT resolved by a drawing
        /// tag or propagation checks the layer rules, then unambiguous layer names. Remaining
        /// untagged background geometry (walls, grids, etc.) is dropped when RequireTagOrRule is on.
        /// </summary>
        public static void ApplySecondaryLayerRules(
            TraceOutcome outcome,
            LayerMatcher matcher,
            FlowTraceConfig config,
            TagMatchSummary summary)
        {
            if (outcome == null || outcome.Segments == null)
            {
                return;
            }
            if (matcher == null)
            {
                matcher = new LayerMatcher(config);
            }

            bool guessNames = config != null && config.Detection != null
                && config.Detection.Enabled && config.Detection.GuessLayersFromName;
            bool requireTagOrRule = config == null || config.Detection == null || config.Detection.RequireTagOrRule;

            int droppedPairs = 0;
            int droppedLines = 0;
            int resolvedByRule = 0;
            int resolvedByGuess = 0;

            // Detect layers that clearly use double-line paired ducts so untagged leftover edge
            // lines ("borders") on those layers are never promoted into thin duct runs by layer fallback.
            Dictionary<string, int> layerPaired = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, int> layerSingle = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (CadSegment seg in outcome.Segments)
            {
                if (seg == null)
                {
                    continue;
                }
                string lKey = seg.Layer ?? "";
                if (string.Equals(seg.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase))
                {
                    int c;
                    layerPaired.TryGetValue(lKey, out c);
                    layerPaired[lKey] = c + 1;
                }
                else
                {
                    int c;
                    layerSingle.TryGetValue(lKey, out c);
                    layerSingle[lKey] = c + 1;
                }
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
                    // Skip hatched walls/columns, gray-halftone architectural background, and orphan
                    // duct border edges unless an explicit drawing tag or leader arrow confirmed them.
                    if (segment.IsArchBackground
                        || (!string.Equals(segment.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase)
                            && segment.HasFlag(SegmentFlags.NoMatingEdge)))
                    {
                        if (string.Equals(segment.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase))
                        {
                            droppedPairs++;
                        }
                        else
                        {
                            droppedLines++;
                        }
                        continue;
                    }
                    int pCount = 0;
                    int sCount = 0;
                    layerPaired.TryGetValue(segment.Layer ?? "", out pCount);
                    layerSingle.TryGetValue(segment.Layer ?? "", out sCount);
                    bool isPairedDuctLayer = pCount > 0 && pCount >= sCount * 0.5;
                    bool isSingleLine = !string.Equals(segment.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase);

                    LayerMatch match = matcher.Match(segment.Layer);
                    if (!match.Ignored && TraceSystems.IsTraceable(match.System))
                    {
                        if (!(isPairedDuctLayer && isSingleLine && match.System.IsDuct()))
                        {
                            segment.System = match.System;
                            segment.Confidence = Math.Max(segment.Confidence, match.Confidence > 0 ? match.Confidence : 0.85);
                            if (!segment.HasSize)
                            {
                                ApplySecondaryLayerSize(segment, match.FixedSize);
                            }
                            resolvedByRule++;
                        }
                    }
                    else if (guessNames && !match.Ignored)
                    {
                        TraceSystem guess;
                        if (TryFromLayerName(segment.Layer, out guess) && TraceSystems.IsTraceable(guess)
                            && !(isPairedDuctLayer && isSingleLine && guess.IsDuct()))
                        {
                            segment.System = guess;
                            segment.Confidence = Math.Min(segment.Confidence > 0 ? segment.Confidence : 0.65, 0.65);
                            segment.AddFlag(SegmentFlags.SystemGuessed);
                            if (!segment.HasSize)
                            {
                                ApplySecondaryLayerSize(segment, null);
                            }
                            resolvedByGuess++;
                        }
                    }
                }

                if (!TraceSystems.IsTraceable(segment.System))
                {
                    if (requireTagOrRule)
                    {
                        if (string.Equals(segment.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase))
                        {
                            droppedPairs++;
                        }
                        else
                        {
                            droppedLines++;
                        }
                        continue;
                    }
                    segment.State = SegmentStates.Excluded;
                    segment.AddFlag(SegmentFlags.LayerUnmapped);
                }

                kept.Add(segment);
            }

            outcome.Segments = kept;
            if (summary != null)
            {
                summary.UntaggedPairsDropped = droppedPairs;
                summary.UntaggedLinesDropped = droppedLines;
            }
            if (droppedPairs > 0 || droppedLines > 0)
            {
                outcome.Notes.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "Geometry-first: skipped {0} untagged paired run(s) and {1} untagged line(s) with no matching tag or layer rule.",
                    droppedPairs, droppedLines));
            }
            if (resolvedByRule > 0 || resolvedByGuess > 0)
            {
                outcome.Notes.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "Secondary layer fallback resolved {0} run(s) from layer rules and {1} from layer names.",
                    resolvedByRule, resolvedByGuess));
            }
        }

        private static void ApplySecondaryLayerSize(CadSegment segment, string fixedSize)
        {
            string text = string.IsNullOrWhiteSpace(fixedSize) ? segment.Layer : fixedSize;
            string source = string.IsNullOrWhiteSpace(fixedSize) ? SizeSources.Layer : SizeSources.Rule;
            SizeParser.SizeResult size = SizeParser.Parse(text, segment.System.IsPipe());
            if (size.IsEmpty)
            {
                return;
            }
            if (string.Equals(segment.Origin, "paired-edges", StringComparison.OrdinalIgnoreCase) && segment.WidthMm.HasValue && !segment.System.IsPipe())
            {
                if (size.WidthMm.HasValue && Math.Abs(size.WidthMm.Value - segment.WidthMm.Value) > 60
                    && (!size.HeightMm.HasValue || Math.Abs(size.HeightMm.Value - segment.WidthMm.Value) > 60))
                {
                    segment.AddFlag(SegmentFlags.SizeConflict);
                    segment.SizeText = "paired edges (" + size.WidthMm.Value + "x" + (size.HeightMm ?? 0) + " on layer)";
                }
                if (size.HeightMm.HasValue && !segment.HeightMm.HasValue)
                {
                    segment.HeightMm = size.HeightMm;
                }
                return;
            }
            SizeParser.Apply(segment, size);
            if (segment.HasSize)
            {
                segment.SizeSource = source;
            }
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
                    if (segment.HasFlag(SegmentFlags.SystemFromTag) || segment.HasFlag(SegmentFlags.TagPropagated))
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
