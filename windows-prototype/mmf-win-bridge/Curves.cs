using System;
using System.Collections.Generic;

namespace MmfWinBridge
{
    public struct Point2D
    {
        public double X;
        public double Y;

        public Point2D(double x, double y)
        {
            X = x;
            Y = y;
        }
    }

    public struct Interval
    {
        public double Start;
        public double End;

        public Interval(double start, double end)
        {
            Start = start;
            End = end;
        }

        public double Lower { get { return Math.Min(Start, End); } }
        public double Upper { get { return Math.Max(Start, End); } }
        public double Length { get { return End - Start; } }

        public bool Contains(double x)
        {
            return x >= Lower && x <= Upper;
        }

        public static readonly Interval Unit = new Interval(0.0, 1.0);
    }

    public static class MathUtil
    {
        public static double Scale(double value, Interval from, Interval to)
        {
            double fromLen = from.End - from.Start;
            if (Math.Abs(fromLen) < 1e-12) return to.Start;
            double unit = (value - from.Start) / fromLen;
            return to.Start + unit * (to.End - to.Start);
        }

        public static double Clamp(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        public static long Factorial(int n)
        {
            if (n <= 1) return 1;
            long res = 1;
            for (int i = 2; i <= n; i++) res *= i;
            return res;
        }

        public static long Choose(int n, int k)
        {
            if (k < 0 || k > n) return 0;
            if (k == 0 || k == n) return 1;
            return Factorial(n) / (Factorial(k) * Factorial(n - k));
        }

        public static double Bisect(Interval searchRange, double targetOutput, double epsilon, Func<double, double> fn, int maxIter = 64)
        {
            double lo = searchRange.Lower;
            double hi = searchRange.Upper;
            double fLo = fn(lo) - targetOutput;
            double fHi = fn(hi) - targetOutput;
            bool ascending = fHi >= fLo;

            double mid = 0.5 * (lo + hi);
            for (int i = 0; i < maxIter; i++)
            {
                mid = 0.5 * (lo + hi);
                double err = fn(mid) - targetOutput;
                if (Math.Abs(err) <= epsilon || (hi - lo) < 1e-12)
                    return mid;

                if ((ascending && err < 0) || (!ascending && err > 0))
                    lo = mid;
                else
                    hi = mid;
            }
            return mid;
        }
    }

    public abstract class Curve
    {
        public abstract double Evaluate(double x);
    }

    public sealed class RawCurve : Curve
    {
        private readonly Func<double, double> _fn;
        public RawCurve(Func<double, double> fn) { _fn = fn; }
        public override double Evaluate(double x) { return _fn(x); }
    }

    public class Line : Curve
    {
        public readonly double A;
        public readonly double B;
        public double Slope { get { return A; } }

        public Line(double a, double b)
        {
            A = a;
            B = b;
        }

        public Line(Point2D p, double slope)
        {
            A = slope;
            B = p.Y - slope * p.X;
        }

        public Line(Point2D p1, Point2D p2)
        {
            A = (p2.Y - p1.Y) / (p2.X - p1.X);
            B = p1.Y - A * p1.X;
        }

        public override double Evaluate(double x)
        {
            return A * x + B;
        }

        public double EvaluateAtY(double y)
        {
            return (y - B) / A;
        }
    }

    public class Bezier : Curve
    {
        private const int MaxDegreeForPolynomial = 20;
        public const double DefaultDefaultEpsilon = 0.08;

        public readonly Point2D[] ControlPoints;
        public readonly double[] ControlPointsX;
        public readonly double[] ControlPointsY;
        public readonly double[] PolyX;
        public readonly double[] PolyY;
        public readonly bool IsLine;
        public readonly Line LineRep;
        public readonly Interval XValueRange;
        public readonly double DefaultEpsilon;
        public int Degree { get { return ControlPoints.Length - 1; } }

        public Bezier(Point2D[] controlPointsArg, double defaultEpsilon = DefaultDefaultEpsilon)
        {
            DefaultEpsilon = defaultEpsilon;

            List<Point2D> dedup = new List<Point2D>(controlPointsArg.Length);
            bool hasLast = false;
            Point2D last = new Point2D();
            for (int i = 0; i < controlPointsArg.Length; i++)
            {
                Point2D p = controlPointsArg[i];
                if (hasLast && p.X == last.X && p.Y == last.Y) continue;
                dedup.Add(p);
                last = p;
                hasLast = true;
            }
            if (dedup.Count < 2)
                throw new ArgumentException("Bezier requires at least 2 distinct control points.");

            ControlPoints = dedup.ToArray();
            int n = ControlPoints.Length - 1;
            ControlPointsX = new double[n + 1];
            ControlPointsY = new double[n + 1];
            for (int i = 0; i <= n; i++)
            {
                ControlPointsX[i] = ControlPoints[i].X;
                ControlPointsY[i] = ControlPoints[i].Y;
            }

            IsLine = ControlPoints.Length == 2;
            LineRep = IsLine ? new Line(ControlPoints[0], ControlPoints[1]) : null;
            XValueRange = new Interval(ControlPointsX[0], ControlPointsX[n]);

            PolyX = new double[n + 1];
            PolyY = new double[n + 1];
            for (int j = 0; j <= n; j++)
            {
                long product = 1;
                for (int m = 0; m <= j - 1; m++)
                    product *= (n - m);

                double sumX = 0.0;
                double sumY = 0.0;
                for (int i = 0; i <= j; i++)
                {
                    double a = Math.Pow(-1.0, i + j) / (double)(MathUtil.Factorial(i) * MathUtil.Factorial(j - i));
                    sumX += a * ControlPoints[i].X;
                    sumY += a * ControlPoints[i].Y;
                }
                PolyX[j] = product * sumX;
                PolyY[j] = product * sumY;
            }
        }

        public static Point2D[] CubicUnitPoints(double px, double py, double qx, double qy)
        {
            return new Point2D[]
            {
                new Point2D(0.0, 0.0),
                new Point2D(px, py),
                new Point2D(qx, qy),
                new Point2D(1.0, 1.0)
            };
        }

        public double SampleCurve(bool xAxis, double t)
        {
            if (Degree <= MaxDegreeForPolynomial)
                return SamplePolynomial(xAxis ? PolyX : PolyY, t);
            return SampleCasteljau(xAxis ? ControlPointsX : ControlPointsY, t);
        }

        private static double SamplePolynomial(double[] c, double t)
        {
            double sum = 0.0;
            for (int j = c.Length - 1; j >= 1; j--)
            {
                sum += c[j];
                sum *= t;
            }
            return sum + c[0];
        }

        private static double SampleCasteljau(double[] src, double t)
        {
            double[] pts = (double[])src.Clone();
            int count = pts.Length;
            while (count > 1)
            {
                count--;
                for (int i = 0; i < count; i++)
                    pts[i] = pts[i] + (pts[i + 1] - pts[i]) * t;
            }
            return pts[0];
        }

        private double SampleDerivative(bool xAxis, double t)
        {
            if (Degree <= MaxDegreeForPolynomial)
            {
                double[] c = xAxis ? PolyX : PolyY;
                double sum = 0.0;
                for (int j = c.Length - 1; j >= 2; j--)
                {
                    sum += c[j] * j;
                    sum *= t;
                }
                return sum + c[1];
            }
            else
            {
                double[] p = xAxis ? ControlPointsX : ControlPointsY;
                int n = Degree;
                double sum = 0.0;
                for (int i = 0; i <= n - 1; i++)
                {
                    double basis = MathUtil.Choose(n - 1, i) * Math.Pow(t, i) * Math.Pow(1.0 - t, (n - 1) - i);
                    sum += basis * (p[i + 1] - p[i]);
                }
                return n * sum;
            }
        }

        public double EntrySlope
        {
            get
            {
                if (IsLine) return LineRep.Slope;
                Point2D cFirst = ControlPoints[0];
                int idx = 1;
                while (idx < ControlPoints.Length - 1 && ControlPoints[idx].X == cFirst.X && ControlPoints[idx].Y == cFirst.Y)
                    idx++;
                return (ControlPoints[idx].Y - cFirst.Y) / (ControlPoints[idx].X - cFirst.X);
            }
        }

        public double ExitSlope
        {
            get
            {
                if (IsLine) return LineRep.Slope;
                int n = Degree;
                Point2D cLast = ControlPoints[n];
                int idx = n - 1;
                while (idx > 0 && ControlPoints[idx].X == cLast.X && ControlPoints[idx].Y == cLast.Y)
                    idx--;
                return (cLast.Y - ControlPoints[idx].Y) / (cLast.X - ControlPoints[idx].X);
            }
        }

        private double SolveForT(double x, double epsilon)
        {
            double t = MathUtil.Scale(x, XValueRange, Interval.Unit);
            for (int i = 0; i < 8; i++)
            {
                double err = SampleCurve(true, t) - x;
                if (Math.Abs(err) < epsilon) return t;

                double deriv = SampleDerivative(true, t);
                if (Math.Abs(deriv) < 1e-6) break;

                t = MathUtil.Clamp(t - err / deriv, 0.0, 1.0);
            }

            return MathUtil.Bisect(Interval.Unit, x, epsilon, delegate(double u) { return SampleCurve(true, u); });
        }

        public override double Evaluate(double x)
        {
            return Evaluate(x, DefaultEpsilon);
        }

        public virtual double Evaluate(double x, double epsilon)
        {
            if (IsLine) return LineRep.Evaluate(x);
            double t = SolveForT(x, epsilon);
            return SampleCurve(false, t);
        }
    }

    public sealed class AccelerationBezier : Bezier
    {
        public readonly Line PreLine;
        public readonly Line PostLine;

        public AccelerationBezier(Point2D[] controlPoints, double defaultEpsilon = DefaultDefaultEpsilon)
            : base(controlPoints, defaultEpsilon)
        {
            PreLine = new Line(0.0, ControlPoints[0].Y);
            double aPost = ExitSlope;
            Point2D cLast = ControlPoints[Degree];
            PostLine = new Line(aPost, cLast.Y - aPost * cLast.X);
        }

        public override double Evaluate(double x, double epsilon)
        {
            if (XValueRange.Contains(x)) return base.Evaluate(x, epsilon);
            if (x < XValueRange.Lower) return PreLine.Evaluate(x);
            return PostLine.Evaluate(x);
        }
    }

    /// <summary>
    /// Exact analytical port of Mac Mouse Fix's DragCurve.swift:
    /// Solves v'(t) = -a * v(t)^b for b == 1, b == 2, and general b.
    /// </summary>
    public sealed class DragCurve : Curve
    {
        private readonly double _a;
        private readonly double _b;
        private readonly double _c;
        private readonly double _k;
        private readonly bool _isNegative;

        public readonly Interval TimeInterval;
        public readonly Interval DistanceInterval;

        public DragCurve(double coefficient, double exponent, double initialSpeed, double stopSpeed)
        {
            if (exponent < 0) throw new ArgumentOutOfRangeException("exponent");
            if (coefficient <= 0) throw new ArgumentOutOfRangeException("coefficient");
            if (stopSpeed == 0) throw new ArgumentOutOfRangeException("stopSpeed");
            if (Math.Abs(initialSpeed) <= Math.Abs(stopSpeed))
                throw new ArgumentException("initialSpeed magnitude must exceed stopSpeed magnitude.");

            _isNegative = initialSpeed < 0;
            double v0 = Math.Abs(initialSpeed);
            double vs = Math.Abs(stopSpeed);

            _a = coefficient;
            _b = exponent;
            _c = SolveCForV(v0, 0.0);
            _k = SolveK(0.0, 0.0, _c);

            double timeToStop = SolveTForV(vs, _c);
            double distToStop = SolveD(timeToStop, _c, _k);
            TimeInterval = new Interval(0.0, timeToStop);
            DistanceInterval = _isNegative ? new Interval(0.0, -distToStop) : new Interval(0.0, distToStop);
        }

        private double SolveTForV(double v, double c)
        {
            if (Math.Abs(_b - 1.0) < 1e-9)
                return (_a * c - Math.Log(v)) / _a;
            return Math.Pow(v, 1.0 - _b) / ((_b - 1.0) * _a) + c;
        }

        private double SolveCForV(double v, double t)
        {
            if (Math.Abs(_b - 1.0) < 1e-9)
                return (_a * t + Math.Log(v)) / _a;
            return t - (Math.Pow(v, 1.0 - _b) / ((_b - 1.0) * _a));
        }

        private double SolveD(double t, double c, double k)
        {
            if (Math.Abs(_b - 1.0) < 1e-9)
                return -Math.Exp(_a * (c - t)) / _a + k;
            if (Math.Abs(_b - 2.0) < 1e-9)
                return Math.Log(t - c) / _a + k;
            return Math.Pow(_a * (_b - 1.0) * (t - c), 1.0 / (1.0 - _b) + 1.0) / (_a * (_b - 2.0)) + k;
        }

        private double SolveK(double d, double t, double c)
        {
            return -(SolveD(t, c, 0.0) - d);
        }

        public override double Evaluate(double tUnit)
        {
            double t = MathUtil.Scale(MathUtil.Clamp(tUnit, 0.0, 1.0), Interval.Unit, TimeInterval);
            double d = SolveD(t, _c, _k);
            double absDist = Math.Abs(DistanceInterval.Length);
            double dUnit = absDist > 1e-12 ? (d / absDist) : 1.0;
            return _isNegative ? -dUnit : dUnit;
        }
    }

    public sealed class ScrollSpeedupCurve : Curve
    {
        private readonly double _a;
        private readonly double _b;
        private readonly double _c;
        private readonly double _t;

        public ScrollSpeedupCurve(int swipeThreshold, double initialSpeedup, double exponentialSpeedup)
        {
            _b = 1.1;
            _c = exponentialSpeedup;
            _a = (initialSpeedup - 1.0) / (Math.Pow(_b, _c) - 1.0);
            _t = swipeThreshold;
        }

        public override double Evaluate(double x)
        {
            if (x < _t) return 1.0;
            return _a * Math.Pow(_b, (x - _t) * _c) + 1.0 - _a;
        }
    }
}
