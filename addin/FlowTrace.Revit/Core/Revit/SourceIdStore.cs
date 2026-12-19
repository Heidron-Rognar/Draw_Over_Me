using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Revit
{
    /// <summary>
    /// Stamps every created element with the CAD SourceId it came from, using extensible storage.
    /// That is what makes re-runs idempotent and makes the take-off reconcilable element by element.
    /// </summary>
    public static class SourceIdStore
    {
        public static readonly Guid SchemaGuid = new Guid("0f4e5c1a-5b7d-4b0e-9a67-2c9f0d3a71b4");

        public const string FieldSourceId = "source_id";
        public const string FieldSystem = "system";
        public const string FieldLayer = "layer";
        public const string FieldConfidence = "confidence";

        private static Schema _schema;

        /// <summary>Lookup only: safe inside read-only commands, never creates the schema.</summary>
        public static Schema LookupSchema()
        {
            if (_schema != null)
            {
                return _schema;
            }
            try
            {
                _schema = Schema.Lookup(SchemaGuid);
            }
            catch (Exception)
            {
                _schema = null;
            }
            return _schema;
        }

        /// <summary>Get or create. Only call this while a transaction is open.</summary>
        public static Schema TryGetSchema()
        {
            if (_schema != null)
            {
                return _schema;
            }
            try
            {
                Schema existing = Schema.Lookup(SchemaGuid);
                if (existing != null)
                {
                    _schema = existing;
                    return _schema;
                }

                SchemaBuilder builder = new SchemaBuilder(SchemaGuid);
                builder.SetSchemaName("FlowTraceTrace");
                builder.SetDocumentation("Links a Revit element back to the CAD line it was traced from.");
                builder.SetReadAccessLevel(AccessLevel.Public);
                builder.SetWriteAccessLevel(AccessLevel.Public);
                builder.AddSimpleField(FieldSourceId, typeof(string));
                builder.AddSimpleField(FieldSystem, typeof(string));
                builder.AddSimpleField(FieldLayer, typeof(string));
                builder.AddSimpleField(FieldConfidence, typeof(double));
                _schema = builder.Finish();
                return _schema;
            }
            catch (Exception)
            {
                // Another document created the schema first, or schema creation is not permitted here.
                _schema = Schema.Lookup(SchemaGuid);
                return _schema;
            }
        }

        /// <summary>Tags an element. Must be called inside an open transaction.</summary>
        public static bool Tag(Element element, CadSegment segment)
        {
            if (element == null || segment == null)
            {
                return false;
            }
            try
            {
                Schema schema = TryGetSchema();
                if (schema == null)
                {
                    return false;
                }
                Entity entity = new Entity(schema);
                entity.Set<string>(schema.GetField(FieldSourceId), segment.SourceId ?? "");
                entity.Set<string>(schema.GetField(FieldSystem), TraceSystems.ToKey(segment.System));
                entity.Set<string>(schema.GetField(FieldLayer), segment.Layer ?? "");
                entity.Set<double>(schema.GetField(FieldConfidence), segment.Confidence);
                element.SetEntity(entity);

                // A visible echo of the id, so an estimator can see provenance in a schedule.
                Parameter comments = element.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                if (comments != null && !comments.IsReadOnly)
                {
                    comments.Set("FlowTrace " + segment.SourceId);
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static string ReadSourceId(Element element)
        {
            if (element == null)
            {
                return null;
            }
            try
            {
                Schema schema = LookupSchema();
                if (schema == null)
                {
                    return null;
                }
                Entity entity = element.GetEntity(schema);
                if (!entity.IsValid() || !entity.Schema.IsValidObject)
                {
                    return null;
                }
                string value = entity.Get<string>(schema.GetField(FieldSourceId));
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>All SourceIds already present in the document, mapped to the element that carries them.</summary>
        public static Dictionary<string, List<ElementId>> ReadExisting(Document doc)
        {
            Dictionary<string, List<ElementId>> map = new Dictionary<string, List<ElementId>>(StringComparer.OrdinalIgnoreCase);
            if (doc == null)
            {
                return map;
            }
            try
            {
                FilteredElementCollector collector = new FilteredElementCollector(doc)
                    .WherePasses(new ExtensibleStorageFilter(SchemaGuid))
                    .WhereElementIsNotElementType();

                foreach (Element element in collector)
                {
                    string sourceId = ReadSourceId(element);
                    if (string.IsNullOrEmpty(sourceId))
                    {
                        continue;
                    }
                    List<ElementId> list;
                    if (!map.TryGetValue(sourceId, out list))
                    {
                        list = new List<ElementId>();
                        map.Add(sourceId, list);
                    }
                    list.Add(element.Id);
                }
            }
            catch (Exception)
            {
                // A filter failure must never break the build; duplicate protection just degrades.
            }
            return map;
        }
    }
}
