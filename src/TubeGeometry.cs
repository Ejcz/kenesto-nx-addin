// TubeGeometry.cs - straights, bends and YBC (feed / rotation / bend angle) worked out from a routed tube's
// own centreline (lines and arcs), so every tube gets a bend table even when NX's bend report gives up.

using System;
using System.Collections.Generic;
using NXOpen;

namespace KenestoNX
{
    internal static class TubeGeometry
    {
        internal class Seg
        {
            public bool Arc;
            public Point3d P0, P1, C;
            public Vector3d N;      // arc plane normal
            public double Len, R, AngleDeg;
            public void Flip() { Point3d t = P0; P0 = P1; P1 = t; }
        }

        public static bool Analyse(List<Curve> curves, double f, TubeRun r, out string why)
        {
            why = "";
            List<Seg> segs = new List<Seg>();
            foreach (Curve c in curves)
            {
                Seg s = new Seg();
                s.Len = c.GetLength();
                if (c is Line)
                {
                    Line l = (Line)c; s.P0 = l.StartPoint; s.P1 = l.EndPoint;
                }
                else if (c is Arc)
                {
                    Arc a = (Arc)c;
                    Point3d ctr; Vector3d x, y;
                    a.GetOrientation(out ctr, out x, out y);
                    s.Arc = true; s.C = ctr; s.R = a.Radius;
                    s.P0 = At(ctr, x, y, a.Radius, a.StartAngle);
                    s.P1 = At(ctr, x, y, a.Radius, a.EndAngle);
                    s.N = Cross(x, y);
                    s.AngleDeg = Math.Abs(a.EndAngle - a.StartAngle) * 180.0 / Math.PI;
                }
                else { why = "has a " + c.GetType().Name + " segment"; return false; }
                if (s.Len < 1e-9) continue;
                segs.Add(s);
            }
            return Compute(segs, f, r, out why);
        }

        internal static bool Compute(List<Seg> segs, double f, TubeRun r, out string why)
        {
            why = "";
            if (segs.Count == 0) { why = "no segments"; return false; }

            // Put the segments end to end.
            double total = 0; foreach (Seg s in segs) total += s.Len;
            double tol = Math.Max(1e-4, total * 1e-5) + 0.002;
            List<Seg> order = Chain(segs, tol);
            if (order == null) { why = "segments don't form one continuous path"; return false; }

            // Merge straight runs; build the segment table and YBC.
            r.Segments.Clear(); r.Ybc.Clear();
            List<string> checks = new List<string>();
            double straight = 0;
            Seg prevArc = null;
            int bends = 0;
            bool startsWithBend = order[0].Arc, endsWithBend = order[order.Count - 1].Arc;
            foreach (Seg s in order)
            {
                if (!s.Arc) { straight += s.Len; continue; }
                bends++;
                if (r.Segments.Count > 0 || straight > 0) r.Segments.Add(new double[] { 1, straight * f, 0, 0 });
                double b = 0;
                if (prevArc != null)
                {
                    Vector3d t = Unit(Sub(s.P0, prevArc.P1));
                    if (Len(Sub(s.P0, prevArc.P1)) < tol) t = ExitTangent(prevArc);
                    Vector3d a = Unit(Sub(prevArc.C, prevArc.P1)), c2 = Unit(Sub(s.C, s.P0));
                    b = Math.Atan2(Dot(t, Cross(a, c2)), Dot(a, c2)) * 180.0 / Math.PI;
                    if (Math.Abs(b) < 1e-6) b = 0;
                    if (straight * f < r.Diameter && r.Diameter > 0)
                        checks.Add("only " + Fmt(straight * f) + " straight between bends " + (bends - 1) + " and " + bends);
                }
                r.Ybc.Add(new double[] { straight * f, b, s.AngleDeg, s.R * f });
                r.Segments.Add(new double[] { 0, s.Len * f, s.R * f, s.AngleDeg });
                straight = 0;
                prevArc = s;
            }
            r.Segments.Add(new double[] { 1, straight * f, 0, 0 });
            r.Ybc.Add(new double[] { straight * f, 0, 0, 0 });
            if (r.Segments.Count > 0 && r.Segments[0][0] == 1 && r.Segments[0][1] == 0 && startsWithBend) r.Segments.RemoveAt(0);
            if (startsWithBend) checks.Insert(0, "starts with a bend (no straight end for a fitting)");
            if (endsWithBend) checks.Add("ends with a bend (no straight end for a fitting)");
            r.Check = string.Join("; ", checks.ToArray());
            return true;
        }

        private static List<Seg> Chain(List<Seg> segs, double tol)
        {
            int n = segs.Count;
            if (n == 1) return new List<Seg>(segs);
            // An end is a point touched by only one segment.
            Func<Point3d, int, int> touches = delegate (Point3d p, int self)
            {
                int k = 0;
                for (int i = 0; i < n; i++) if (i != self && (Near(segs[i].P0, p, tol) || Near(segs[i].P1, p, tol))) k++;
                return k;
            };
            int start = -1; bool flipStart = false;
            for (int i = 0; i < n && start < 0; i++)
            {
                if (touches(segs[i].P0, i) == 0) { start = i; flipStart = false; }
                else if (touches(segs[i].P1, i) == 0) { start = i; flipStart = true; }
            }
            if (start < 0) return null;   // closed loop
            List<Seg> order = new List<Seg>();
            bool[] used = new bool[n];
            Seg cur = segs[start]; if (flipStart) cur.Flip();
            used[start] = true; order.Add(cur);
            while (order.Count < n)
            {
                int next = -1;
                for (int i = 0; i < n; i++)
                {
                    if (used[i]) continue;
                    if (Near(segs[i].P0, cur.P1, tol)) { next = i; break; }
                    if (Near(segs[i].P1, cur.P1, tol)) { segs[i].Flip(); next = i; break; }
                }
                if (next < 0) return null;
                used[next] = true; cur = segs[next]; order.Add(cur);
            }
            return order;
        }

        private static Vector3d ExitTangent(Seg a)
        {
            Vector3d radial = Sub(a.P1, a.C);
            Vector3d t = Unit(Cross(a.N, radial));
            if (Dot(t, Sub(a.P1, a.P0)) < 0) t = new Vector3d(-t.X, -t.Y, -t.Z);
            return t;
        }

        private static Point3d At(Point3d c, Vector3d x, Vector3d y, double r, double ang)
        {
            double cs = Math.Cos(ang), sn = Math.Sin(ang);
            return new Point3d(c.X + r * (cs * x.X + sn * y.X), c.Y + r * (cs * x.Y + sn * y.Y), c.Z + r * (cs * x.Z + sn * y.Z));
        }
        private static bool Near(Point3d a, Point3d b, double tol) { return Len(Sub(a, b)) <= tol; }
        private static Vector3d Sub(Point3d a, Point3d b) { return new Vector3d(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        private static double Len(Vector3d v) { return Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z); }
        private static Vector3d Unit(Vector3d v) { double l = Len(v); return l < 1e-12 ? v : new Vector3d(v.X / l, v.Y / l, v.Z / l); }
        private static double Dot(Vector3d a, Vector3d b) { return a.X * b.X + a.Y * b.Y + a.Z * b.Z; }
        private static Vector3d Cross(Vector3d a, Vector3d b) { return new Vector3d(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X); }
        private static string Fmt(double v) { return v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture); }
    }
}
