using System;

namespace FlowTrace.Core.Tags
{
    /// <summary>
    /// Minimal 2D affine transform: x' = A*x + C*y + TX, y' = B*x + D*y + TY.
    /// Used to expand block references (tags are usually blocks with an attribute) in DWG and DXF.
    /// </summary>
    public struct Xf2
    {
        public double A;
        public double B;
        public double C;
        public double D;
        public double TX;
        public double TY;

        public static Xf2 Identity
        {
            get { return new Xf2 { A = 1, B = 0, C = 0, D = 1, TX = 0, TY = 0 }; }
        }

        /// <summary>Block placement: translate(insert) * rotate * scale * translate(-base).</summary>
        public static Xf2 FromInsert(
            double insertX,
            double insertY,
            double rotationDeg,
            double scaleX,
            double scaleY,
            double baseX,
            double baseY)
        {
            if (Math.Abs(scaleX) < 1e-9)
            {
                scaleX = 1;
            }
            if (Math.Abs(scaleY) < 1e-9)
            {
                scaleY = 1;
            }

            double radians = rotationDeg * Math.PI / 180.0;
            double cos = Math.Cos(radians);
            double sin = Math.Sin(radians);

            // scale first, then rotate, then translate
            Xf2 result = new Xf2
            {
                A = cos * scaleX,
                B = sin * scaleX,
                C = -sin * scaleY,
                D = cos * scaleY,
                TX = insertX,
                TY = insertY
            };

            // subtract the block base point
            result.TX -= result.A * baseX + result.C * baseY;
            result.TY -= result.B * baseX + result.D * baseY;
            return result;
        }

        /// <summary>Returns this(inner(p)) - inner is applied first.</summary>
        public Xf2 Compose(Xf2 inner)
        {
            return new Xf2
            {
                A = A * inner.A + C * inner.B,
                B = B * inner.A + D * inner.B,
                C = A * inner.C + C * inner.D,
                D = B * inner.C + D * inner.D,
                TX = A * inner.TX + C * inner.TY + TX,
                TY = B * inner.TX + D * inner.TY + TY
            };
        }

        public void Apply(double x, double y, out double outX, out double outY)
        {
            outX = A * x + C * y + TX;
            outY = B * x + D * y + TY;
        }

        public double Scale
        {
            get
            {
                double det = Math.Abs(A * D - B * C);
                return Math.Sqrt(det);
            }
        }

        public double RotationDeg
        {
            get { return Math.Atan2(B, A) * 180.0 / Math.PI; }
        }
    }
}
