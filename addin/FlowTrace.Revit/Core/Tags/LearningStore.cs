using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Tags
{
    /// <summary>Approval/exclusion tally for a single CAD layer or INSERT block name.</summary>
    public sealed class VoteBucket
    {
        public int Approved { get; set; }
        public int Excluded { get; set; }
    }

    /// <summary>
    /// Plain-JSON self-learning memory stored locally per user (%AppData%\FlowTrace\learning.json).
    /// Simple enough for one user today; copy the file to share a team baseline later.
    /// </summary>
    public sealed class LearningMemory
    {
        public int SchemaVersion { get; set; } = 1;
        public string UpdatedUtc { get; set; } = "";
        public int TotalApproved { get; set; }
        public int TotalExcluded { get; set; }
        public Dictionary<string, VoteBucket> Layers { get; set; } = new Dictionary<string, VoteBucket>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, VoteBucket> Blocks { get; set; } = new Dictionary<string, VoteBucket>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, double> FeatureWeights { get; set; } = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        public List<string> RecordedKeys { get; set; } = new List<string>();
    }

    /// <summary>
    /// Offline, pure-C# feedback store and in-drawing self-calibration helper.
    ///  1. Remembers user Approve / Exclude decisions across drawings (layers, custom INSERT blocks,
    ///     and gentle L2-regularized online logistic weights for HvacScore features).
    ///  2. Runs a two-pass style calibration inside each drawing: learns the drafter's layer + color
    ///     + linetype fingerprint from arrow-pinned / tag-confirmed runs, then softly boosts
    ///     matching runs on the same plan.
    /// </summary>
    public static class LearningStore
    {
        private const int MaxRecordedKeys = 5000;
        private const double MaxFeatureWeight = 25.0;
        private const double LearningRate = 0.8;
        private const double L2Decay = 0.02;

        public static string DefaultPath
        {
            get
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(appData, "FlowTrace", "learning.json");
            }
        }

        public static string ResolvePath(string projectFolder = null)
        {
            if (!string.IsNullOrWhiteSpace(projectFolder))
            {
                string shared = Path.Combine(projectFolder, "learning.json");
                if (File.Exists(shared))
                {
                    return shared;
                }
            }
            return DefaultPath;
        }

        public static LearningMemory Load(string projectFolder = null)
        {
            string path = ResolvePath(projectFolder);
            return LoadFromPath(path);
        }

        public static LearningMemory LoadFromPath(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    return new LearningMemory();
                }
                LearningMemory memory = Json.Json.ReadFile<LearningMemory>(path);
                if (memory == null)
                {
                    return new LearningMemory();
                }
                if (memory.Layers == null) memory.Layers = new Dictionary<string, VoteBucket>(StringComparer.OrdinalIgnoreCase);
                if (memory.Blocks == null) memory.Blocks = new Dictionary<string, VoteBucket>(StringComparer.OrdinalIgnoreCase);
                if (memory.FeatureWeights == null) memory.FeatureWeights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                if (memory.RecordedKeys == null) memory.RecordedKeys = new List<string>();
                return memory;
            }
            catch (Exception)
            {
                return new LearningMemory();
            }
        }

        public static bool Save(LearningMemory memory, string path = null)
        {
            if (memory == null)
            {
                return false;
            }
            string target = string.IsNullOrWhiteSpace(path) ? DefaultPath : path;
            try
            {
                string folder = Path.GetDirectoryName(target);
                if (!string.IsNullOrWhiteSpace(folder) && !Directory.Exists(folder))
                {
                    Directory.CreateDirectory(folder);
                }
                memory.UpdatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                string tempPath = target + ".tmp";
                Json.Json.WriteFile(tempPath, memory);
                if (File.Exists(target))
                {
                    File.Delete(target);
                }
                File.Move(tempPath, target);
                return true;
            }
            catch (Exception)
            {
                try
                {
                    Json.Json.WriteFile(target, memory);
                    return true;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        public static bool Reset(string path = null)
        {
            string target = string.IsNullOrWhiteSpace(path) ? DefaultPath : path;
            try
            {
                if (File.Exists(target))
                {
                    File.Delete(target);
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static string Summarize(LearningMemory memory)
        {
            if (memory == null || (memory.TotalApproved == 0 && memory.TotalExcluded == 0))
            {
                return "";
            }
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0} approved, {1} excluded ({2} layer(s), {3} block(s))",
                memory.TotalApproved, memory.TotalExcluded, memory.Layers.Count, memory.Blocks.Count);
        }

        /// <summary>
        /// Updates memory from explicit human approved / excluded decisions in a DecisionsFile.
        /// Skips unchanged pending runs and deduplicates by previewId + sourceId + state.
        /// </summary>
        public static int RecordDecisions(LearningMemory memory, PreviewModel preview, DecisionsFile decisions)
        {
            if (memory == null || preview == null || preview.Segments == null || decisions == null || decisions.Decisions == null)
            {
                return 0;
            }

            Dictionary<string, PreviewSegment> bySource = new Dictionary<string, PreviewSegment>(StringComparer.OrdinalIgnoreCase);
            foreach (PreviewSegment seg in preview.Segments)
            {
                if (seg != null && !string.IsNullOrWhiteSpace(seg.SourceId) && !bySource.ContainsKey(seg.SourceId))
                {
                    bySource[seg.SourceId] = seg;
                }
            }

            HashSet<string> seen = new HashSet<string>(memory.RecordedKeys, StringComparer.OrdinalIgnoreCase);
            string previewKey = string.IsNullOrWhiteSpace(decisions.PreviewId)
                ? ((preview.Document == null ? "" : (preview.Document.Title ?? "")) + "@" + (preview.GeneratedUtc ?? ""))
                : decisions.PreviewId;
            int learned = 0;

            foreach (DecisionEntry entry in decisions.Decisions)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.SourceId))
                {
                    continue;
                }
                string state = SegmentStates.Normalize(entry.State);
                if (state != SegmentStates.Approved && state != SegmentStates.Excluded)
                {
                    continue;
                }

                string dedupKey = previewKey + "|" + entry.SourceId + "|" + state;
                if (!seen.Add(dedupKey))
                {
                    continue;
                }

                PreviewSegment seg;
                if (!bySource.TryGetValue(entry.SourceId, out seg))
                {
                    continue;
                }

                bool isApproved = state == SegmentStates.Approved;
                double target = isApproved ? 1.0 : 0.0;
                if (isApproved) memory.TotalApproved++;
                else memory.TotalExcluded++;

                // 1. Layer feedback (never teach on generic layer "0").
                string layerKey = NormalizeKey(seg.Layer);
                if (!string.IsNullOrEmpty(layerKey) && layerKey != "0")
                {
                    VoteBucket bucket = GetBucket(memory.Layers, layerKey);
                    if (isApproved) bucket.Approved++;
                    else bucket.Excluded++;
                }

                // 2. Nearby INSERT block feedback (lets firm-specific custom blocks become anchors).
                if (seg.NearbyBlocks != null)
                {
                    foreach (string rawBlock in seg.NearbyBlocks)
                    {
                        string blockKey = NormalizeKey(rawBlock);
                        if (string.IsNullOrEmpty(blockKey) || blockKey.StartsWith("*U", StringComparison.Ordinal))
                        {
                            continue;
                        }
                        VoteBucket bucket = GetBucket(memory.Blocks, blockKey);
                        if (isApproved) bucket.Approved++;
                        else bucket.Excluded++;
                    }
                }

                // 3. Online L2-regularized logistic step on active HvacScore features.
                if (seg.HvacFeatures != null && seg.HvacFeatures.Count > 0)
                {
                    double rawScore = seg.HvacScore >= 0 ? seg.HvacScore : 50.0;
                    double prob = Sigmoid((rawScore - 50.0) / 18.0);
                    double error = target - prob;
                    foreach (string feature in seg.HvacFeatures)
                    {
                        string fKey = NormalizeKey(feature);
                        if (string.IsNullOrEmpty(fKey))
                        {
                            continue;
                        }
                        double current;
                        memory.FeatureWeights.TryGetValue(fKey, out current);
                        double updated = current + LearningRate * error - L2Decay * current;
                        memory.FeatureWeights[fKey] = Clamp(updated, -MaxFeatureWeight, MaxFeatureWeight);
                    }
                }

                memory.RecordedKeys.Add(dedupKey);
                learned++;
            }

            if (memory.RecordedKeys.Count > MaxRecordedKeys)
            {
                memory.RecordedKeys.RemoveRange(0, memory.RecordedKeys.Count - MaxRecordedKeys);
            }
            return learned;
        }

        public static int RecordAndSave(PreviewModel preview, DecisionsFile decisions, string path = null)
        {
            string target = string.IsNullOrWhiteSpace(path) ? DefaultPath : path;
            LearningMemory memory = LoadFromPath(target);
            int learned = RecordDecisions(memory, preview, decisions);
            if (learned > 0)
            {
                Save(memory, target);
            }
            return learned;
        }

        /// <summary>
        /// Gentle layer score adjustment from past approvals/exclusions.
        /// Requires at least 2 votes and >= 70% agreement so a single misclick never fires.
        /// </summary>
        public static int ComputeLayerDelta(LearningMemory memory, string layer)
        {
            if (memory == null) return 0;
            string key = NormalizeKey(layer);
            if (string.IsNullOrEmpty(key) || key == "0") return 0;
            VoteBucket bucket;
            if (!memory.Layers.TryGetValue(key, out bucket)) return 0;
            return VoteDelta(bucket);
        }

        /// <summary>
        /// Gentle INSERT block score adjustment from past approvals/exclusions.
        /// Lets custom firm blocks become HVAC anchors or architectural exclusions over time.
        /// </summary>
        public static int ComputeBlockDelta(LearningMemory memory, string blockName)
        {
            if (memory == null) return 0;
            string key = NormalizeKey(blockName);
            if (string.IsNullOrEmpty(key) || key.StartsWith("*U", StringComparison.Ordinal)) return 0;
            VoteBucket bucket;
            if (!memory.Blocks.TryGetValue(key, out bucket)) return 0;
            return VoteDelta(bucket);
        }

        public static int ComputeFeatureDelta(LearningMemory memory, IEnumerable<string> features)
        {
            if (memory == null || memory.FeatureWeights == null || memory.FeatureWeights.Count == 0 || features == null)
            {
                return 0;
            }
            double sum = 0;
            foreach (string feature in features)
            {
                string key = NormalizeKey(feature);
                double w;
                if (!string.IsNullOrEmpty(key) && memory.FeatureWeights.TryGetValue(key, out w))
                {
                    sum += w;
                }
            }
            return (int)Math.Round(Clamp(sum, -25.0, 25.0));
        }

        /// <summary>
        /// Two-pass in-drawing self-calibration: learns the drafter's (layer, ACI color, linetype)
        /// fingerprint from runs pinned by explicit leader arrows or tags naming a system, then
        /// softly boosts matching non-background runs on the same plan (+10).
        /// </summary>
        public static int CalibrateDrawingStyle(IList<CadSegment> segments)
        {
            if (segments == null || segments.Count == 0)
            {
                return 0;
            }

            Dictionary<string, int> styleHits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (CadSegment seg in segments)
            {
                if (seg == null)
                {
                    continue;
                }
                bool confirmed = seg.HasFlag(SegmentFlags.SizeByLeaderArrow) || seg.HasFlag(SegmentFlags.SystemFromTag);
                if (!confirmed)
                {
                    continue;
                }
                string key = StyleKey(seg);
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }
                int count;
                styleHits.TryGetValue(key, out count);
                styleHits[key] = count + 1;
            }

            int boosted = 0;
            foreach (CadSegment seg in segments)
            {
                if (seg == null || seg.IsArchBackground)
                {
                    continue;
                }
                if (seg.HasFlag(SegmentFlags.SizeByLeaderArrow) || seg.HasFlag(SegmentFlags.SystemFromTag))
                {
                    continue;
                }
                string key = StyleKey(seg);
                int count;
                if (string.IsNullOrEmpty(key) || !styleHits.TryGetValue(key, out count) || count < 2)
                {
                    continue;
                }
                int score = seg.HvacScore >= 0 ? seg.HvacScore : 50;
                score += 10;
                seg.HvacScore = score > 100 ? 100 : (score < 0 ? 0 : score);
                seg.HvacReason = string.IsNullOrEmpty(seg.HvacReason)
                    ? "+10 drawing style match"
                    : seg.HvacReason + " | +10 drawing style match";
                boosted++;
            }
            return boosted;
        }

        private static string StyleKey(CadSegment seg)
        {
            string layer = NormalizeKey(seg.Layer);
            string lt = NormalizeKey(seg.LineTypeName);
            short color = seg.ColorIndex;
            // Skip completely generic layer-0 continuous default runs.
            if ((string.IsNullOrEmpty(layer) || layer == "0") && color <= 0 && (string.IsNullOrEmpty(lt) || lt == "CONTINUOUS" || lt == "BYLAYER"))
            {
                return "";
            }
            return layer + "|" + color.ToString(CultureInfo.InvariantCulture) + "|" + lt;
        }

        private static int VoteDelta(VoteBucket bucket)
        {
            if (bucket == null) return 0;
            int total = bucket.Approved + bucket.Excluded;
            if (total < 2) return 0;
            double ratio = (double)bucket.Approved / total;
            if (ratio >= 0.70)
            {
                double strength = Math.Min(1.0, (double)(bucket.Approved - bucket.Excluded) / 4.0);
                return (int)Math.Round(6.0 + 9.0 * strength); // +6..+15
            }
            if (ratio <= 0.30)
            {
                double strength = Math.Min(1.0, (double)(bucket.Excluded - bucket.Approved) / 4.0);
                return -(int)Math.Round(8.0 + 12.0 * strength); // -8..-20
            }
            return 0;
        }

        private static VoteBucket GetBucket(Dictionary<string, VoteBucket> map, string key)
        {
            VoteBucket bucket;
            if (!map.TryGetValue(key, out bucket))
            {
                bucket = new VoteBucket();
                map[key] = bucket;
            }
            return bucket;
        }

        private static string NormalizeKey(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? "" : value.Trim().ToUpperInvariant();
        }

        private static double Sigmoid(double x)
        {
            if (x >= 20.0) return 1.0;
            if (x <= -20.0) return 0.0;
            return 1.0 / (1.0 + Math.Exp(-x));
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
