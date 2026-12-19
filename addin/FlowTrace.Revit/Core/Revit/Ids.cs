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
            // ElementId.Value only exists from Revit 2023; IntegerValue works on every year we
            // support (obsolete from 2025, which is why CS0618 is in NoWarn).
#pragma warning disable 618
            return id.IntegerValue;
#pragma warning restore 618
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
