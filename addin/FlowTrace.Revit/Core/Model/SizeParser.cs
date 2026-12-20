using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Model
{
    /// <summary>
    /// Pulls duct/pipe sizes out of CAD layer names or size label text.
    /// Deliberately conservative: when nothing matches we return "no size" instead of guessing.
    /// </summary>
    public static class SizeParser
    {
        // 600x400 / 600 X 400 / 600*400 / 600×400
        private static readonly Regex RectPattern = new Regex(
            @"(?<w>\d{2,4})\s*[xX×*]\s*(?<h>\d{2,4})",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // Ø150 / ∅400 / Φ400 / DN150 / DIA 400 / NB150 / D150 / 400 dia / 400 mm dia / 400Ø / 400 diameter
        // Negative lookbehind on D/DN/DIA/NB prevents matching the D of "SAD 450" as a diameter.
        private static readonly Regex DiaPattern = new Regex(
            @"(?:Ø|⌀|ø|∅|Φ|φ|ϕ)\s*(?<d>\d{2,4})|(?<![A-Za-z])(?:DN|DIA\.?|NB)\s*(?<d>\d{2,4})|(?<![A-Za-z])D(?<d>\d{2,4})(?![A-Za-z0-9])|(?<d>\d{2,4})\s*(?:mm)?\s*(?:Ø|⌀|ø|∅|Φ|φ|ϕ|dia\.?|diameter)(?![A-Za-z])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        // CHW / CHWP tags carry a pipe context even when written as "CHWP 400" without "dia" or Ø.
        private static readonly Regex PipeTagHintPattern = new Regex(
            @"(?<![A-Za-z])(?:CHWP[SR]?|CHW[SR]P|CHW-?P(?:-[SR]|\([SR]\))?|CHW-?[SR]|CHWS|CHWR|CHW|CWS|CWR)(?![A-Za-z])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        // Glued prefixes directly before a size ("SAD450x200", "CHWP400", "CHWPØ400", "CHWS150").
        private static readonly Regex GluedSystemPrefixPattern = new Regex(
            @"(?<![A-Za-z])(?:CHWP[SR]?|CHW[SR]P|CHWS|CHWR|CHW|SAD|RAD|EAD)(?=(?:\d|Ø|⌀|ø|∅|Φ|φ|ϕ|DN|DIA))",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        // Bare number, only trusted when the whole token is a size (e.g. layer "…-150").
        private static readonly Regex BarePattern = new Regex(
            @"(?:^|[^0-9])(?<d>\d{2,4})(?:$|[^0-9])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex UnicodeEscapePattern = new Regex(
            @"\\[uU]\+([0-9A-Fa-f]{4})",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // Unmistakably architectural / structural / site / annotation words that appear next to
        // AxB or mm numbers ("DOOR 900x2100", "BEAM 300x600", "200 THK WALL", "CHB 150", "FFL +3.200")
        // so non-HVAC labels never turn into fake duct or CHWP tags.
        private static readonly Regex NonHvacTagPattern = new Regex(
            @"(?<![A-Za-z])(?:DOOR|DOORS|WINDOW|WINDOWS|GLAZ|GLAZING|LOUVER\s*DOOR|WALL|WALLS|CHB|CMU|CONC|CONCRETE|RC\s*WALL|GYPSUM|DRYWALL|PARTITION|BEAM|BEAMS|COLUMN|COLUMNS|COLS?|SLAB|FOOTING|FOUNDATION|STAIR|STAIRS|RAMP|THK|THICK|THICKNESS|FFL|SFL|SSL|TOS|TOC|BOS|BOC|SQM|SQ\.?\s*M|ROOM|OFFICE|TOILET|LOBBY|CORRIDOR|STORAGE|BALCONY|SCALE|ELEV\.?|GRID|FINISH|CEILING|CLG)(?![A-Za-z])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Regex HvacKeepTagPattern = new Regex(
            @"(?<![A-Za-z])(?:CHWP[SR]?|CHW[SR]P|CHW-?[PRS]|CHWS|CHWR|CHW|CWS|CWR|SAD|RAD|EAD|HVAC|DUCT|DUCTS|SUPPLY|RETURN|EXHAUST)(?![A-Za-z])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// <summary>
        /// True when a label clearly describes architectural/structural/annotation elements (door,
        /// window, wall thickness, beam, column, slab, room area) and carries NO HVAC system token.
        /// </summary>
        public static bool IsNonHvacTag(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }
            if (HvacKeepTagPattern.IsMatch(text))
            {
                return false;
            }
            return NonHvacTagPattern.IsMatch(text);
        }

        public sealed class SizeResult
        {
            public double? WidthMm;
            public double? HeightMm;
            public double? DiameterMm;
            public string Text;
            public DuctShape Shape;

            /// <summary>The text contained an "AxB" shape hint.</summary>
            public bool RectHint;

            /// <summary>The text contained Ø / DN / DIA.</summary>
            public bool DiameterHint;

            public bool IsEmpty
            {
                get
                {
                    return !WidthMm.HasValue && !DiameterMm.HasValue;
                }
            }
        }

        /// <summary>Parses a size from free text. Duct sizes win over diameters ("CHW 150" is a pipe).</summary>
        public static SizeResult Parse(string text, bool prefersDiameter)
        {
            SizeResult result = new SizeResult { Text = text };
            if (string.IsNullOrWhiteSpace(text))
            {
                return result;
            }

            Match rect = RectPattern.Match(text);
            if (rect.Success && !prefersDiameter)
            {
                double w;
                double h;
                if (TryParseMm(rect.Groups["w"].Value, out w) && TryParseMm(rect.Groups["h"].Value, out h))
                {
                    // Normalise so width >= height (that is how Revit orders rectangular ducts).
                    result.WidthMm = Math.Max(w, h);
                    result.HeightMm = Math.Min(w, h);
                    result.Shape = DuctShape.Rectangular;
                    result.RectHint = true;
                    return result;
                }
            }

            Match dia = DiaPattern.Match(text);
            if (dia.Success)
            {
                double d;
                if (TryParseMm(dia.Groups["d"].Value, out d))
                {
                    result.DiameterMm = d;
                    result.Shape = DuctShape.Round;
                    result.DiameterHint = true;
                    return result;
                }
            }

            if (prefersDiameter)
            {
                // A bare number is a diameter, but never when the text is an "AxB" size: that is a
                // rectangular duct tag on a pipe run, and the caller must refuse it, not read "600".
                Match bare = rect.Success ? Match.Empty : BarePattern.Match(text);
                double d;
                if (bare.Success && TryParseMm(bare.Groups["d"].Value, out d))
                {
                    result.DiameterMm = d;
                    result.Shape = DuctShape.Round;
                    return result;
                }
            }
            else if (rect.Success)
            {
                // Tolerate rectangular duct text on a pipe-preferred layer: still a duct size.
                double w;
                double h;
                if (TryParseMm(rect.Groups["w"].Value, out w) && TryParseMm(rect.Groups["h"].Value, out h))
                {
                    result.WidthMm = Math.Max(w, h);
                    result.HeightMm = Math.Min(w, h);
                    result.Shape = DuctShape.Rectangular;
                }
            }

            return result;
        }

        /// <summary>
        /// Parses a size tag. Tags are noisier than layer names ("600W x 400H SUPPLY", "SAD 450 x 200",
        /// "CHWP 400 dia", "CHWP Ø400", "DN150 CHWS"), so the cleanup is more aggressive before falling
        /// back to the shared parser.
        /// </summary>
        public static SizeResult ParseTag(string text, bool prefersDiameter)
        {
            SizeResult result = new SizeResult { Text = text };
            if (string.IsNullOrWhiteSpace(text))
            {
                return result;
            }

            // Decode AutoCAD escapes that can arrive via CSV or raw plain text.
            string cleaned = DecodeUnicodeEscapes(text)
                .Replace("%%c", "Ø").Replace("%%C", "Ø");

            if (IsNonHvacTag(cleaned))
            {
                return result;
            }

            bool pipeHint = PipeTagHintPattern.IsMatch(cleaned);
            bool effectivePipe = prefersDiameter || pipeHint;

            cleaned = Regex.Replace(cleaned, @"(?<=\d)\s*(?:mm|MM|Mm)(?![a-zA-Z])", " ");

            // "600W x 400H" / "600 W x 400 H" - W/H are dimension markers, not names.
            cleaned = Regex.Replace(cleaned, @"(?<=\d)\s*[wW]\s*(?=[xX×*])", " ");
            cleaned = Regex.Replace(cleaned, @"(?<=\d)\s*[hH]\b", " ");
            cleaned = Regex.Replace(cleaned, @"(?<=\d)\s*[wW]\b", " ");

            // Strip compound/glued system tokens ("CHWP400", "CHWP(S)", "SAD450x200", "CHW-R").
            cleaned = GluedSystemPrefixPattern.Replace(cleaned, " ");
            cleaned = Regex.Replace(cleaned, @"\bchw-?p?\([sr]\)", " ", RegexOptions.IgnoreCase);
            cleaned = Regex.Replace(cleaned,
                @"\b(?:chwp-?s|chwp-?r|chw-?ps|chw-?pr|chw-?sp|chw-?rp|chw-?p|chw-?s|chw-?r|chwps|chwpr|chwsp|chwrp|chwp|chws|chwr|chw|cws|cwr)\b",
                " ", RegexOptions.IgnoreCase);
            cleaned = Regex.Replace(cleaned,
                @"\b(?:supply|return|exhaust|sup|ret|exh|s\/a|r\/a|e\/a|sad|rad|ead|sa|ra|ea|duct|ducts|pipe|piping|chilled|water)\b",
                " ", RegexOptions.IgnoreCase);

            // Unwrap parentheses around sizes such as "CHWP (400 dia)" or "SAD (450 x 200)".
            cleaned = cleaned.Replace('(', ' ').Replace(')', ' ');

            SizeResult direct = Parse(cleaned, effectivePipe);
            if (!direct.IsEmpty)
            {
                direct.Text = text;
                if (pipeHint && direct.DiameterMm.HasValue && !direct.RectHint)
                {
                    direct.DiameterHint = true;
                }
                return direct;
            }

            // Last resort: one or two numbers in the label, but only when the label is *just* numbers.
            // "ROOM 101", "FCU-03" and "LEVEL 2" are labels, not sizes, and must never become a duct size.
            if (Regex.IsMatch(cleaned, "[A-Za-z]"))
            {
                return result;
            }

            List<double> numbers = new List<double>();
            foreach (Match match in Regex.Matches(cleaned, @"\d{2,4}"))
            {
                double value;
                if (TryParseMm(match.Value, out value))
                {
                    numbers.Add(value);
                }
            }

            if (numbers.Count >= 2 && !effectivePipe)
            {
                result.WidthMm = Math.Max(numbers[0], numbers[1]);
                result.HeightMm = Math.Min(numbers[0], numbers[1]);
                result.Shape = DuctShape.Rectangular;
                result.RectHint = true;
                return result;
            }
            if (numbers.Count == 1)
            {
                result.DiameterMm = numbers[0];
                result.Shape = DuctShape.Round;
                result.DiameterHint = true;
            }
            return result;
        }

        private static string DecodeUnicodeEscapes(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf("\\U+", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return text;
            }
            return UnicodeEscapePattern.Replace(text, delegate(Match match)
            {
                int code;
                if (int.TryParse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                {
                    return ((char)code).ToString();
                }
                return match.Value;
            });
        }

        private static bool TryParseMm(string raw, out double mm)
        {
            mm = 0;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }
            double value;
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                return false;
            }
            // Inches-ish values below 60 are almost certainly not mm sizes in metric HVAC drawings.
            if (value < 15 || value > 5000)
            {
                return false;
            }
            mm = value;
            return true;
        }

        /// <summary>Applies a parsed size to a segment, respecting the segment system.</summary>
        public static void Apply(CadSegment segment, SizeResult size)
        {
            if (segment == null || size == null || size.IsEmpty)
            {
                return;
            }
            segment.SizeText = size.Text;
            if (segment.System.IsPipe())
            {
                segment.Shape = DuctShape.Round;
                segment.DiameterMm = size.DiameterMm ?? size.WidthMm;
                segment.WidthMm = null;
                segment.HeightMm = null;
                return;
            }
            if (size.WidthMm.HasValue && size.HeightMm.HasValue)
            {
                // A square tag ("350x350") is a square duct, not a round one: only a diameter hint
                // (Ø / DN / DIA, or a bare single number) means round. Two equal dimensions written
                // as "AxB" are how square ducts are tagged on an MEP plan.
                bool round = !size.RectHint && size.WidthMm.Value - size.HeightMm.Value < 1;
                segment.Shape = round ? DuctShape.Round : DuctShape.Rectangular;
                if (round)
                {
                    segment.DiameterMm = size.WidthMm;
                    segment.WidthMm = null;
                    segment.HeightMm = null;
                }
                else
                {
                    segment.WidthMm = size.WidthMm;
                    segment.HeightMm = size.HeightMm;
                    segment.DiameterMm = null;
                }
                return;
            }
            if (size.DiameterMm.HasValue)
            {
                segment.Shape = DuctShape.Round;
                segment.DiameterMm = size.DiameterMm;
                segment.WidthMm = null;
                segment.HeightMm = null;
            }
        }
    }
}
