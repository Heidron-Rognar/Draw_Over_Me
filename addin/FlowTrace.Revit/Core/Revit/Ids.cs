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
            long value = id.Value;
            if (value > int.MaxValue || value < int.MinValue)
            {
                return -1;
            }
            return (int)value;
        }

        public static bool IsValid(ElementId id)
        {
            return id != null && id != ElementId.InvalidElementId && id.Value >= 0;
        }

        public static ElementId FromInt(int value)
        {
            return new ElementId(value);
        }
    }
}
