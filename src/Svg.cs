using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Sharp
{
    // Just enough of SVG path data (M L H V C S A Z, absolute and relative) to draw small icons.
    static class Svg
    {
        // The GitHub mark, from GitHub's Octicons (MIT), in a 16 by 16 box.
        internal const string GitHub =
            "M8 0C3.58 0 0 3.58 0 8c0 3.54 2.29 6.53 5.47 7.59.4.07.55-.17.55-.38 0-.19-.01-.82-.01-1.49-2.01.37-2.53-.49-2.69-.94" +
            "-.09-.23-.48-.94-.82-1.13-.28-.15-.68-.52-.01-.53.63-.01 1.08.58 1.23.82.72 1.21 1.87.87 2.33.66.07-.52.28-.87.51-1.06" +
            "-1.78-.2-3.64-.89-3.64-3.95 0-.87.31-1.59.82-2.15-.08-.2-.36-1.02.08-2.12 0 0 .67-.21 2.2.82.64-.18 1.32-.27 2-.27" +
            ".68 0 1.36.09 2 .27 1.53-1.04 2.2-.82 2.2-.82.44 1.1.16 1.92.08 2.12.51.56.82 1.27.82 2.15 0 3.07-1.87 3.75-3.65 3.95" +
            ".29.25.54.73.54 1.48 0 1.07-.01 1.93-.01 2.2 0 .21.15.46.55.38A8.013 8.013 0 0016 8c0-4.42-3.58-8-8-8z";

        static readonly Regex Token = new Regex(@"[MmLlHhVvCcSsAaZz]|-?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?", RegexOptions.Compiled);

        internal static GraphicsPath Path(string data)
        {
            var path = new GraphicsPath(FillMode.Winding);
            var t = new List<string>();
            foreach (Match m in Token.Matches(data)) t.Add(m.Value);
            int i = 0;
            char cmd = 'M';
            PointF cur = PointF.Empty, start = PointF.Empty, ctrl = PointF.Empty;
            Func<float> num = delegate { return float.Parse(t[i++], CultureInfo.InvariantCulture); };
            Func<bool> flag = delegate
            {
                // Arc flags may be written together ("00"), so take one digit at a time.
                string s = t[i];
                if (s.Length > 1) { t[i] = s.Substring(1); return s[0] == '1'; }
                i++;
                return s == "1";
            };
            while (i < t.Count)
            {
                if (char.IsLetter(t[i][0])) cmd = t[i++][0];
                bool rel = char.IsLower(cmd);
                float ox = rel ? cur.X : 0, oy = rel ? cur.Y : 0;
                switch (char.ToUpperInvariant(cmd))
                {
                    case 'M':
                        path.StartFigure();
                        cur = start = new PointF(ox + num(), oy + num());
                        cmd = rel ? 'l' : 'L';
                        ctrl = cur;
                        break;
                    case 'L':
                    {
                        var p = new PointF(ox + num(), oy + num());
                        path.AddLine(cur, p); cur = ctrl = p;
                        break;
                    }
                    case 'H':
                    {
                        var p = new PointF((rel ? cur.X : 0) + num(), cur.Y);
                        path.AddLine(cur, p); cur = ctrl = p;
                        break;
                    }
                    case 'V':
                    {
                        var p = new PointF(cur.X, (rel ? cur.Y : 0) + num());
                        path.AddLine(cur, p); cur = ctrl = p;
                        break;
                    }
                    case 'C':
                    {
                        var c1 = new PointF(ox + num(), oy + num());
                        var c2 = new PointF(ox + num(), oy + num());
                        var p = new PointF(ox + num(), oy + num());
                        path.AddBezier(cur, c1, c2, p); ctrl = c2; cur = p;
                        break;
                    }
                    case 'S':
                    {
                        var c1 = new PointF(2 * cur.X - ctrl.X, 2 * cur.Y - ctrl.Y);
                        var c2 = new PointF(ox + num(), oy + num());
                        var p = new PointF(ox + num(), oy + num());
                        path.AddBezier(cur, c1, c2, p); ctrl = c2; cur = p;
                        break;
                    }
                    case 'A':
                    {
                        float r = num(); num(); num();   // a circle: rx, ry and the turn are the same here
                        bool large = flag(), sweep = flag();
                        var p = new PointF(ox + num(), oy + num());
                        Arc(path, cur, p, r, large, sweep);
                        cur = ctrl = p;
                        break;
                    }
                    case 'Z':
                        path.CloseFigure();
                        cur = ctrl = start;
                        break;
                    default:
                        i++;
                        break;
                }
            }
            return path;
        }

        // A circular arc from a to b, found the way SVG does it from the end points.
        static void Arc(GraphicsPath path, PointF a, PointF b, float r, bool large, bool sweep)
        {
            double dx = (b.X - a.X) / 2.0, dy = (b.Y - a.Y) / 2.0, d = Math.Sqrt(dx * dx + dy * dy);
            if (d == 0) return;
            r = (float)Math.Max(r, d);
            double h = Math.Sqrt(Math.Max(0, r * r - d * d)) * (large == sweep ? -1 : 1);
            double cx = (a.X + b.X) / 2.0 - h * dy / d, cy = (a.Y + b.Y) / 2.0 + h * dx / d;
            double t1 = Math.Atan2(a.Y - cy, a.X - cx) * 180 / Math.PI;
            double t2 = Math.Atan2(b.Y - cy, b.X - cx) * 180 / Math.PI;
            double sw = t2 - t1;
            if (sweep && sw < 0) sw += 360;
            if (!sweep && sw > 0) sw -= 360;
            path.AddArc((float)(cx - r), (float)(cy - r), 2 * r, 2 * r, (float)t1, (float)sw);
        }
    }
}
