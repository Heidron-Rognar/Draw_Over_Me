using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FlowTrace.Core.Tags
{
    /// <summary>
    /// Reads a CSV of labels: X, Y, Text. Works with AutoCAD DATAEXTRACTION output (Text, X, Y),
    /// a hand-made sheet, or anything else that can export three columns. Column order is discovered
    /// from the header, and a headerless x,y,text file is accepted too.
    /// </summary>
    public static class CsvLabelReader
    {
        private static readonly string[] XAliases =
        {
            "x", "xcoord", "xcoordinate", "x-coord", "x_coord", "positionx", "posx", "ptx", "insertx", "easting"
        };

        private static readonly string[] YAliases =
        {
            "y", "ycoord", "ycoordinate", "y-coord", "y_coord", "positiony", "posy", "pty", "inserty", "northing"
        };

        private static readonly string[] TextAliases =
        {
            "text", "textstring", "mtext", "contents", "content", "value", "label", "tag", "size",
            "annotation", "string"
        };

        public static LabelSet Read(string path, string unitsOverride)
        {
            LabelSet set = new LabelSet { SourceFile = path, Kind = "csv", Units = LabelUnits.Auto };

            string content;
            try
            {
                content = File.ReadAllText(path, DetectEncoding(path));
            }
            catch (Exception ex)
            {
                set.Warnings.Add("Could not read the CSV: " + ex.Message);
                return set;
            }
            if (string.IsNullOrWhiteSpace(content))
            {
                set.Warnings.Add("The CSV is empty.");
                return set;
            }

            char delimiter = DetectDelimiter(content);
            List<string[]> rows = ParseRows(content, delimiter);
            if (rows.Count == 0)
            {
                set.Warnings.Add("No rows in the CSV.");
                return set;
            }

            int xColumn = -1;
            int yColumn = -1;
            int textColumn = -1;
            int firstDataRow = 0;

            int headerRow = FindHeaderRow(rows, out xColumn, out yColumn, out textColumn);
            if (headerRow >= 0)
            {
                firstDataRow = headerRow + 1;
                set.Warnings.Add("Using columns " + (xColumn + 1) + " (X), " + (yColumn + 1) + " (Y), " + (textColumn + 1) + " (text).");
            }
            else
            {
                xColumn = 0;
                yColumn = 1;
                textColumn = 2;
                double probe;
                if (rows[0].Length > 1 && !TryNumber(rows[0][xColumn], out probe))
                {
                    firstDataRow = 1;
                }
                set.Warnings.Add("No header found; assuming the first three columns are X, Y, Text.");
            }

            List<LabelItem> items = new List<LabelItem>();
            int skipped = 0;
            for (int r = firstDataRow; r < rows.Count; r++)
            {
                string[] row = rows[r];
                if (row == null || row.Length <= Math.Max(Math.Max(xColumn, yColumn), textColumn))
                {
                    skipped++;
                    continue;
                }
                double x;
                double y;
                if (!TryNumber(row[xColumn], out x) || !TryNumber(row[yColumn], out y))
                {
                    skipped++;
                    continue;
                }
                string text = (row[textColumn] ?? "").Trim();
                if (text.Length == 0)
                {
                    skipped++;
                    continue;
                }
                items.Add(new LabelItem
                {
                    XMm = x,
                    YMm = y,
                    Text = text,
                    Entity = "CSV"
                });
            }

            string units = LabelUnits.Normalize(unitsOverride);
            if (units == LabelUnits.Auto)
            {
                units = "mm";
                set.Warnings.Add("A CSV carries no units. Millimetres are assumed - override the label units if the tags miss.");
            }
            double factor = LabelUnits.ToMillimetres(units);
            foreach (LabelItem item in items)
            {
                item.XMm *= factor;
                item.YMm *= factor;
            }

            set.Units = units;
            set.UnitToMmFactor = factor;
            set.Items = items;
            if (items.Count == 0)
            {
                set.Warnings.Add("No usable rows: need a numeric X, a numeric Y and some text per row.");
            }
            if (skipped > 0)
            {
                set.Warnings.Add(skipped + " row(s) skipped (missing coordinates or text).");
            }
            return set;
        }

        private static int FindHeaderRow(List<string[]> rows, out int xColumn, out int yColumn, out int textColumn)
        {
            xColumn = -1;
            yColumn = -1;
            textColumn = -1;

            int limit = Math.Min(5, rows.Count);
            for (int r = 0; r < limit; r++)
            {
                string[] row = rows[r];
                if (row == null)
                {
                    continue;
                }
                int foundX = IndexOfAlias(row, XAliases);
                int foundY = IndexOfAlias(row, YAliases);
                int foundText = IndexOfAlias(row, TextAliases);
                if (foundX >= 0 && foundY >= 0 && foundText >= 0)
                {
                    xColumn = foundX;
                    yColumn = foundY;
                    textColumn = foundText;
                    return r;
                }
            }
            return -1;
        }

        private static int IndexOfAlias(string[] row, string[] aliases)
        {
            for (int c = 0; c < row.Length; c++)
            {
                string cell = Normalize((row[c] ?? "").Trim());
                foreach (string alias in aliases)
                {
                    if (cell == alias)
                    {
                        return c;
                    }
                }
            }
            return -1;
        }

        private static string Normalize(string value)
        {
            StringBuilder builder = new StringBuilder(value.Length);
            foreach (char c in value.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c))
                {
                    builder.Append(c);
                }
            }
            return builder.ToString();
        }

        private static bool TryNumber(string raw, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }
            string cleaned = raw.Trim().Replace(" ", "").Replace("\u00A0", "");
            if (cleaned.IndexOf(',') >= 0 && cleaned.IndexOf('.') < 0)
            {
                // "12,345" could be thousands - only treat the comma as a decimal when it looks like one.
                string[] parts = cleaned.Split(',');
                if (parts.Length == 2 && parts[1].Length == 3)
                {
                    cleaned = cleaned.Replace(",", "");
                }
                else
                {
                    cleaned = cleaned.Replace(',', '.');
                }
            }
            return double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static char DetectDelimiter(string content)
        {
            int limit = Math.Min(content.Length, 4000);
            string head = content.Substring(0, limit);
            int commas = Count(head, ',');
            int semicolons = Count(head, ';');
            int tabs = Count(head, '\t');
            if (tabs > commas && tabs > semicolons)
            {
                return '\t';
            }
            if (semicolons > commas)
            {
                return ';';
            }
            return ',';
        }

        private static int Count(string text, char needle)
        {
            int count = 0;
            foreach (char c in text)
            {
                if (c == needle)
                {
                    count++;
                }
            }
            return count;
        }

        /// <summary>Small RFC-4180 style parser: quotes, escaped quotes, CRLF and embedded newlines.</summary>
        private static List<string[]> ParseRows(string content, char delimiter)
        {
            List<string[]> rows = new List<string[]>();
            List<string> row = new List<string>();
            StringBuilder cell = new StringBuilder();
            bool inQuotes = false;

            for (int i = 0; i < content.Length; i++)
            {
                char c = content[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < content.Length && content[i + 1] == '"')
                        {
                            cell.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        cell.Append(c);
                    }
                    continue;
                }

                if (c == '"')
                {
                    inQuotes = true;
                    continue;
                }
                if (c == delimiter)
                {
                    row.Add(cell.ToString());
                    cell.Length = 0;
                    continue;
                }
                if (c == '\r')
                {
                    continue;
                }
                if (c == '\n')
                {
                    row.Add(cell.ToString());
                    cell.Length = 0;
                    if (row.Count > 1 || (row.Count == 1 && row[0].Length > 0))
                    {
                        rows.Add(row.ToArray());
                    }
                    row = new List<string>();
                    continue;
                }
                cell.Append(c);
            }

            if (cell.Length > 0 || row.Count > 0)
            {
                row.Add(cell.ToString());
                rows.Add(row.ToArray());
            }
            return rows;
        }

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
                return Encoding.GetEncoding(28591);
            }
        }
    }
}
