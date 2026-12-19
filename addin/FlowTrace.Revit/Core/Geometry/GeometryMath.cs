using System;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Geometry
{
    /// <summary>Plan geometry helpers. Everything works on X/Y; Z is only carried along.</summary>
    public static class GeometryMath
    {
        public const double Epsilon = 1e-9;

        public static double Length2D(TracePoint a, TracePoint b)
        {
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        public static double LengthMm2D(TracePoint a, TracePoint b)
        {
            return TracePoint.FeetToMm(Length2D(a, b));
        }

        /// <summary>Unit direction of a->b in plan. Zero vector when the segment is degenerate.</summary>
        public static TracePoint Direction(TracePoint a, TracePoint b)
        {
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < Epsilon)
            {
                return TracePoint.Zero;
            }
            return new TracePoint(dx / len, dy / len, 0);
        }

        public static TracePoint Perpendicular(TracePoint direction)
        {
            return new TracePoint(-direction.Y, direction.X, 0);
        }

        public static double Dot(TracePoint a, TracePoint b)
        {
            return a.X * b.X + a.Y * b.Y;
        }

        public static double Projection(TracePoint origin, TracePoint direction, TracePoint point)
        {
            return Dot(point - origin, direction);
        }

        /// <summary>Signed perpendicular distance of <paramref name="point"/> from the infinite line through origin/direction.</summary>
        public static double SignedDistance(TracePoint origin, TracePoint direction, TracePoint point)
        {
            TracePoint n = Perpendicular(direction);
            return Dot(point - origin, n);
        }

        public static double PointToSegmentDistance(TracePoint point, TracePoint a, TracePoint b)
        {
            double len = Length2D(a, b);
            if (len < Epsilon)
            {
                return Length2D(point, a);
            }
            TracePoint d = Direction(a, b);
            double t = Projection(a, d, point);
            if (t < 0)
            {
                return Length2D(point, a);
            }
            if (t > len)
            {
                return Length2D(point, b);
            }
            TracePoint projection = a + new TracePoint(d.X * t, d.Y * t, 0);
            return Length2D(point, projection);
        }

        /// <summary>Smallest angle between two infinite lines, in degrees, folded to 0..90.</summary>
        public static double AngleBetweenLinesDeg(TracePoint dirA, TracePoint dirB)
        {
            double dot = Math.Abs(Dot(dirA, dirB));
            if (dot > 1)
            {
                dot = 1;
            }
            return Math.Acos(dot) * 180.0 / Math.PI;
        }

        /// <summary>Angle between two rays, in degrees, 0..180.</summary>
        public static double AngleDeg(TracePoint dirA, TracePoint dirB)
        {
            double dot = Dot(dirA, dirB);
            if (dot > 1)
            {
                dot = 1;
            }
            if (dot < -1)
            {
                dot = -1;
            }
            return Math.Acos(dot) * 180.0 / Math.PI;
        }

        /// <summary>Overlap length (feet) of two collinear-projected segments along <paramref name="direction"/>.</summary>
        public static double Overlap(TracePoint a0, TracePoint a1, TracePoint b0, TracePoint b1, TracePoint direction)
        {
            double tA0 = Projection(a0, direction, a0);
            double tA1 = Projection(a0, direction, a1);
            double tB0 = Projection(a0, direction, b0);
            double tB1 = Projection(a0, direction, b1);

            double aMin = Math.Min(tA0, tA1);
            double aMax = Math.Max(tA0, tA1);
            double bMin = Math.Min(tB0, tB1);
            double bMax = Math.Max(tB0, tB1);

            double min = Math.Max(aMin, bMin);
            double max = Math.Min(aMax, bMax);
            return Math.Max(0, max - min);
        }

        /// <summary>Interval of [a0,a1] projected on direction, returned as (min, max) in feet.</summary>
        public static void Interval(TracePoint origin, TracePoint direction, TracePoint a, TracePoint b, out double min, out double max)
        {
            double t0 = Projection(origin, direction, a);
            double t1 = Projection(origin, direction, b);
            min = Math.Min(t0, t1);
            max = Math.Max(t0, t1);
        }

        /// <summary>Signed plan angle in degrees, normalised to (-180, 180].</summary>
        public static double SignedAngleDeg(TracePoint from, TracePoint to)
        {
            double cross = from.X * to.Y - from.Y * to.X;
            double dot = Dot(from, to);
            return Math.Atan2(cross, dot) * 180.0 / Math.PI;
        }

        public static TracePoint Lerp(TracePoint a, TracePoint b, double t)
        {
            return new TracePoint(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);
        }

        public static TracePoint Midpoint(TracePoint a, TracePoint b)
        {
            return Lerp(a, b, 0.5);
        }
    }
}
