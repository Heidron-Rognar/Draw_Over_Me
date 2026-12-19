using System;

namespace FlowTrace.Core.Model
{
    /// <summary>
    /// A point in Revit internal units (feet). Convenience accessors expose millimetres
    /// because every human facing value in FlowTrace (sizes, tolerances, lengths) is in mm.
    /// </summary>
    public struct TracePoint
    {
        public const double MmPerFoot = 304.8;

        public double X;
        public double Y;
        public double Z;

        public TracePoint(double xFeet, double yFeet, double zFeet)
        {
            X = xFeet;
            Y = yFeet;
            Z = zFeet;
        }

        public static readonly TracePoint Zero = new TracePoint(0, 0, 0);

        public static TracePoint FromMm(double xMm, double yMm, double zMm)
        {
            return new TracePoint(xMm / MmPerFoot, yMm / MmPerFoot, zMm / MmPerFoot);
        }

        public static TracePoint FromMm(double xMm, double yMm)
        {
            return FromMm(xMm, yMm, 0);
        }

        public double XMm { get { return X * MmPerFoot; } }
        public double YMm { get { return Y * MmPerFoot; } }
        public double ZMm { get { return Z * MmPerFoot; } }

        public static double MmToFeet(double mm) { return mm / MmPerFoot; }
        public static double FeetToMm(double feet) { return feet * MmPerFoot; }

        public static TracePoint operator +(TracePoint a, TracePoint b)
        {
            return new TracePoint(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        }

        public static TracePoint operator -(TracePoint a, TracePoint b)
        {
            return new TracePoint(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        }

        public static TracePoint operator *(TracePoint a, double k)
        {
            return new TracePoint(a.X * k, a.Y * k, a.Z * k);
        }

        public double Distance2D(TracePoint other)
        {
            double dx = X - other.X;
            double dy = Y - other.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        public double DistanceMm2D(TracePoint other)
        {
            return FeetToMm(Distance2D(other));
        }

        /// <summary>Plan length in mm (Z ignored: the overlay is a plan take-off).</summary>
        public double PlanLengthMm(TracePoint other)
        {
            return DistanceMm2D(other);
        }

        public TracePoint SnapZ(double zFeet)
        {
            return new TracePoint(X, Y, zFeet);
        }

        public override string ToString()
        {
            return string.Format("({0:0.#}, {1:0.#}, {2:0.#}) mm", XMm, YMm, ZMm);
        }
    }
}
