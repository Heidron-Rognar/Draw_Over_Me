using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.Revit.DB;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Revit
{
    /// <summary>
    /// Applies a traced size to a freshly created duct or pipe.
    /// Parameters are located by their definition name because built-in ids differ per Revit release,
    /// and the candidate names are configurable for non-English Revit installs.
    /// </summary>
    public static class SizeSetter
    {
        private static readonly string[] WidthNames = { "Width", "Duct Width", "Rectangular Width" };
        private static readonly string[] HeightNames = { "Height", "Duct Height", "Rectangular Height" };
        private static readonly string[] DiameterNames = { "Diameter", "Size", "Pipe Diameter", "Round Duct Diameter" };

        public sealed class Result
        {
            public bool Applied;
            public string FailureReason;
            public double? WidthMm;
            public double? HeightMm;
            public double? DiameterMm;
        }

        public static Result Apply(Element element, CadSegment segment)
        {
            Result result = new Result();
            if (element == null || segment == null)
            {
                result.FailureReason = "no element";
                return result;
            }

            try
            {
                if (segment.System.IsPipe())
                {
                    double? diameter = segment.DiameterMm;
                    if (!diameter.HasValue && segment.WidthMm.HasValue)
                    {
                        diameter = segment.WidthMm;
                    }
                    if (!diameter.HasValue)
                    {
                        result.FailureReason = "no diameter traced";
                        return result;
                    }
                    Parameter parameter = Find(element, DiameterNames);
                    if (parameter == null)
                    {
                        result.FailureReason = "no Diameter parameter";
                        return result;
                    }
                    SetMm(parameter, diameter.Value);
                    result.DiameterMm = diameter;
                    result.Applied = true;
                    return result;
                }

                if (segment.IsRound || (!segment.WidthMm.HasValue && segment.DiameterMm.HasValue))
                {
                    double diameter = segment.DiameterMm ?? segment.WidthMm ?? 0;
                    if (diameter <= 0)
                    {
                        result.FailureReason = "no diameter traced";
                        return result;
                    }
                    Parameter parameter = Find(element, DiameterNames);
                    if (parameter == null)
                    {
                        result.FailureReason = "no Diameter parameter";
                        return result;
                    }
                    SetMm(parameter, diameter);
                    result.DiameterMm = diameter;
                    result.Applied = true;
                    return result;
                }

                double? width = segment.WidthMm;
                double? height = segment.HeightMm ?? segment.WidthMm;
                if (!width.HasValue || !height.HasValue)
                {
                    result.FailureReason = "no width/height traced";
                    return result;
                }

                Parameter widthParameter = Find(element, WidthNames);
                Parameter heightParameter = Find(element, HeightNames);
                if (widthParameter == null || heightParameter == null)
                {
                    result.FailureReason = widthParameter == null ? "no Width parameter" : "no Height parameter";
                    return result;
                }

                // Revit requires width >= height for rectangular duct sections.
                double w = Math.Max(width.Value, height.Value);
                double h = Math.Min(width.Value, height.Value);
                SetMm(widthParameter, w);
                SetMm(heightParameter, h);
                result.WidthMm = w;
                result.HeightMm = h;
                result.Applied = true;
                return result;
            }
            catch (Exception ex)
            {
                result.FailureReason = ex.Message;
                result.Applied = false;
                return result;
            }
        }

        private static Parameter Find(Element element, IEnumerable<string> candidateNames)
        {
            foreach (string name in candidateNames)
            {
                foreach (Parameter parameter in element.Parameters)
                {
                    if (parameter == null || parameter.Definition == null)
                    {
                        continue;
                    }
                    if (!string.Equals(parameter.Definition.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (parameter.StorageType != StorageType.Double || parameter.IsReadOnly)
                    {
                        continue;
                    }
                    return parameter;
                }
            }
            return null;
        }

        private static void SetMm(Parameter parameter, double millimetres)
        {
            parameter.Set(TracePoint.MmToFeet(millimetres));
        }

        public static string DescribeSize(CadSegment segment)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0}: {1}", TraceSystems.DisplayName(segment.System), segment.SizeLabel);
        }
    }
}
