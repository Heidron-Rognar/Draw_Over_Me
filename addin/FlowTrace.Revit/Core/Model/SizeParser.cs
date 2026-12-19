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

        // Ø150 / D150 / DN150 / 150DIA / 150 mm dia
        private static readonly Regex DiaPattern = new Regex(
            @"(?:Ø|⌀|ø|DN|DIA\.?|D)\s*(?<d>\d{2,4})|(?<d>\d{2,4})\s*(?:mm)?\s*(?:Ø|⌀|ø|dia\.?)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        // Bare number, only trusted when the whole token is a size (e.g. layer "…-150").
        private static readonly Regex BarePattern = new Regex(
            @"(?:^|[^0-9])(?<d>\d{2,4})(?:$|[^0-9])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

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
        /// Parses a size tag. Tags are noisier than layer names ("600W x 400H SUPPLY", "DN150 CHWS"),
        /// so the cleanup is more aggressive before falling back to the shared parser.
        /// </summary>
        public static SizeResult ParseTag(string text, bool prefersDiameter)
        {
            SizeResult result = new SizeResult { Text = text };
            if (string.IsNullOrWhiteSpace(text))
            {
                return result;
            }

            string cleaned = Regex.Replace(text, @"(?<=\d)\s*(?:mm|MM|Mm)(?![a-zA-Z])", " ");

            // "600W x 400H" / "600 W x 400 H" - W/H are dimension markers, not names.
            cleaned = Regex.Replace(cleaned, @"(?<=\d)\s*[wW]\s*(?=[xX×*])", " ");
            cleaned = Regex.Replace(cleaned, @"(?<=\d)\s*[hH]\b", " ");
            cleaned = Regex.Replace(cleaned, @"(?<=\d)\s*[wW]\b", " ");
            cleaned = Regex.Replace(cleaned, @"\b(?:supply|return|exhaust|s\/a|r\/a|e\/a|chws|chwr|chw|sad|rad|ead)\b",
                " ", RegexOptions.IgnoreCase);

            SizeResult direct = Parse(cleaned, prefersDiameter);
            if (!direct.IsEmpty)
            {
                direct.Text = text;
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

            if (numbers.Count >= 2)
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
                }
                else
                {
                    segment.WidthMm = size.WidthMm;
                    segment.HeightMm = size.HeightMm;
                }
                return;
            }
            if (size.DiameterMm.HasValue)
            {
                segment.Shape = DuctShape.Round;
                segment.DiameterMm = size.DiameterMm;
            }
        }
    }
}
