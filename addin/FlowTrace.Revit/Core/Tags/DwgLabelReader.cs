using System;
using System.Collections.Generic;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Objects;
using CSMath;

namespace FlowTrace.Core.Tags
{
    /// <summary>
    /// Reads TEXT / MTEXT / block attributes / multileader text straight out of a DWG.
    /// The Revit API never exposes imported CAD text, so the drawing file itself is read with
    /// ACadSharp (MIT, pure C#, R14 through AutoCAD 2018+). The DWG linked into Revit is the tag
    /// source: no "SAVEAS &gt; DXF" export needed.
    /// </summary>
    public static class DwgLabelReader
    {
        private const int MaxDepth = 6;
        private const int MaxLabels = 200000;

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
            try
            {
                Collect(doc.Entities, Xf2.Identity, 0, false, "", null, labels, set.Warnings);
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
            foreach (LabelItem label in labels)
            {
                label.XMm *= factor;
                label.YMm *= factor;
                label.HeightMm *= factor;
            }

            set.Units = units;
            set.UnitToMmFactor = factor;
            set.Items = labels;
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

                Insert insert = entity as Insert;
                if (insert != null)
                {
                    CollectInsert(insert, transform, depth, output, warnings);
                }
            }
        }

        private static void CollectInsert(
            Insert insert,
            Xf2 transform,
            int depth,
            List<LabelItem> output,
            List<string> warnings)
        {
            string blockName = insert.Block == null ? "" : (insert.Block.Name ?? "");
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

            Collect(insert.Block.Entities, inner, depth + 1, true, blockName, attributeTags, output, warnings);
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

            MultiLeaderObjectContextData context = leader.ContextData;
            if (context != null)
            {
                string label = DxfLabelReader.CleanMText(context.TextLabel);
                if (!string.IsNullOrWhiteSpace(label))
                {
                    AddLabel(output, context.TextLocation, label, context.TextHeight, context.TextRotation, transform, "MLEADER", "");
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
                AddLabel(output, definition.InsertPoint, text, definition.Height, definition.Rotation, transform, "MLEADER", "");
            }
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

        private static void AddLabel(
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
                return;
            }

            double x;
            double y;
            transform.Apply(point.X, point.Y, out x, out y);

            output.Add(new LabelItem
            {
                XMm = x,
                YMm = y,
                Text = text.Trim(),
                HeightMm = height * transform.Scale,
                RotationDeg = (rotationRadians * 180.0 / Math.PI) + transform.RotationDeg,
                Entity = entityKind,
                BlockName = blockName ?? ""
            });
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
