using Autodesk.Revit.DB;

namespace FlowTrace.Core.Revit
{
    /// <summary>ElementId helpers that work on Revit 2022+ (ElementId is a class there, not an int).</summary>
    public static class Ids
    {
        public static int ToInt(ElementId id)
        {
            if (id == null)
            {
                return -1;
            }
            // ElementId.Value exists from Revit 2023; IntegerValue was removed in 2026.
#if REVIT2026_OR_LATER
            long value = id.Value;
            if (value > int.MaxValue || value < int.MinValue)
            {
                return -1;
            }
            return (int)value;
#else
#pragma warning disable 618
            return id.IntegerValue;
#pragma warning restore 618
#endif
        }

        public static bool IsValid(ElementId id)
        {
            return id != null && id != ElementId.InvalidElementId && ToInt(id) >= 0;
        }

        public static ElementId FromInt(int value)
        {
            return new ElementId(value);
        }
    }
}
