using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FlowTrace.Core.Tags
{
    /// <summary>
    /// Reads TEXT / MTEXT / ATTRIB labels out of an ASCII DXF, expanding block references
    /// (duct and pipe size tags are usually a block with an attribute, not loose text).
    /// DXF is used because DWG is binary and the Revit API never exposes imported CAD text.
    /// </summary>
    public static class DxfLabelReader
    {
        public static LabelSet Read(string path, string unitsOverride)
        {
            LabelSet set = new LabelSet { SourceFile = path, Kind = "dxf", Units = LabelUnits.Auto };

            List<Pair> pairs;
            try
            {
                pairs = ReadPairs(path);
            }
            catch (Exception ex)
            {
                set.Warnings.Add("Could not read the DXF: " + ex.Message);
                return set;
            }
            if (pairs.Count == 0)
            {
                set.Warnings.Add("The DXF has no group codes - is it a binary DXF? Save as ASCII DXF.");
                return set;
            }

            int insUnitsCode = 0;
            Dictionary<string, BlockDef> blocks = new Dictionary<string, BlockDef>(StringComparer.OrdinalIgnoreCase);
            List<Entity> entities = new List<Entity>();

            string section = "";
            int index = 0;
            while (index < pairs.Count)
            {
                Pair pair = pairs[index];

                if (pair.Code == 0 && IsType(pair.Value, "SECTION"))
                {
                    index++;
                    if (index < pairs.Count && pairs[index].Code == 2)
                    {
                        section = pairs[index].Value.Trim().ToUpperInvariant();
                        index++;
                    }
                    continue;
                }
                if (pair.Code == 0 && IsType(pair.Value, "ENDSEC"))
                {
                    section = "";
                    index++;
                    continue;
                }
                if (pair.Code == 0 && IsType(pair.Value, "EOF"))
                {
                    break;
                }

                if (section == "HEADER")
                {
                    if (pair.Code == 9 && IsType(pair.Value, "$INSUNITS") && index + 1 < pairs.Count)
                    {
                        insUnitsCode = ToInt(pairs[index + 1].Value);
                    }
                    index++;
                    continue;
                }

                if (section == "BLOCKS" && pair.Code == 0 && IsType(pair.Value, "BLOCK"))
                {
                    index++;
                    BlockDef block = new BlockDef();
                    while (index < pairs.Count && pairs[index].Code != 0)
                    {
                        int code = pairs[index].Code;
                        if (code == 2 || code == 3)
                        {
                            block.Name = pairs[index].Value.Trim();
                        }
                        else if (code == 10)
                        {
                            block.BaseX = ToDouble(pairs[index].Value);
                        }
                        else if (code == 20)
                        {
                            block.BaseY = ToDouble(pairs[index].Value);
                        }
                        index++;
                    }
                    block.Entities = ParseEntities(pairs, ref index, new[] { "ENDBLK", "ENDSEC", "EOF" });
                    if (index < pairs.Count && pairs[index].Code == 0 && IsType(pairs[index].Value, "ENDBLK"))
                    {
                        index++;
                    }
                    if (!string.IsNullOrEmpty(block.Name) && !blocks.ContainsKey(block.Name))
                    {
                        blocks.Add(block.Name, block);
                    }
                    continue;
                }

                if (section == "ENTITIES" && pair.Code == 0)
                {
                    entities.AddRange(ParseEntities(pairs, ref index, new[] { "ENDSEC", "EOF" }));
                    continue;
                }

                index++;
            }

            List<LabelItem> labels = new List<LabelItem>();
            List<CadLeaderPath> leaderPaths = new List<CadLeaderPath>();
            List<CadBlockRef> blockRefs = new List<CadBlockRef>();
            Collect(entities, Xf2.Identity, blocks, labels, leaderPaths, blockRefs, set.Warnings, 0, false);

            string units = LabelUnits.Normalize(unitsOverride);
            if (units == LabelUnits.Auto)
            {
                units = LabelUnits.FromInsUnits(insUnitsCode);
            }
            if (units == LabelUnits.Auto)
            {
                units = "mm";
                set.Warnings.Add("The DXF header has no usable $INSUNITS, so millimetres were assumed. "
                    + "If the tags land in the wrong place, set the label units explicitly.");
            }

            double factor = LabelUnits.ToMillimetres(units);
            foreach (LabelItem label in labels)
            {
                label.XMm *= factor;
                label.YMm *= factor;
                label.HeightMm *= factor;
            }
            foreach (CadLeaderPath leaderPath in leaderPaths)
            {
                foreach (LabelPoint vertex in leaderPath.Vertices)
                {
                    vertex.XMm *= factor;
                    vertex.YMm *= factor;
                }
            }
            foreach (CadBlockRef blockRef in blockRefs)
            {
                blockRef.XMm *= factor;
                blockRef.YMm *= factor;
            }

            set.Units = units;
            set.UnitToMmFactor = factor;
            set.Items = labels;
            set.LeaderPaths = leaderPaths;
            set.BlockRefs = blockRefs;
            DwgCompanionEngine.ResolveClassicLeaders(set);
            if (labels.Count == 0)
            {
                set.Warnings.Add("No text found in the DXF (TEXT, MTEXT or block attributes).");
            }
            return set;
        }

        // ------------------------------------------------------------------ flattening

        private static void Collect(
            List<Entity> entities,
            Xf2 transform,
            Dictionary<string, BlockDef> blocks,
            List<LabelItem> output,
            List<CadLeaderPath> leaderPaths,
            List<CadBlockRef> blockRefs,
            List<string> warnings,
            int depth,
            bool suppressAttDefs)
        {
            if (entities == null || depth > 6)
            {
                return;
            }

            foreach (Entity entity in entities)
            {
                if (IsTextType(entity.Type))
                {
                    if (suppressAttDefs && entity.Type == "ATTDEF")
                    {
                        // The visible value comes from the ATTRIB on the insert.
                        continue;
                    }
                    string text = EntityText(entity);
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        continue;
                    }
                    double x;
                    double y;
                    // Justified TEXT/ATTRIB/ATTDEF are anchored at the alignment point (11/21); left /
                    // baseline text at the insert point (10/20). Same rule as the DWG reader.
                    bool justified = entity.Type != "MTEXT"
                        && (entity.Int(72, 0) != 0 || entity.Int(73, 0) != 0 || entity.Int(74, 0) != 0)
                        && (Math.Abs(entity.Number(11, 0)) > 1e-9 || Math.Abs(entity.Number(21, 0)) > 1e-9);
                    transform.Apply(
                        justified ? entity.Number(11, 0) : entity.Number(10, 0),
                        justified ? entity.Number(21, 0) : entity.Number(20, 0),
                        out x,
                        out y);
                    output.Add(new LabelItem
                    {
                        XMm = x,
                        YMm = y,
                        Text = text.Trim(),
                        HeightMm = entity.Number(40, 0) * transform.Scale,
                        RotationDeg = entity.Number(50, 0) + transform.RotationDeg,
                        Entity = entity.Type,
                        BlockName = ""
                    });
                    continue;
                }

                if (entity.Type == "LEADER")
                {
                    List<string> xs = entity.All(10);
                    List<string> ys = entity.All(20);
                    int count = Math.Min(xs.Count, ys.Count);
                    if (count >= 2 && leaderPaths.Count < 50000)
                    {
                        List<LabelPoint> vertices = new List<LabelPoint>(count);
                        for (int k = 0; k < count; k++)
                        {
                            double vx;
                            double vy;
                            double tx;
                            double ty;
                            if (!double.TryParse(xs[k], NumberStyles.Float, CultureInfo.InvariantCulture, out vx))
                            {
                                continue;
                            }
                            if (!double.TryParse(ys[k], NumberStyles.Float, CultureInfo.InvariantCulture, out vy))
                            {
                                continue;
                            }
                            transform.Apply(vx, vy, out tx, out ty);
                            vertices.Add(new LabelPoint { XMm = tx, YMm = ty, Source = DwgCompanionEngine.AnchorLeader });
                        }
                        if (vertices.Count >= 2)
                        {
                            leaderPaths.Add(new CadLeaderPath
                            {
                                Kind = "LEADER",
                                Layer = (entity.First(8) ?? "").Trim(),
                                Vertices = vertices
                            });
                        }
                    }
                    continue;
                }

                if (entity.Type == "INSERT")
                {
                    string blockName = (entity.First(2) ?? "").Trim();
                    string blockKind = MepTopologyEngine.ClassifyBlockName(blockName);
                    bool captureCustom = !string.IsNullOrWhiteSpace(blockName)
                        && !blockName.StartsWith("*", StringComparison.Ordinal);
                    if ((!string.IsNullOrEmpty(blockKind) || captureCustom) && blockRefs.Count < 50000)
                    {
                        double bx, by;
                        transform.Apply(entity.Number(10, 0), entity.Number(20, 0), out bx, out by);
                        blockRefs.Add(new CadBlockRef
                        {
                            Name = blockName,
                            XMm = bx,
                            YMm = by,
                            Layer = (entity.First(8) ?? "").Trim(),
                            Kind = string.IsNullOrEmpty(blockKind) ? "unknown" : blockKind
                        });
                    }
                    BlockDef block;
                    if (!blocks.TryGetValue(blockName, out block))
                    {
                        if (depth == 0 && !string.IsNullOrEmpty(blockName))
                        {
                            warnings.Add("Block '" + blockName + "' is not defined in the DXF; its tags were skipped.");
                        }
                        continue;
                    }

                    Xf2 insert = Xf2.FromInsert(
                        entity.Number(10, 0),
                        entity.Number(20, 0),
                        entity.Number(50, 0),
                        entity.Number(41, 1),
                        entity.Number(42, 1),
                        block.BaseX,
                        block.BaseY);
                    Xf2 inner = transform.Compose(insert);

                    bool hasAttributes = entity.Children.Count > 0;
                    int before = output.Count;
                    Collect(block.Entities, inner, blocks, output, leaderPaths, blockRefs, warnings, depth + 1, hasAttributes);
                    if (hasAttributes)
                    {
                        // ATTRIB children store their own insertion point (group 10/20) at the level that
                        // owns the INSERT: WCS for a model-space insert, block-local for a nested one.
                        // Applying the insert transform again would move the tag twice.
                        Collect(entity.Children, transform, blocks, output, leaderPaths, blockRefs, warnings, depth + 1, false);
                    }
                    for (int i = before; i < output.Count; i++)
                    {
                        output[i].BlockName = blockName;
                    }
                }
            }
        }

        // ------------------------------------------------------------------ entity parsing

        private static List<Entity> ParseEntities(List<Pair> pairs, ref int index, string[] terminators)
        {
            List<Entity> list = new List<Entity>();
            while (index < pairs.Count)
            {
                Pair pair = pairs[index];
                if (pair.Code != 0)
                {
                    index++;
                    continue;
                }

                string type = pair.Value.Trim().ToUpperInvariant();
                if (Matches(type, terminators))
                {
                    return list;
                }

                index++;
                Entity entity = new Entity { Type = type };
                while (index < pairs.Count && pairs[index].Code != 0)
                {
                    entity.Add(pairs[index].Code, pairs[index].Value);
                    index++;
                }

                // INSERT with attributes follow flag: ATTRIB ... SEQEND
                if (type == "INSERT" && entity.Int(66, 0) == 1)
                {
                    while (index < pairs.Count && pairs[index].Code == 0)
                    {
                        string childType = pairs[index].Value.Trim().ToUpperInvariant();
                        if (childType == "SEQEND")
                        {
                            index++;
                            break;
                        }
                        if (childType != "ATTRIB")
                        {
                            break;
                        }
                        index++;
                        Entity attrib = new Entity { Type = "ATTRIB" };
                        while (index < pairs.Count && pairs[index].Code != 0)
                        {
                            attrib.Add(pairs[index].Code, pairs[index].Value);
                            index++;
                        }
                        entity.Children.Add(attrib);
                    }
                }

                list.Add(entity);
            }
            return list;
        }

        private static bool IsTextType(string type)
        {
            return type == "TEXT" || type == "MTEXT" || type == "ATTRIB" || type == "ATTDEF";
        }

        private static string EntityText(Entity entity)
        {
            if (entity.Type == "MTEXT")
            {
                StringBuilder builder = new StringBuilder();
                foreach (string chunk in entity.All(3))
                {
                    builder.Append(chunk);
                }
                string final = entity.First(1);
                if (!string.IsNullOrEmpty(final))
                {
                    builder.Append(final);
                }
                return CleanMText(builder.ToString());
            }
            return CleanPlainText(entity.First(1) ?? "");
        }

        /// <summary>Strips MTEXT formatting codes. Tags are short, so a simple state machine is enough.</summary>
        public static string CleanMText(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return "";
            }
            StringBuilder builder = new StringBuilder(raw.Length);
            int i = 0;
            while (i < raw.Length)
            {
                char c = raw[i];
                if (c == '\\' && i + 1 < raw.Length)
                {
                    char next = raw[i + 1];
                    if (next == 'P' || next == 'p')
                    {
                        builder.Append(' ');
                        i += 2;
                        continue;
                    }
                    if (next == '~')
                    {
                        builder.Append(' ');
                        i += 2;
                        continue;
                    }
                    if (next == '\\' || next == '{' || next == '}')
                    {
                        builder.Append(next);
                        i += 2;
                        continue;
                    }
                    // AutoCAD Unicode escape such as \U+00D8 (Ø), \U+2205 (∅), \U+2300 (⌀).
                    // Must be decoded before the generic format-code skip so "\U+00D8400" is not dropped.
                    if ((next == 'U' || next == 'u') && i + 6 < raw.Length && raw[i + 2] == '+')
                    {
                        string hex = raw.Substring(i + 3, 4);
                        int code;
                        if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                        {
                            builder.Append((char)code);
                            i += 7;
                            continue;
                        }
                    }
                    // \fArial|b0;  \H2.5x;  \A1;  \C3;  \S1^2;  \pxi-3,l3;
                    i += 2;
                    while (i < raw.Length && raw[i] != ';' && raw[i] != '\\')
                    {
                        i++;
                    }
                    if (i < raw.Length && raw[i] == ';')
                    {
                        i++;
                    }
                    continue;
                }
                if (c == '{' || c == '}')
                {
                    i++;
                    continue;
                }
                builder.Append(c);
                i++;
            }
            return CleanPlainText(builder.ToString()).Trim();
        }

        /// <summary>AutoCAD control codes (%%d degree, %%c diameter, %%p plus/minus) and \U+XXXX escapes.</summary>
        public static string CleanPlainText(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return "";
            }
            string decoded = raw;
            if (decoded.IndexOf("\\U+", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                StringBuilder buffer = new StringBuilder(decoded.Length);
                int i = 0;
                while (i < decoded.Length)
                {
                    if (decoded[i] == '\\' && i + 6 < decoded.Length
                        && (decoded[i + 1] == 'U' || decoded[i + 1] == 'u') && decoded[i + 2] == '+')
                    {
                        int code;
                        if (int.TryParse(decoded.Substring(i + 3, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                        {
                            buffer.Append((char)code);
                            i += 7;
                            continue;
                        }
                    }
                    buffer.Append(decoded[i]);
                    i++;
                }
                decoded = buffer.ToString();
            }
            string text = decoded.Replace("%%d", "°").Replace("%%D", "°")
                .Replace("%%c", "Ø").Replace("%%C", "Ø")
                .Replace("%%p", "±").Replace("%%P", "±")
                .Replace("%%%", "%")
                // Exported DXF stores newline/tab control characters as ^J / ^M / ^I; DWG text uses
                // real line breaks. Collapse both so the same label reads the same from either file.
                .Replace("^J", " ").Replace("^M", " ").Replace("^I", " ")
                .Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
            return text.Trim();
        }

        private static bool IsType(string value, string expected)
        {
            return string.Equals((value ?? "").Trim(), expected, StringComparison.OrdinalIgnoreCase);
        }

        private static bool Matches(string value, string[] set)
        {
            foreach (string candidate in set)
            {
                if (IsType(value, candidate))
                {
                    return true;
                }
            }
            return false;
        }

        // ------------------------------------------------------------------ raw DXF reading

        private static List<Pair> ReadPairs(string path)
        {
            string[] lines = File.ReadAllLines(path, DetectEncoding(path));
            List<Pair> pairs = new List<Pair>(lines.Length / 2 + 2);
            for (int i = 0; i + 1 < lines.Length; i += 2)
            {
                int code;
                if (!int.TryParse(lines[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out code))
                {
                    // Not a group code: stop at the first broken pair rather than shifting everything.
                    break;
                }
                pairs.Add(new Pair { Code = code, Value = lines[i + 1] });
            }
            return pairs;
        }

        /// <summary>DXF from AutoCAD is usually ANSI; from newer tools it is UTF-8. Try UTF-8, fall back to Latin-1.</summary>
        private static Encoding DetectEncoding(string path)
        {
            try
            {
                using (FileStream stream = File.OpenRead(path))
                {
                    UTF8Encoding strict = new UTF8Encoding(false, true);
                    using (StreamReader reader = new StreamReader(stream, strict, true))
                    {
                        reader.ReadToEnd();
                        return Encoding.UTF8;
                    }
                }
            }
            catch (DecoderFallbackException)
            {
                return Encoding.GetEncoding(28591); // ISO-8859-1
            }
        }

        private static double ToDouble(string value)
        {
            double result;
            if (double.TryParse((value ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out result))
            {
                return result;
            }
            return 0;
        }

        private static int ToInt(string value)
        {
            int result;
            if (int.TryParse((value ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
            {
                return result;
            }
            return 0;
        }

        private struct Pair
        {
            public int Code;
            public string Value;
        }

        private sealed class Entity
        {
            public string Type = "";
            private readonly List<KeyValuePair<int, string>> _codes = new List<KeyValuePair<int, string>>();
            public readonly List<Entity> Children = new List<Entity>();

            public void Add(int code, string value)
            {
                _codes.Add(new KeyValuePair<int, string>(code, value));
            }

            public string First(int code)
            {
                foreach (KeyValuePair<int, string> pair in _codes)
                {
                    if (pair.Key == code)
                    {
                        return pair.Value;
                    }
                }
                return null;
            }

            public List<string> All(int code)
            {
                List<string> values = new List<string>();
                foreach (KeyValuePair<int, string> pair in _codes)
                {
                    if (pair.Key == code && pair.Value != null)
                    {
                        values.Add(pair.Value);
                    }
                }
                return values;
            }

            public double Number(int code, double fallback)
            {
                string raw = First(code);
                if (string.IsNullOrWhiteSpace(raw))
                {
                    return fallback;
                }
                double result;
                return double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out result) ? result : fallback;
            }

            public int Int(int code, int fallback)
            {
                string raw = First(code);
                if (string.IsNullOrWhiteSpace(raw))
                {
                    return fallback;
                }
                int result;
                return int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result) ? result : fallback;
            }
        }

        private sealed class BlockDef
        {
            public string Name = "";
            public double BaseX;
            public double BaseY;
            public List<Entity> Entities = new List<Entity>();
        }
    }
}
