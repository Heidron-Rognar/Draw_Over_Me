using System;

namespace FlowTrace.Core.Model
{
    /// <summary>
    /// The CAD-to-project transform of an import, kept as plain numbers so it can be serialised and
    /// used to move tag positions (from the source DWG/DXF) into project space.
    /// Values are in Revit internal units (feet).
    /// </summary>
    public sealed class CadTransform
    {
        public double[] BasisX { get; set; } = new[] { 1.0, 0.0, 0.0 };
        public double[] BasisY { get; set; } = new[] { 0.0, 1.0, 0.0 };
        public double[] BasisZ { get; set; } = new[] { 0.0, 0.0, 1.0 };
        public double[] Origin { get; set; } = new[] { 0.0, 0.0, 0.0 };

        public static CadTransform Identity()
        {
            return new CadTransform();
        }

        public static CadTransform FromBasis(
            double x0, double x1, double x2,
            double y0, double y1, double y2,
            double z0, double z1, double z2,
            double ox, double oy, double oz)
        {
            return new CadTransform
            {
                BasisX = new[] { x0, x1, x2 },
                BasisY = new[] { y0, y1, y2 },
                BasisZ = new[] { z0, z1, z2 },
                Origin = new[] { ox, oy, oz }
            };
        }

        /// <summary>Uniform scale of the transform (1.0 for a plain placement).</summary>
        public double Scale
        {
            get
            {
                double x = Length(BasisX);
                double y = Length(BasisY);
                double z = Length(BasisZ);
                return (x + y + z) / 3.0;
            }
        }

        public bool IsIdentity
        {
            get
            {
                return Math.Abs(Scale - 1.0) < 1e-6
                    && Math.Abs(Origin[0]) < 1e-6
                    && Math.Abs(Origin[1]) < 1e-6
                    && Math.Abs(BasisX[0] - 1.0) < 1e-6
                    && Math.Abs(BasisY[1] - 1.0) < 1e-6;
            }
        }

        /// <summary>Maps a point in CAD feet to project feet (Z ignored: tags are 2D labels).</summary>
        public TracePoint ApplyPlan(double xFeet, double yFeet)
        {
            double px = Origin[0] + BasisX[0] * xFeet + BasisY[0] * yFeet;
            double py = Origin[1] + BasisX[1] * xFeet + BasisY[1] * yFeet;
            return new TracePoint(px, py, 0);
        }

        public TracePoint Apply(TracePoint point)
        {
            double px = Origin[0] + BasisX[0] * point.X + BasisY[0] * point.Y + BasisZ[0] * point.Z;
            double py = Origin[1] + BasisX[1] * point.X + BasisY[1] * point.Y + BasisZ[1] * point.Z;
            double pz = Origin[2] + BasisX[2] * point.X + BasisY[2] * point.Y + BasisZ[2] * point.Z;
            return new TracePoint(px, py, pz);
        }

        /// <summary>Plan rotation in degrees, used to sanity check tag orientation.</summary>
        public double RotationDeg
        {
            get { return Math.Atan2(BasisX[1], BasisX[0]) * 180.0 / Math.PI; }
        }

        private static double Length(double[] vector)
        {
            if (vector == null || vector.Length < 3)
            {
                return 1;
            }
            return Math.Sqrt(vector[0] * vector[0] + vector[1] * vector[1] + vector[2] * vector[2]);
        }
    }

    /// <summary>Where a run's size came from. Shown in the review page and the take-off.</summary>
    public static class SizeSources
    {
        public const string None = "none";
        public const string Tag = "tag";
        public const string Rule = "rule";
        public const string Layer = "layer";
        public const string Geometry = "geometry";
        public const string Default = "default";
        public const string Review = "review";

        public static string Describe(string source)
        {
            switch (source)
            {
                case Tag: return "size tag";
                case Rule: return "layer rule";
                case Layer: return "layer name";
                case Geometry: return "measured edges";
                case Default: return "system default";
                case Review: return "review override";
                default: return "not set";
            }
        }
    }
}
