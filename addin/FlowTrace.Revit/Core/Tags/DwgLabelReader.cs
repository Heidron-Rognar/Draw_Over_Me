using System;
using System.Collections.Generic;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CSMath;

namespace FlowTrace.Core.Tags
{
    /// <summary>
    /// Reads TEXT / MTEXT / block attributes / multileader text AND pointer geometry (MLEADER
    /// arrow tips, classic LEADER entities, loose short LINE/LWPOLYLINE leaders, and DWG line
    /// linetype/color semantics) straight out of a DWG.
    /// The Revit API never exposes imported CAD text or linetypes, so the drawing file itself is
    /// read with ACadSharp (MIT, pure C#, R14 through AutoCAD 2018+).
    /// </summary>
    public static class DwgLabelReader
    {
        private const int MaxDepth = 6;
        private const int MaxLabels = 200000;
        private const int MaxLeaderPaths = 50000;
        private const int MaxSemantics = 200000;
        private const int MaxHatches = 20000;
        private const int MaxArcs = 50000;
        private const int MaxBlocks = 50000;

        public static LabelSet Read(string path, string unitsOverride)
        {
            // Every ACadSharp type stays inside the try/catch: if the reader assembly is missing or
            // the file is unsupported this must come back as a warning, not crash the command.
            LabelSet set;
            try
            {
                set = ReadInternal(path, unitsOverride);
            }
            catch (Exception ex)
            {
                set = new LabelSet { SourceFile = path, Kind = "dwg", Units = LabelUnits.Auto };
                set.Warnings.Add(
                    "Could not read the DWG: " + ex.Message
                    + " If the DWG reader is missing from the add-in folder, reinstall FlowTrace;"
                    + " a DXF or CSV of the same drawing also works as a fallback.");
            }
            return set;
        }

        private static LabelSet ReadInternal(string path, string unitsOverride)
        {
            LabelSet set = new LabelSet { SourceFile = path, Kind = "dwg", Units = LabelUnits.Auto };

            string readNote;
            CadDocument doc;
            try
            {
                doc = ReadDocument(path, out readNote);
            }
            catch (Exception ex)
            {
                set.Warnings.Add("Could not read the DWG: " + ex.Message);
                return set;
            }
            if (doc == null)
            {
                set.Warnings.Add("Could not read the DWG - the file is empty or unreadable.");
                return set;
            }
            if (!string.IsNullOrEmpty(readNote))
            {
                set.Warnings.Add(readNote);
            }

            List<LabelItem> labels = new List<LabelItem>();
            List<CadLeaderPath> leaderPaths = new List<CadLeaderPath>();
            List<CadLineMeta> lineSemantics = new List<CadLineMeta>();
            List<CadHatchBox> hatchBoxes = new List<CadHatchBox>();
            List<CadArcMeta> arcs = new List<CadArcMeta>();
            List<CadBlockRef> blockRefs = new List<CadBlockRef>();
            try
            {
                Collect(doc.Entities, Xf2.Identity, 0, false, "", null, labels, leaderPaths, lineSemantics, hatchBoxes, arcs, blockRefs, set.Warnings);
            }
            catch (Exception ex)
            {
                set.Warnings.Add("Reading the DWG stopped early: " + ex.Message);
            }

            string units = LabelUnits.Normalize(unitsOverride);
            if (units == LabelUnits.Auto)
            {
                units = LabelUnits.FromInsUnits((int)doc.Header.InsUnits);
            }
            if (units == LabelUnits.Auto)
            {
                units = "mm";
                set.Warnings.Add("The DWG header has no usable drawing units ($INSUNITS), so millimetres were assumed. "
                    + "If the tags land in the wrong place, set the label units explicitly.");
            }

            double factor = LabelUnits.ToMillimetres(units);
            int multiLeaderArrows = 0;
            foreach (LabelItem label in labels)
            {
                label.XMm *= factor;
                label.YMm *= factor;
                label.HeightMm *= factor;
                if (label.AnchorPoints != null)
                {
                    foreach (LabelPoint anchor in label.AnchorPoints)
                    {
                        anchor.XMm *= factor;
                        anchor.YMm *= factor;
                        if (string.Equals(anchor.Source, DwgCompanionEngine.AnchorMultiLeader, StringComparison.OrdinalIgnoreCase))
                        {
                            multiLeaderArrows++;
                        }
                    }
                }
            }

            List<CadLeaderPath> scaledLeaders = new List<CadLeaderPath>(leaderPaths.Count);
            foreach (CadLeaderPath leaderPath in leaderPaths)
            {
                if (leaderPath == null || leaderPath.Vertices == null || leaderPath.Vertices.Count < 2)
                {
                    continue;
                }
                double totalMm = 0;
                for (int i = 0; i < leaderPath.Vertices.Count; i++)
                {
                    leaderPath.Vertices[i].XMm *= factor;
                    leaderPath.Vertices[i].YMm *= factor;
                    if (i > 0)
                    {
                        double dx = leaderPath.Vertices[i].XMm - leaderPath.Vertices[i - 1].XMm;
                        double dy = leaderPath.Vertices[i].YMm - leaderPath.Vertices[i - 1].YMm;
                        totalMm += Math.Sqrt(dx * dx + dy * dy);
                    }
                }
                bool isExplicitLeader = string.Equals(leaderPath.Kind, "LEADER", StringComparison.OrdinalIgnoreCase);
                if (isExplicitLeader || (totalMm >= 30.0 && totalMm <= 20000.0))
                {
                    scaledLeaders.Add(leaderPath);
                }
            }

            List<CadLineMeta> scaledSemantics = new List<CadLineMeta>(lineSemantics.Count);
            foreach (CadLineMeta meta in lineSemantics)
            {
                if (meta == null)
                {
                    continue;
                }
                meta.X1Mm *= factor;
                meta.Y1Mm *= factor;
                meta.X2Mm *= factor;
                meta.Y2Mm *= factor;
                double dx = meta.X2Mm - meta.X1Mm;
                double dy = meta.Y2Mm - meta.Y1Mm;
                if (dx * dx + dy * dy >= 625.0) // >= 25 mm
                {
                    scaledSemantics.Add(meta);
                }
            }

            List<CadHatchBox> scaledHatches = new List<CadHatchBox>(hatchBoxes.Count);
            foreach (CadHatchBox box in hatchBoxes)
            {
                if (box == null)
                {
                    continue;
                }
                box.MinXMm *= factor;
                box.MinYMm *= factor;
                box.MaxXMm *= factor;
                box.MaxYMm *= factor;
                double w = box.MaxXMm - box.MinXMm;
                double h = box.MaxYMm - box.MinYMm;
                double shortSide = Math.Min(w, h);
                double areaM2 = (w * h) / 1000000.0;
                // Keep wall / column / structural-core sized hatches only; ignore whole-floor slabs.
                if (shortSide >= 40.0 && shortSide <= 1200.0 && areaM2 > 0.01 && areaM2 <= 25.0)
                {
                    scaledHatches.Add(box);
                }
            }

            foreach (CadArcMeta arc in arcs)
            {
                if (arc == null)
                {
                    continue;
                }
                arc.CenterXMm *= factor;
                arc.CenterYMm *= factor;
                arc.RadiusMm *= factor;
            }
            foreach (CadBlockRef blockRef in blockRefs)
            {
                if (blockRef == null)
                {
                    continue;
                }
                blockRef.XMm *= factor;
                blockRef.YMm *= factor;
            }

            set.Units = units;
            set.UnitToMmFactor = factor;
            set.Items = labels;
            set.LeaderPaths = scaledLeaders;
            set.LineSemantics = scaledSemantics;
            set.HatchBoxes = scaledHatches;
            set.Arcs = arcs;
            set.BlockRefs = blockRefs;
            set.MultiLeaderArrowCount = multiLeaderArrows;
            DwgCompanionEngine.ResolveClassicLeaders(set);
            if (labels.Count == 0)
            {
                set.Warnings.Add("No text found in the DWG (TEXT, MTEXT, block attributes or multileaders).");
            }
            return set;
        }

        private static CadDocument ReadDocument(string path, out string note)
        {
            note = "";
            int errors = 0;
            string lastError = null;
            DwgReaderConfiguration configuration = new DwgReaderConfiguration { Failsafe = true, ReadSummaryInfo = false };
            NotificationEventHandler handler = delegate(object sender, NotificationEventArgs e)
            {
                if (e != null && e.NotificationType == NotificationType.Error)
                {
                    errors++;
                    lastError = e.Message;
                }
            };
            CadDocument doc = DwgReader.Read(path, configuration, handler);
            if (doc != null && errors > 0)
            {
                note = "The DWG reader reported " + errors + " problem(s)"
                    + (string.IsNullOrEmpty(lastError) ? "" : " (last: " + lastError + ")")
                    + "; some labels may be missing.";
            }
            return doc;
        }

        // ------------------------------------------------------------------ flattening

        /// <summary>
        /// Walks model-space (or block) entities, expanding INSERTs and their attributes.
        /// <paramref name="attributeTags"/> is the set of attribute tags already present on the
        /// enclosing INSERT: the matching ATTDEFs are skipped because the visible value is the ATTRIB.
        /// </summary>
        private static void Collect(
            IEnumerable<Entity> entities,
            Xf2 transform,
            int depth,
            bool inBlock,
            string blockName,
            HashSet<string> attributeTags,
            List<LabelItem> output,
            List<CadLeaderPath> leaderPaths,
            List<CadLineMeta> lineSemantics,
            List<CadHatchBox> hatchBoxes,
            List<CadArcMeta> arcs,
            List<CadBlockRef> blockRefs,
            List<string> warnings)
        {
            if (entities == null || depth > MaxDepth || output.Count >= MaxLabels)
            {
                return;
            }

            foreach (Entity entity in entities)
            {
                if (entity == null || entity.IsInvisible || output.Count >= MaxLabels)
                {
                    continue;
                }

                // AttributeDefinition / AttributeEntity derive from TextEntity: test them first.
                AttributeDefinition attDef = entity as AttributeDefinition;
                if (attDef != null)
                {
                    if (attributeTags == null || !attributeTags.Contains(attDef.Tag ?? ""))
                    {
                        AddAttributeValue(attDef, transform, blockName, "ATTDEF", output);
                    }
                    continue;
                }

                AttributeEntity attrib = entity as AttributeEntity;
                if (attrib != null)
                {
                    AddAttributeValue(attrib, inBlock ? transform : Xf2.Identity, blockName, "ATTRIB", output);
                    continue;
                }

                TextEntity text = entity as TextEntity;
                if (text != null)
                {
                    string value = DxfLabelReader.CleanPlainText(text.Value);
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        AddLabel(output, PositionOf(text), value, text.Height, text.Rotation, transform, "TEXT", blockName);
                    }
                    continue;
                }

                MText mtext = entity as MText;
                if (mtext != null)
                {
                    string value = DxfLabelReader.CleanMText(mtext.Value);
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        AddLabel(output, mtext.InsertPoint, value, mtext.Height, mtext.Rotation, transform, "MTEXT", blockName);
                    }
                    continue;
                }

                MultiLeader leader = entity as MultiLeader;
                if (leader != null)
                {
                    AddMultiLeader(leader, transform, output);
                    continue;
                }

                Leader classicLeader = entity as Leader;
                if (classicLeader != null)
                {
                    AddClassicLeader(classicLeader, transform, leaderPaths);
                    continue;
                }

                Line line = entity as Line;
                if (line != null)
                {
                    CollectLine(line, transform, leaderPaths, lineSemantics);
                    continue;
                }

                LwPolyline lwPoly = entity as LwPolyline;
                if (lwPoly != null)
                {
                    CollectLwPolyline(lwPoly, transform, leaderPaths, lineSemantics);
                    continue;
                }

                Polyline2D poly2d = entity as Polyline2D;
                if (poly2d != null)
                {
                    CollectPolyline2D(poly2d, transform, leaderPaths, lineSemantics);
                    continue;
                }

                Polyline3D poly3d = entity as Polyline3D;
                if (poly3d != null)
                {
                    CollectPolyline3D(poly3d, transform, leaderPaths, lineSemantics);
                    continue;
                }

                Hatch hatch = entity as Hatch;
                if (hatch != null)
                {
                    CollectHatch(hatch, transform, hatchBoxes);
                    continue;
                }

                Arc arc = entity as Arc;
                if (arc != null)
                {
                    CollectArc(arc, transform, arcs);
                    continue;
                }

                Insert insert = entity as Insert;
                if (insert != null)
                {
                    CollectInsert(insert, transform, depth, output, leaderPaths, lineSemantics, hatchBoxes, arcs, blockRefs, warnings);
                }
            }
        }

        private static void CollectInsert(
            Insert insert,
            Xf2 transform,
            int depth,
            List<LabelItem> output,
            List<CadLeaderPath> leaderPaths,
            List<CadLineMeta> lineSemantics,
            List<CadHatchBox> hatchBoxes,
            List<CadArcMeta> arcs,
            List<CadBlockRef> blockRefs,
            List<string> warnings)
        {
            string blockName = insert.Block == null ? "" : (insert.Block.Name ?? "");
            string blockKind = MepTopologyEngine.ClassifyBlockName(blockName);
            bool captureCustom = !string.IsNullOrWhiteSpace(blockName)
                && !blockName.TrimStart().StartsWith("*", StringComparison.Ordinal);
            if ((!string.IsNullOrEmpty(blockKind) || captureCustom) && blockRefs.Count < MaxBlocks)
            {
                double bx, by;
                transform.Apply(insert.InsertPoint.X, insert.InsertPoint.Y, out bx, out by);
                blockRefs.Add(new CadBlockRef
                {
                    Name = blockName,
                    XMm = bx,
                    YMm = by,
                    Layer = SafeLayerName(insert),
                    Kind = string.IsNullOrEmpty(blockKind) ? "unknown" : blockKind
                });
            }
            Xf2 inner = transform;
            try
            {
                inner = transform.Compose(InsertTransform(insert));
            }
            catch (Exception)
            {
                // A malformed transform should not lose the attributes: keep the outer transform.
            }

            bool hasAttributes = insert.Attributes != null && insert.Attributes.Count > 0;
            HashSet<string> attributeTags = null;
            if (hasAttributes)
            {
                attributeTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                // ATTRIB entities store their own insertion point at the level that owns the INSERT:
                // WCS for a model-space insert, block-local for a nested one. They carry the value
                // actually shown on the drawing.
                foreach (AttributeEntity attribute in insert.Attributes)
                {
                    if (attribute == null || attribute.IsInvisible || output.Count >= MaxLabels)
                    {
                        continue;
                    }
                    if (!string.IsNullOrEmpty(attribute.Tag))
                    {
                        attributeTags.Add(attribute.Tag);
                    }
                    AddAttributeValue(attribute, transform, blockName, "ATTRIB", output);
                }
            }

            if (insert.Block == null)
            {
                if (depth == 0 && !string.IsNullOrEmpty(blockName))
                {
                    warnings.Add("Block '" + blockName + "' is not defined in the DWG; its tags were skipped.");
                }
                return;
            }
            if (insert.Block.IsUnloaded)
            {
                if (depth == 0 && !string.IsNullOrEmpty(blockName))
                {
                    warnings.Add("Block '" + blockName + "' is unloaded (an xref that is not attached); its tags were skipped.");
                }
                return;
            }

            Collect(insert.Block.Entities, inner, depth + 1, true, blockName, attributeTags, output, leaderPaths, lineSemantics, hatchBoxes, arcs, blockRefs, warnings);
        }

        private static void AddAttributeValue(
            TextEntity attribute,
            Xf2 transform,
            string blockName,
            string entityKind,
            List<LabelItem> output)
        {
            if (attribute == null || output.Count >= MaxLabels)
            {
                return;
            }

            string value = DxfLabelReader.CleanPlainText(attribute.Value);
            if (string.IsNullOrWhiteSpace(value))
            {
                AttributeEntity entity = attribute as AttributeEntity;
                if (entity != null && entity.MText != null)
                {
                    value = DxfLabelReader.CleanMText(entity.MText.Value);
                }
                AttributeDefinition definition = attribute as AttributeDefinition;
                if (definition != null && definition.MText != null)
                {
                    value = DxfLabelReader.CleanMText(definition.MText.Value);
                }
            }
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            AddLabel(output, PositionOf(attribute), value, attribute.Height, attribute.Rotation, transform, entityKind, blockName);
        }

        private static void AddMultiLeader(MultiLeader leader, Xf2 transform, List<LabelItem> output)
        {
            if (output.Count >= MaxLabels)
            {
                return;
            }

            List<LabelPoint> anchors = ExtractMultiLeaderAnchors(leader, transform);
            MultiLeaderObjectContextData context = leader.ContextData;
            if (context != null)
            {
                string label = DxfLabelReader.CleanMText(context.TextLabel);
                if (!string.IsNullOrWhiteSpace(label))
                {
                    LabelItem item = AddLabel(output, context.TextLocation, label, context.TextHeight, context.TextRotation, transform, "MLEADER", "");
                    if (item != null && anchors.Count > 0)
                    {
                        item.AnchorPoints.AddRange(anchors);
                    }
                    return;
                }
            }

            // Block-content multileaders (rare): the visible text lives in the block attributes.
            if (leader.BlockAttributes == null)
            {
                return;
            }
            foreach (MultiLeader.BlockAttribute blockAttribute in leader.BlockAttributes)
            {
                if (blockAttribute == null || blockAttribute.AttributeDefinition == null)
                {
                    continue;
                }
                AttributeDefinition definition = blockAttribute.AttributeDefinition;
                string text = string.IsNullOrEmpty(definition.Value) ? (blockAttribute.Text ?? "") : definition.Value;
                text = DxfLabelReader.CleanPlainText(text);
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }
                LabelItem item = AddLabel(output, definition.InsertPoint, text, definition.Height, definition.Rotation, transform, "MLEADER", "");
                if (item != null && anchors.Count > 0)
                {
                    foreach (LabelPoint anchor in anchors)
                    {
                        DwgCompanionEngine.AddUniqueAnchor(item, anchor.XMm, anchor.YMm, anchor.Source);
                    }
                }
            }
        }

        private static List<LabelPoint> ExtractMultiLeaderAnchors(MultiLeader leader, Xf2 transform)
        {
            List<LabelPoint> anchors = new List<LabelPoint>();
            MultiLeaderObjectContextData context = leader == null ? null : leader.ContextData;
            if (context == null || context.LeaderRoots == null)
            {
                return anchors;
            }

            XYZ textLoc = context.HasTextContents ? context.TextLocation : context.BlockContentLocation;
            foreach (MultiLeaderObjectContextData.LeaderRoot root in context.LeaderRoots)
            {
                if (root == null)
                {
                    continue;
                }
                bool foundLine = false;
                if (root.Lines != null)
                {
                    foreach (MultiLeaderObjectContextData.LeaderLine line in root.Lines)
                    {
                        if (line == null || line.Points == null || line.Points.Count == 0)
                        {
                            continue;
                        }
                        XYZ first = line.Points[0];
                        XYZ last = line.Points[line.Points.Count - 1];
                        // AutoCAD stores vertex 0 at the arrowhead tip, but pick whichever endpoint
                        // is farther from the text in case an exporter reversed the point order.
                        XYZ tip = Distance2DSq(first, textLoc) >= Distance2DSq(last, textLoc) ? first : last;
                        double tx;
                        double ty;
                        transform.Apply(tip.X, tip.Y, out tx, out ty);
                        anchors.Add(new LabelPoint
                        {
                            XMm = tx,
                            YMm = ty,
                            Source = DwgCompanionEngine.AnchorMultiLeader
                        });
                        foundLine = true;
                    }
                }
                if (!foundLine && Distance2DSq(root.ConnectionPoint, textLoc) > 1e-4)
                {
                    double tx;
                    double ty;
                    transform.Apply(root.ConnectionPoint.X, root.ConnectionPoint.Y, out tx, out ty);
                    anchors.Add(new LabelPoint
                    {
                        XMm = tx,
                        YMm = ty,
                        Source = DwgCompanionEngine.AnchorMultiLeader
                    });
                }
            }
            return anchors;
        }

        private static void AddClassicLeader(Leader leader, Xf2 transform, List<CadLeaderPath> leaderPaths)
        {
            if (leader == null || leaderPaths.Count >= MaxLeaderPaths || leader.Vertices == null || leader.Vertices.Count < 2)
            {
                return;
            }
            List<LabelPoint> vertices = new List<LabelPoint>(leader.Vertices.Count);
            foreach (XYZ v in leader.Vertices)
            {
                double x;
                double y;
                transform.Apply(v.X, v.Y, out x, out y);
                vertices.Add(new LabelPoint { XMm = x, YMm = y, Source = DwgCompanionEngine.AnchorLeader });
            }
            leaderPaths.Add(new CadLeaderPath
            {
                Kind = "LEADER",
                Layer = SafeLayerName(leader),
                Vertices = vertices
            });
        }

        private static void CollectLine(
            Line line,
            Xf2 transform,
            List<CadLeaderPath> leaderPaths,
            List<CadLineMeta> lineSemantics)
        {
            double x1, y1, x2, y2;
            transform.Apply(line.StartPoint.X, line.StartPoint.Y, out x1, out y1);
            transform.Apply(line.EndPoint.X, line.EndPoint.Y, out x2, out y2);
            string layer = SafeLayerName(line);

            AddLineMeta(line, x1, y1, x2, y2, layer, lineSemantics);

            if (leaderPaths.Count < MaxLeaderPaths)
            {
                leaderPaths.Add(new CadLeaderPath
                {
                    Kind = "LINE",
                    Layer = layer,
                    Vertices = new List<LabelPoint>
                    {
                        new LabelPoint { XMm = x1, YMm = y1, Source = DwgCompanionEngine.AnchorPolylineLeader },
                        new LabelPoint { XMm = x2, YMm = y2, Source = DwgCompanionEngine.AnchorPolylineLeader }
                    }
                });
            }
        }

        private static void CollectLwPolyline(
            LwPolyline poly,
            Xf2 transform,
            List<CadLeaderPath> leaderPaths,
            List<CadLineMeta> lineSemantics)
        {
            if (poly.Vertices == null || poly.Vertices.Count < 2)
            {
                return;
            }
            string layer = SafeLayerName(poly);
            bool closed = poly.IsClosed;
            List<LabelPoint> vertices = new List<LabelPoint>(poly.Vertices.Count);
            foreach (LwPolyline.Vertex v in poly.Vertices)
            {
                double x, y;
                transform.Apply(v.Location.X, v.Location.Y, out x, out y);
                vertices.Add(new LabelPoint { XMm = x, YMm = y, Source = DwgCompanionEngine.AnchorPolylineLeader });
            }
            AddPolySemanticsAndLeader(poly, vertices, closed, "LWPOLYLINE", layer, leaderPaths, lineSemantics);
        }

        private static void CollectPolyline2D(
            Polyline2D poly,
            Xf2 transform,
            List<CadLeaderPath> leaderPaths,
            List<CadLineMeta> lineSemantics)
        {
            if (poly.Vertices == null)
            {
                return;
            }
            string layer = SafeLayerName(poly);
            bool closed = poly.IsClosed;
            List<LabelPoint> vertices = new List<LabelPoint>();
            foreach (Vertex2D v in poly.Vertices)
            {
                double x, y;
                transform.Apply(v.Location.X, v.Location.Y, out x, out y);
                vertices.Add(new LabelPoint { XMm = x, YMm = y, Source = DwgCompanionEngine.AnchorPolylineLeader });
            }
            if (vertices.Count < 2)
            {
                return;
            }
            AddPolySemanticsAndLeader(poly, vertices, closed, "POLYLINE", layer, leaderPaths, lineSemantics);
        }

        private static void CollectPolyline3D(
            Polyline3D poly,
            Xf2 transform,
            List<CadLeaderPath> leaderPaths,
            List<CadLineMeta> lineSemantics)
        {
            if (poly.Vertices == null)
            {
                return;
            }
            string layer = SafeLayerName(poly);
            bool closed = poly.IsClosed;
            List<LabelPoint> vertices = new List<LabelPoint>();
            foreach (Vertex3D v in poly.Vertices)
            {
                double x, y;
                transform.Apply(v.Location.X, v.Location.Y, out x, out y);
                vertices.Add(new LabelPoint { XMm = x, YMm = y, Source = DwgCompanionEngine.AnchorPolylineLeader });
            }
            if (vertices.Count < 2)
            {
                return;
            }
            AddPolySemanticsAndLeader(poly, vertices, closed, "POLYLINE", layer, leaderPaths, lineSemantics);
        }

        private static void AddPolySemanticsAndLeader(
            Entity entity,
            List<LabelPoint> vertices,
            bool closed,
            string kind,
            string layer,
            List<CadLeaderPath> leaderPaths,
            List<CadLineMeta> lineSemantics)
        {
            for (int i = 0; i + 1 < vertices.Count; i++)
            {
                AddLineMeta(entity, vertices[i].XMm, vertices[i].YMm, vertices[i + 1].XMm, vertices[i + 1].YMm, layer, lineSemantics);
            }
            if (closed && vertices.Count >= 3)
            {
                int last = vertices.Count - 1;
                AddLineMeta(entity, vertices[last].XMm, vertices[last].YMm, vertices[0].XMm, vertices[0].YMm, layer, lineSemantics);
            }
            if (!closed && vertices.Count >= 2 && vertices.Count <= 5 && leaderPaths.Count < MaxLeaderPaths)
            {
                leaderPaths.Add(new CadLeaderPath
                {
                    Kind = kind,
                    Layer = layer,
                    Vertices = vertices
                });
            }
        }

        private static void AddLineMeta(
            Entity entity,
            double x1,
            double y1,
            double x2,
            double y2,
            string layer,
            List<CadLineMeta> lineSemantics)
        {
            if (lineSemantics.Count >= MaxSemantics)
            {
                return;
            }
            string lineType = "";
            short colorIndex = -1;
            int lineWeight = -1;
            try
            {
                LineType lt = entity.GetActiveLineType();
                if (lt != null && !string.IsNullOrEmpty(lt.Name))
                {
                    lineType = lt.Name.Trim().ToUpperInvariant();
                }
            }
            catch (Exception)
            {
                lineType = "";
            }
            try
            {
                colorIndex = entity.GetActiveColor().Index;
            }
            catch (Exception)
            {
                colorIndex = -1;
            }
            try
            {
                lineWeight = (int)entity.GetActiveLineWeightType();
            }
            catch (Exception)
            {
                lineWeight = -1;
            }
            lineSemantics.Add(new CadLineMeta
            {
                X1Mm = x1,
                Y1Mm = y1,
                X2Mm = x2,
                Y2Mm = y2,
                Layer = layer,
                LineType = lineType,
                ColorIndex = colorIndex,
                LineWeight = lineWeight
            });
        }

        private static void CollectArc(Arc arc, Xf2 transform, List<CadArcMeta> arcs)
        {
            if (arc == null || arcs.Count >= MaxArcs || arc.Radius <= 0)
            {
                return;
            }
            double cx, cy;
            transform.Apply(arc.Center.X, arc.Center.Y, out cx, out cy);
            double sx, sy, ex, ey, ux, uy, vx, vy;
            transform.Apply(arc.Center.X + Math.Cos(arc.StartAngle) * arc.Radius, arc.Center.Y + Math.Sin(arc.StartAngle) * arc.Radius, out sx, out sy);
            transform.Apply(arc.Center.X + Math.Cos(arc.EndAngle) * arc.Radius, arc.Center.Y + Math.Sin(arc.EndAngle) * arc.Radius, out ex, out ey);
            transform.Apply(arc.Center.X + 1.0, arc.Center.Y, out ux, out uy);
            transform.Apply(arc.Center.X, arc.Center.Y + 1.0, out vx, out vy);
            double radius = Math.Sqrt((sx - cx) * (sx - cx) + (sy - cy) * (sy - cy));
            if (radius <= 0)
            {
                return;
            }
            double startDeg = Math.Atan2(sy - cy, sx - cx) * 180.0 / Math.PI;
            double endDeg = Math.Atan2(ey - cy, ex - cx) * 180.0 / Math.PI;
            // If the INSERT transform mirrors handedness, swap start/end to keep CCW sweep.
            double det = (ux - cx) * (vy - cy) - (uy - cy) * (vx - cx);
            if (det < 0)
            {
                double tmp = startDeg;
                startDeg = endDeg;
                endDeg = tmp;
            }
            arcs.Add(new CadArcMeta
            {
                CenterXMm = cx,
                CenterYMm = cy,
                RadiusMm = radius,
                StartAngleDeg = startDeg,
                EndAngleDeg = endDeg,
                Layer = SafeLayerName(arc)
            });
        }

        private static void CollectHatch(Hatch hatch, Xf2 transform, List<CadHatchBox> hatchBoxes)
        {
            if (hatch == null || hatchBoxes.Count >= MaxHatches || hatch.Paths == null)
            {
                return;
            }
            string patternName = "";
            try
            {
                if (hatch.Pattern != null && !string.IsNullOrEmpty(hatch.Pattern.Name))
                {
                    patternName = hatch.Pattern.Name.Trim().ToUpperInvariant();
                }
            }
            catch (Exception)
            {
                patternName = "";
            }
            bool isSolid = hatch.IsSolid || string.Equals(patternName, "SOLID", StringComparison.OrdinalIgnoreCase);
            string layer = SafeLayerName(hatch);

            double minX = double.MaxValue;
            double minY = double.MaxValue;
            double maxX = double.MinValue;
            double maxY = double.MinValue;
            bool any = false;

            foreach (Hatch.BoundaryPath path in hatch.Paths)
            {
                if (path == null || path.Edges == null)
                {
                    continue;
                }
                foreach (Hatch.BoundaryPath.Edge edge in path.Edges)
                {
                    Hatch.BoundaryPath.Polyline poly = edge as Hatch.BoundaryPath.Polyline;
                    if (poly != null && poly.Vertices != null)
                    {
                        foreach (XYZ v in poly.Vertices)
                        {
                            double x, y;
                            transform.Apply(v.X, v.Y, out x, out y);
                            if (x < minX) minX = x;
                            if (y < minY) minY = y;
                            if (x > maxX) maxX = x;
                            if (y > maxY) maxY = y;
                            any = true;
                        }
                        continue;
                    }
                    Hatch.BoundaryPath.Line ln = edge as Hatch.BoundaryPath.Line;
                    if (ln != null)
                    {
                        double x1, y1, x2, y2;
                        transform.Apply(ln.Start.X, ln.Start.Y, out x1, out y1);
                        transform.Apply(ln.End.X, ln.End.Y, out x2, out y2);
                        if (x1 < minX) minX = x1;
                        if (y1 < minY) minY = y1;
                        if (x1 > maxX) maxX = x1;
                        if (y1 > maxY) maxY = y1;
                        if (x2 < minX) minX = x2;
                        if (y2 < minY) minY = y2;
                        if (x2 > maxX) maxX = x2;
                        if (y2 > maxY) maxY = y2;
                        any = true;
                    }
                }
            }

            if (any && maxX > minX && maxY > minY)
            {
                hatchBoxes.Add(new CadHatchBox
                {
                    MinXMm = minX,
                    MinYMm = minY,
                    MaxXMm = maxX,
                    MaxYMm = maxY,
                    Layer = layer,
                    PatternName = patternName,
                    IsSolid = isSolid
                });
            }
        }

        private static string SafeLayerName(Entity entity)
        {
            try
            {
                return entity != null && entity.Layer != null ? (entity.Layer.Name ?? "") : "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        private static double Distance2DSq(XYZ a, XYZ b)
        {
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;
            return dx * dx + dy * dy;
        }

        /// <summary>
        /// Justified text is anchored at its alignment point (group 11/21); left/baseline text at the
        /// insert point. Matches how the DXF reader anchors text, so both file types place a tag equally.
        /// </summary>
        private static XYZ PositionOf(TextEntity text)
        {
            if ((text.HorizontalAlignment != TextHorizontalAlignment.Left
                    || text.VerticalAlignment != TextVerticalAlignmentType.Baseline)
                && (Math.Abs(text.AlignmentPoint.X) > 1e-9 || Math.Abs(text.AlignmentPoint.Y) > 1e-9))
            {
                return text.AlignmentPoint;
            }
            return text.InsertPoint;
        }

        private static LabelItem AddLabel(
            List<LabelItem> output,
            XYZ point,
            string text,
            double height,
            double rotationRadians,
            Xf2 transform,
            string entityKind,
            string blockName)
        {
            if (output.Count >= MaxLabels)
            {
                return null;
            }

            double x;
            double y;
            transform.Apply(point.X, point.Y, out x, out y);

            LabelItem item = new LabelItem
            {
                XMm = x,
                YMm = y,
                Text = text.Trim(),
                HeightMm = height * transform.Scale,
                RotationDeg = (rotationRadians * 180.0 / Math.PI) + transform.RotationDeg,
                Entity = entityKind,
                BlockName = blockName ?? ""
            };
            output.Add(item);
            return item;
        }

        /// <summary>
        /// Placement of a block reference: translate(insert) * rotate * scale * translate(-base),
        /// the same rule the DXF reader uses (Xf2.FromInsert). ACadSharp's Insert.GetTransform()
        /// subtracts the base point in world space instead of block space, which moves every block
        /// that has a non-zero base point and is rotated or scaled — common for title and tag blocks.
        /// </summary>
        private static Xf2 InsertTransform(Insert insert)
        {
            XYZ basePoint = XYZ.Zero;
            try
            {
                if (insert.Block != null && insert.Block.BlockEntity != null)
                {
                    basePoint = insert.Block.BlockEntity.BasePoint;
                }
            }
            catch (Exception)
            {
                basePoint = XYZ.Zero;
            }

            return Xf2.FromInsert(
                insert.InsertPoint.X,
                insert.InsertPoint.Y,
                insert.Rotation * 180.0 / Math.PI,
                insert.XScale,
                insert.YScale,
                basePoint.X,
                basePoint.Y);
        }
    }
}
