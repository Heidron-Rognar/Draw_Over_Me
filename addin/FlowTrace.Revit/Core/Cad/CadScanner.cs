using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using FlowTrace.Core.Config;
using FlowTrace.Core.Model;
using FlowTrace.Core.Revit;

namespace FlowTrace.Core.Cad
{
    /// <summary>
    /// Read-only inspection of imported / linked CAD. No transactions, no document changes.
    /// Geometry arrives in Revit internal units (feet) already scaled by the import transform,
    /// so we never apply a unit factor here - only report the transform scale when it is not 1.
    /// </summary>
    public static class CadScanner
    {
        private const int MaxCurves = 400000;
        private const int MaxGeometryDepth = 6;

        public static ScanResult Scan(Document doc, FlowTraceConfig config)
        {
            if (doc == null)
            {
                throw new ArgumentNullException("doc");
            }
            if (config == null)
            {
                config = new FlowTraceConfig();
                config.Normalize();
            }

            LayerMatcher matcher = new LayerMatcher(config);
            ScanResult result = new ScanResult
            {
                DocumentPath = doc.PathName,
                DocumentTitle = doc.Title,
                RevitVersion = doc.Application.VersionNumber,
                ViewName = doc.ActiveView == null ? "" : doc.ActiveView.Name,
                ScannedUtc = DateTime.UtcNow.ToString("o")
            };

            IList<Element> imports = new FilteredElementCollector(doc)
                .OfClass(typeof(ImportInstance))
                .ToElements();

            if (imports.Count == 0)
            {
                result.Warnings.Add("No imported or linked CAD found in this model. Import or link the DWG first, then scan again.");
                return result;
            }

            Options options = BuildOptions();

            foreach (Element element in imports)
            {
                ImportInstance import = element as ImportInstance;
                if (import == null)
                {
                    continue;
                }

                CadImportInfo info = new CadImportInfo
                {
                    ElementId = Ids.ToInt(import.Id),
                    Name = SafeName(import),
                    CategoryName = import.Category == null ? "" : import.Category.Name,
                    IsLinked = import.IsLinked,
                    IsPinned = import.Pinned,
                    LevelName = ResolveLevelName(doc, import),
                    LevelId = Ids.ToInt(import.LevelId),
                    ViewName = ResolveOwnerViewName(doc, import),
                    ScaleFactor = 1,
                    SourcePath = ResolveSourcePath(import)
                };

                // The CAD -> project placement. ImportInstance.GetTransform() is the documented source;
                // it is what lets size tags read from the drawing file land on the right runs.
                try
                {
                    info.Transform = ToCadTransform(import.GetTransform());
                }
                catch (Exception)
                {
                    info.Transform = CadTransform.Identity();
                }

                GeometryElement geometry = null;
                try
                {
                    geometry = import.get_Geometry(options);
                }
                catch (Exception)
                {
                    geometry = null;
                }

                if (geometry == null || IsEmpty(geometry))
                {
                    info.GeometryMissing = true;
                    info.Note = "No geometry returned - the CAD file may be unloaded, purged, or hidden in the active view.";
                    result.Warnings.Add("Import '" + info.Name + "': no geometry available.");
                    result.Imports.Add(info);
                    continue;
                }

                List<CadCurve> curves = new List<CadCurve>();
                CollectFromGeometry(doc, geometry, info, config, curves, 0, result);
                info.CurveCount = curves.Count;

                if (curves.Count == 0)
                {
                    info.Note = "Geometry found but no usable curves (only points/faces).";
                    result.Warnings.Add("Import '" + info.Name + "': no curves found.");
                }
                if (Math.Abs(info.ScaleFactor - 1.0) > 0.001)
                {
                    result.Warnings.Add(string.Format(
                        "Import '{0}' has a scale factor of {1:0.####}. Sizes traced from it will be scaled by the CAD, verify against the sheet.",
                        info.Name, info.ScaleFactor));
                }

                result.Curves.AddRange(curves);
                result.Imports.Add(info);

                if (result.Curves.Count >= MaxCurves)
                {
                    result.Warnings.Add("Stopped at " + MaxCurves + " curves. Split the CAD into smaller imports for a complete trace.");
                    break;
                }
            }

            result.Layers = SummarizeLayers(result.Curves, matcher);
            return result;
        }

        private static Options BuildOptions()
        {
            // Never assign both DetailLevel and View to the same Options. The View setter throws
            // InvalidOperationException("DetailLevel is already set when DetailLevel is set
            // view-specific geometry can't be extracted.") as soon as DetailLevel has a value, and
            // that aborted every scan on a plan view. Imported CAD is model geometry rather than
            // view-specific geometry, so DetailLevel alone is the correct choice - and Fine keeps
            // arcs and block geometry from being flattened for display.
            Options options = new Options();
            options.ComputeReferences = false;
            options.IncludeNonVisibleObjects = false;
            options.DetailLevel = ViewDetailLevel.Fine;
            return options;
        }

        private static bool IsEmpty(GeometryElement geometry)
        {
            foreach (GeometryObject obj in geometry)
            {
                if (obj != null)
                {
                    return false;
                }
            }
            return true;
        }

        private static void CollectFromGeometry(
            Document doc,
            GeometryElement geometry,
            CadImportInfo info,
            FlowTraceConfig config,
            List<CadCurve> curves,
            int depth,
            ScanResult result)
        {
            if (geometry == null || depth > MaxGeometryDepth || curves.Count >= MaxCurves)
            {
                return;
            }

            foreach (GeometryObject obj in geometry)
            {
                if (obj == null)
                {
                    continue;
                }

                GeometryInstance instance = obj as GeometryInstance;
                if (instance != null)
                {
                    info.NestedInstanceCount++;
                    double scale = BasisLength(instance.Transform);
                    if (scale > 0 && Math.Abs(scale - 1.0) > 0.0001)
                    {
                        info.ScaleFactor = scale;
                    }
                    if (depth == 0 && instance.Transform != null && info.Transform != null && info.Transform.IsIdentity)
                    {
                        // Fallback for the rare import whose own transform is identity but whose
                        // geometry instance carries a scale/rotation.
                        info.Transform = ToCadTransform(instance.Transform);
                    }
                    if (!config.Geometry.IncludeNestedBlocks)
                    {
                        continue;
                    }
                    GeometryElement nested = null;
                    try
                    {
                        // GetInstanceGeometry() already applies the instance transform: project coordinates.
                        nested = instance.GetInstanceGeometry();
                    }
                    catch (Exception)
                    {
                        nested = null;
                    }
                    if (nested != null)
                    {
                        CollectFromGeometry(doc, nested, info, config, curves, depth + 1, result);
                    }
                    continue;
                }

                Curve curve = obj as Curve;
                if (curve != null)
                {
                    CadCurve cadCurve = ToCadCurve(doc, curve, info, config);
                    if (cadCurve != null)
                    {
                        curves.Add(cadCurve);
                    }
                    continue;
                }

                PolyLine polyLine = obj as PolyLine;
                if (polyLine != null)
                {
                    CadCurve cadCurve = ToCadCurve(doc, polyLine, info, config);
                    if (cadCurve != null)
                    {
                        curves.Add(cadCurve);
                    }
                }
            }
        }

        private static CadTransform ToCadTransform(Transform transform)
        {
            if (transform == null)
            {
                return CadTransform.Identity();
            }
            try
            {
                XYZ x = transform.BasisX;
                XYZ y = transform.BasisY;
                XYZ z = transform.BasisZ;
                XYZ o = transform.Origin;
                return CadTransform.FromBasis(x.X, x.Y, x.Z, y.X, y.Y, y.Z, z.X, z.Y, z.Z, o.X, o.Y, o.Z);
            }
            catch (Exception)
            {
                return CadTransform.Identity();
            }
        }

        /// <summary>Linked CAD keeps a file reference; embedded imports usually do not.</summary>
        private static string ResolveSourcePath(ImportInstance import)
        {
            try
            {
                if (!import.IsLinked)
                {
                    return "";
                }
                ExternalFileReference reference = import.GetExternalFileReference();
                if (reference == null)
                {
                    return "";
                }
                ModelPath modelPath = reference.GetAbsolutePath();
                if (modelPath == null)
                {
                    return "";
                }
                return ModelPathUtils.ConvertModelPathToUserVisiblePath(modelPath) ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        private static double BasisLength(Transform transform)
        {
            if (transform == null)
            {
                return 1;
            }
            try
            {
                return transform.BasisX.GetLength();
            }
            catch (Exception)
            {
                return 1;
            }
        }

        private static CadCurve ToCadCurve(Document doc, Curve curve, CadImportInfo info, FlowTraceConfig config)
        {
            List<TracePoint> points = new List<TracePoint>();
            try
            {
                if (curve is Line)
                {
                    points.Add(ToTracePoint(curve.GetEndPoint(0)));
                    points.Add(ToTracePoint(curve.GetEndPoint(1)));
                }
                else
                {
                    IList<XYZ> tessellated = curve.Tessellate();
                    foreach (XYZ xyz in tessellated)
                    {
                        points.Add(ToTracePoint(xyz));
                    }
                }
            }
            catch (Exception)
            {
                return null;
            }
            return FinishCurve(doc, points, curve.GraphicsStyleId, "curve", info, config);
        }

        private static CadCurve ToCadCurve(Document doc, PolyLine polyLine, CadImportInfo info, FlowTraceConfig config)
        {
            List<TracePoint> points = new List<TracePoint>();
            try
            {
                IList<XYZ> coordinates = polyLine.GetCoordinates();
                foreach (XYZ xyz in coordinates)
                {
                    points.Add(ToTracePoint(xyz));
                }
            }
            catch (Exception)
            {
                return null;
            }
            return FinishCurve(doc, points, polyLine.GraphicsStyleId, "polyline", info, config);
        }

        private static CadCurve FinishCurve(
            Document doc,
            List<TracePoint> points,
            ElementId styleId,
            string kind,
            CadImportInfo info,
            FlowTraceConfig config)
        {
            if (points == null || points.Count < 2)
            {
                return null;
            }
            // Drop consecutive duplicate points (CAD often repeats vertices).
            List<TracePoint> cleaned = new List<TracePoint>(points.Count);
            foreach (TracePoint point in points)
            {
                if (cleaned.Count == 0 || cleaned[cleaned.Count - 1].DistanceMm2D(point) > 0.5)
                {
                    cleaned.Add(point);
                }
            }
            if (cleaned.Count < 2)
            {
                return null;
            }

            return new CadCurve
            {
                Layer = LayerNameResolver.Resolve(doc, styleId, config.Geometry.UnknownLayerName),
                Points = cleaned,
                Kind = kind,
                ImportName = info.Name,
                ImportId = info.ElementId
            };
        }

        private static TracePoint ToTracePoint(XYZ xyz)
        {
            return new TracePoint(xyz.X, xyz.Y, xyz.Z);
        }

        private static List<LayerStat> SummarizeLayers(List<CadCurve> curves, LayerMatcher matcher)
        {
            Dictionary<string, LayerStat> stats = new Dictionary<string, LayerStat>(StringComparer.OrdinalIgnoreCase);
            foreach (CadCurve curve in curves)
            {
                LayerStat stat;
                if (!stats.TryGetValue(curve.Layer, out stat))
                {
                    LayerMatch match = matcher.Match(curve.Layer);
                    stat = new LayerStat
                    {
                        Name = curve.Layer,
                        System = TraceSystems.ToKey(match.System),
                        MatchedBy = match.MatchedBy,
                        Confidence = match.Confidence,
                        Ignored = match.Ignored
                    };
                    stats.Add(curve.Layer, stat);
                }
                stat.Curves++;
                stat.StraightSegments += curve.StraightSegmentCount;
            }

            List<LayerStat> list = new List<LayerStat>(stats.Values);
            list.Sort(delegate(LayerStat a, LayerStat b) { return b.Curves.CompareTo(a.Curves); });
            return list;
        }

        private static string SafeName(Element element)
        {
            try
            {
                if (!string.IsNullOrEmpty(element.Name))
                {
                    return element.Name;
                }
                Category category = element.Category;
                return category == null ? "ImportInstance" : category.Name;
            }
            catch (Exception)
            {
                return "ImportInstance";
            }
        }

        private static string ResolveLevelName(Document doc, ImportInstance import)
        {
            try
            {
                if (import.LevelId != null && import.LevelId != ElementId.InvalidElementId)
                {
                    Level level = doc.GetElement(import.LevelId) as Level;
                    if (level != null)
                    {
                        return level.Name;
                    }
                }
            }
            catch (Exception)
            {
                // ignore - level is optional metadata
            }
            return "";
        }

        private static string ResolveOwnerViewName(Document doc, ImportInstance import)
        {
            try
            {
                if (import.OwnerViewId != null && import.OwnerViewId != ElementId.InvalidElementId)
                {
                    Element view = doc.GetElement(import.OwnerViewId);
                    if (view != null)
                    {
                        return view.Name;
                    }
                }
            }
            catch (Exception)
            {
                // ignore
            }
            return "";
        }
    }

    /// <summary>Imported CAD layers surface as sub-categories of the import's graphics style.</summary>
    public static class LayerNameResolver
    {
        public static string Resolve(Document doc, ElementId styleId, string fallback)
        {
            string name = fallback ?? "<no layer>";
            if (doc == null || styleId == null || styleId == ElementId.InvalidElementId)
            {
                return name;
            }
            try
            {
                Element style = doc.GetElement(styleId);
                GraphicsStyle graphicsStyle = style as GraphicsStyle;
                if (graphicsStyle != null)
                {
                    Category category = graphicsStyle.GraphicsStyleCategory;
                    if (category != null && !string.IsNullOrWhiteSpace(category.Name))
                    {
                        return category.Name.Trim();
                    }
                    if (!string.IsNullOrWhiteSpace(graphicsStyle.Name))
                    {
                        return graphicsStyle.Name.Trim();
                    }
                }
                if (style != null && !string.IsNullOrWhiteSpace(style.Name))
                {
                    return style.Name.Trim();
                }
            }
            catch (Exception)
            {
                // fall through to the fallback label
            }
            return name;
        }
    }
}
