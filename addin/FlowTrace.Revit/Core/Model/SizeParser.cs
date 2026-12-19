using System;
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
                    return result;
                }
            }

            if (prefersDiameter)
            {
                Match bare = BarePattern.Match(text);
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
                segment.Shape = size.WidthMm.Value - size.HeightMm.Value < 1 ? DuctShape.Round : DuctShape.Rectangular;
                if (segment.Shape == DuctShape.Round)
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
