using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.Revit.DB;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Revit
{
    public sealed class ReconcileSummary
    {
        public int Checked { get; set; }
        public int Matched { get; set; }
        public int Missing { get; set; }
        public int Duplicates { get; set; }
        public List<string> Notes { get; set; } = new List<string>();

        public string SummaryLine
        {
            get
            {
                return string.Format(CultureInfo.InvariantCulture,
                    "{0} traced, {1} found in model, {2} missing, {3} duplicate(s)",
                    Checked, Matched, Missing, Duplicates);
            }
        }
    }

    /// <summary>
    /// Compares the proposal against what actually exists in the document by SourceId.
    /// This is the "did we build what we said we would" check that the take-off depends on.
    /// </summary>
    public static class Reconciler
    {
        public static ReconcileSummary Reconcile(Document doc, IList<CadSegment> segments)
        {
            ReconcileSummary summary = new ReconcileSummary();
            if (doc == null || segments == null)
            {
                return summary;
            }

            Dictionary<string, List<ElementId>> tagged = SourceIdStore.ReadExisting(doc);
            foreach (CadSegment segment in segments)
            {
                summary.Checked++;
                if (string.IsNullOrEmpty(segment.SourceId))
                {
                    summary.Missing++;
                    continue;
                }

                List<ElementId> ids;
                if (!tagged.TryGetValue(segment.SourceId, out ids) || ids == null || ids.Count == 0)
                {
                    summary.Missing++;
                    segment.ElementIdText = null;
                    segment.ElementUniqueId = null;
                    continue;
                }

                summary.Matched++;
                segment.ElementIdText = Ids.ToInt(ids[0]).ToString(CultureInfo.InvariantCulture);
                Element element = doc.GetElement(ids[0]);
                if (element != null)
                {
                    segment.ElementUniqueId = element.UniqueId;
                }
                if (ids.Count > 1)
                {
                    summary.Duplicates += ids.Count - 1;
                    summary.Notes.Add("Duplicate elements for " + segment.SourceId + " (" + ids.Count + " copies)");
                    segment.AddFlag(SegmentFlags.NearDuplicate);
                }
            }

            if (summary.Missing > 0)
            {
                summary.Notes.Add(summary.Missing + " traced run(s) have no element in the model yet.");
            }
            return summary;
        }
    }
}
