using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using PulseDeck.Core;

namespace PulseDeck.NativeDeck
{
    /// <summary>Icônes Lucide (web/icons/lucide/icons.json) converties en tracés GDI+ :
    /// les mêmes 228 icônes que le dashboard web, sans moteur SVG ni navigateur.</summary>
    public static class SvgIcons
    {
        private sealed class Shape { public GraphicsPath Path; public bool Fill; }

        private static readonly object Gate = new object();
        private static Dictionary<string, List<Shape>> _icons;

        private static void EnsureLoaded()
        {
            if (_icons != null) return;
            lock (Gate)
            {
                if (_icons != null) return;
                var dict = new Dictionary<string, List<Shape>>(StringComparer.Ordinal);
                try
                {
                    var file = Path.Combine(Paths.WebDir, "icons", "lucide", "icons.json");
                    var bundle = Json.ParseObject(File.ReadAllText(file, Encoding.UTF8)).Obj("icons");
                    foreach (var kv in bundle)
                    {
                        var shapes = new List<Shape>();
                        if ((kv.Value as JObj)?.Get("n") is List<object> nodes)
                            foreach (var n in nodes.OfType<List<object>>())
                            {
                                if (n.Count < 2 || !(n[0] is string tag) || !(n[1] is JObj attrs)) continue;
                                try
                                {
                                    var p = Build(tag, attrs);
                                    if (p != null) shapes.Add(new Shape { Path = p, Fill = attrs.Str("fill") == "currentColor" });
                                }
                                catch (FormatException) { /* tracé ignoré */ }
                            }
                        dict[kv.Key] = shapes;
                    }
                }
                catch (Exception ex) { Log.Warn("Icônes natives indisponibles : " + ex.Message); }
                _icons = dict;
            }
        }

        /// <summary>Dessine l'icône dans le carré (x, y, size) avec la couleur donnée.</summary>
        public static void Draw(Graphics g, string name, float x, float y, float size, Color color, float stroke = 2f)
        {
            EnsureLoaded();
            if (name == null || !_icons.TryGetValue(name, out var shapes))
            {
                if (!_icons.TryGetValue("zap", out shapes)) return;
            }
            var state = g.Save();
            g.TranslateTransform(x, y);
            g.ScaleTransform(size / 24f, size / 24f);
            using (var pen = new Pen(color, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var brush = new SolidBrush(color))
            {
                foreach (var s in shapes)
                {
                    if (s.Fill) g.FillPath(brush, s.Path);
                    g.DrawPath(pen, s.Path);
                }
            }
            g.Restore(state);
        }

        // ---------------------------------------------------------- éléments SVG
        private static float F(JObj a, string k) => (float)a.Num(k, 0);

        private static GraphicsPath Build(string tag, JObj a)
        {
            var p = new GraphicsPath();
            switch (tag)
            {
                case "path": AddPathData(p, a.Str("d") ?? ""); break;
                case "circle": { float r = F(a, "r"); p.AddEllipse(F(a, "cx") - r, F(a, "cy") - r, 2 * r, 2 * r); break; }
                case "ellipse": { float rx = F(a, "rx"), ry = F(a, "ry"); p.AddEllipse(F(a, "cx") - rx, F(a, "cy") - ry, 2 * rx, 2 * ry); break; }
                case "line": p.AddLine(F(a, "x1"), F(a, "y1"), F(a, "x2"), F(a, "y2")); break;
                case "rect": AddRect(p, F(a, "x"), F(a, "y"), F(a, "width"), F(a, "height"), Math.Max(F(a, "rx"), F(a, "ry"))); break;
                case "polyline":
                case "polygon":
                {
                    var nums = Numbers(a.Str("points") ?? "");
                    var pts = new List<PointF>();
                    for (int i = 0; i + 1 < nums.Count; i += 2) pts.Add(new PointF(nums[i], nums[i + 1]));
                    if (pts.Count >= 2) p.AddLines(pts.ToArray());
                    if (tag == "polygon") p.CloseFigure();
                    break;
                }
                default: p.Dispose(); return null;
            }
            return p;
        }

        private static void AddRect(GraphicsPath p, float x, float y, float w, float h, float r)
        {
            if (r <= 0) { p.AddRectangle(new RectangleF(x, y, w, h)); return; }
            r = Math.Min(r, Math.Min(w, h) / 2);
            p.AddArc(x, y, 2 * r, 2 * r, 180, 90);
            p.AddArc(x + w - 2 * r, y, 2 * r, 2 * r, 270, 90);
            p.AddArc(x + w - 2 * r, y + h - 2 * r, 2 * r, 2 * r, 0, 90);
            p.AddArc(x, y + h - 2 * r, 2 * r, 2 * r, 90, 90);
            p.CloseFigure();
        }

        private static List<float> Numbers(string s)
        {
            var list = new List<float>();
            var sc = new Scanner(s);
            while (sc.TryNumber(out float v)) list.Add(v);
            return list;
        }

        // --------------------------------------------------------------- <path d>
        private sealed class Scanner
        {
            private readonly string _s;
            public int Pos;
            public Scanner(string s) { _s = s; }
            public bool End { get { Skip(); return Pos >= _s.Length; } }
            private void Skip() { while (Pos < _s.Length && (char.IsWhiteSpace(_s[Pos]) || _s[Pos] == ',')) Pos++; }
            public char? Command()
            {
                Skip();
                if (Pos < _s.Length && char.IsLetter(_s[Pos]) && _s[Pos] != 'e' && _s[Pos] != 'E') return _s[Pos++];
                return null;
            }
            public bool TryNumber(out float v)
            {
                Skip();
                v = 0;
                int start = Pos;
                if (Pos < _s.Length && (_s[Pos] == '-' || _s[Pos] == '+')) Pos++;
                bool dot = false, digits = false;
                while (Pos < _s.Length)
                {
                    char c = _s[Pos];
                    if (char.IsDigit(c)) { digits = true; Pos++; }
                    else if (c == '.' && !dot) { dot = true; Pos++; }
                    else break;
                }
                if (digits && Pos < _s.Length && (_s[Pos] == 'e' || _s[Pos] == 'E'))
                {
                    int save = Pos++;
                    if (Pos < _s.Length && (_s[Pos] == '-' || _s[Pos] == '+')) Pos++;
                    if (Pos < _s.Length && char.IsDigit(_s[Pos])) { while (Pos < _s.Length && char.IsDigit(_s[Pos])) Pos++; }
                    else Pos = save;
                }
                if (!digits) { Pos = start; return false; }
                v = float.Parse(_s.Substring(start, Pos - start), CultureInfo.InvariantCulture);
                return true;
            }
            /// <summary>Drapeau d'arc : un seul caractère 0/1, éventuellement collé au suivant.</summary>
            public bool Flag()
            {
                Skip();
                if (Pos < _s.Length && (_s[Pos] == '0' || _s[Pos] == '1')) return _s[Pos++] == '1';
                throw new FormatException("drapeau d'arc attendu");
            }
            public bool NextIsNumber()
            {
                Skip();
                return Pos < _s.Length && (char.IsDigit(_s[Pos]) || _s[Pos] == '-' || _s[Pos] == '+' || _s[Pos] == '.');
            }
            public float Num() { if (!TryNumber(out float v)) throw new FormatException("nombre attendu"); return v; }
        }

        private static void AddPathData(GraphicsPath p, string d)
        {
            var sc = new Scanner(d);
            PointF cur = PointF.Empty, start = PointF.Empty, lastCtrl = PointF.Empty;
            char prev = ' ';
            char? cmd = null;
            while (!sc.End)
            {
                var c = sc.Command();
                if (c.HasValue) cmd = c;
                else if (!cmd.HasValue) throw new FormatException("commande attendue");
                char k = cmd.Value;
                bool rel = char.IsLower(k);
                char K = char.ToUpperInvariant(k);
                float ox = rel ? cur.X : 0, oy = rel ? cur.Y : 0;
                switch (K)
                {
                    case 'M':
                        cur = new PointF(sc.Num() + ox, sc.Num() + oy);
                        p.StartFigure();
                        start = cur;
                        cmd = rel ? 'l' : 'L'; // coordonnées suivantes = lignes
                        break;
                    case 'L': { var n = new PointF(sc.Num() + ox, sc.Num() + oy); p.AddLine(cur, n); cur = n; break; }
                    case 'H': { var n = new PointF(sc.Num() + ox, cur.Y); p.AddLine(cur, n); cur = n; break; }
                    case 'V': { var n = new PointF(cur.X, sc.Num() + oy); p.AddLine(cur, n); cur = n; break; }
                    case 'C':
                    {
                        var c1 = new PointF(sc.Num() + ox, sc.Num() + oy);
                        var c2 = new PointF(sc.Num() + ox, sc.Num() + oy);
                        var e = new PointF(sc.Num() + ox, sc.Num() + oy);
                        p.AddBezier(cur, c1, c2, e); lastCtrl = c2; cur = e; break;
                    }
                    case 'S':
                    {
                        var c1 = "CS".IndexOf(char.ToUpperInvariant(prev)) >= 0 ? new PointF(2 * cur.X - lastCtrl.X, 2 * cur.Y - lastCtrl.Y) : cur;
                        var c2 = new PointF(sc.Num() + ox, sc.Num() + oy);
                        var e = new PointF(sc.Num() + ox, sc.Num() + oy);
                        p.AddBezier(cur, c1, c2, e); lastCtrl = c2; cur = e; break;
                    }
                    case 'Q':
                    {
                        var q = new PointF(sc.Num() + ox, sc.Num() + oy);
                        var e = new PointF(sc.Num() + ox, sc.Num() + oy);
                        AddQuad(p, cur, q, e); lastCtrl = q; cur = e; break;
                    }
                    case 'T':
                    {
                        var q = "QT".IndexOf(char.ToUpperInvariant(prev)) >= 0 ? new PointF(2 * cur.X - lastCtrl.X, 2 * cur.Y - lastCtrl.Y) : cur;
                        var e = new PointF(sc.Num() + ox, sc.Num() + oy);
                        AddQuad(p, cur, q, e); lastCtrl = q; cur = e; break;
                    }
                    case 'A':
                    {
                        float rx = sc.Num(), ry = sc.Num(), rot = sc.Num();
                        bool large = sc.Flag(), sweep = sc.Flag();
                        var e = new PointF(sc.Num() + ox, sc.Num() + oy);
                        AddArc(p, cur, rx, ry, rot, large, sweep, e);
                        cur = e; break;
                    }
                    case 'Z':
                        p.CloseFigure();
                        cur = start;
                        break;
                    default: throw new FormatException("commande inconnue " + k);
                }
                prev = K == 'M' ? 'M' : k;
                if (K == 'Z' && sc.NextIsNumber()) cmd = rel ? 'l' : 'L';
            }
        }

        private static void AddQuad(GraphicsPath p, PointF a, PointF q, PointF b) =>
            p.AddBezier(a, new PointF(a.X + 2f / 3 * (q.X - a.X), a.Y + 2f / 3 * (q.Y - a.Y)),
                        new PointF(b.X + 2f / 3 * (q.X - b.X), b.Y + 2f / 3 * (q.Y - b.Y)), b);

        /// <summary>Arc elliptique SVG → courbes de Bézier (algorithme de la spécification SVG, annexe F.6).</summary>
        private static void AddArc(GraphicsPath p, PointF a, float rx, float ry, float rotDeg, bool large, bool sweep, PointF b)
        {
            if (rx == 0 || ry == 0 || (a.X == b.X && a.Y == b.Y)) { p.AddLine(a, b); return; }
            double phi = rotDeg * Math.PI / 180, cos = Math.Cos(phi), sin = Math.Sin(phi);
            double dx = (a.X - b.X) / 2.0, dy = (a.Y - b.Y) / 2.0;
            double x1 = cos * dx + sin * dy, y1 = -sin * dx + cos * dy;
            double Rx = Math.Abs(rx), Ry = Math.Abs(ry);
            double lambda = x1 * x1 / (Rx * Rx) + y1 * y1 / (Ry * Ry);
            if (lambda > 1) { Rx *= Math.Sqrt(lambda); Ry *= Math.Sqrt(lambda); }
            double num = Rx * Rx * Ry * Ry - Rx * Rx * y1 * y1 - Ry * Ry * x1 * x1;
            double den = Rx * Rx * y1 * y1 + Ry * Ry * x1 * x1;
            double coef = (large == sweep ? -1 : 1) * Math.Sqrt(Math.Max(0, num / den));
            double cx1 = coef * Rx * y1 / Ry, cy1 = -coef * Ry * x1 / Rx;
            double cx = cos * cx1 - sin * cy1 + (a.X + b.X) / 2.0, cy = sin * cx1 + cos * cy1 + (a.Y + b.Y) / 2.0;
            double Ang(double ux, double uy, double vx, double vy)
            {
                double ang = Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy);
                return ang;
            }
            double t1 = Ang(1, 0, (x1 - cx1) / Rx, (y1 - cy1) / Ry);
            double dt = Ang((x1 - cx1) / Rx, (y1 - cy1) / Ry, (-x1 - cx1) / Rx, (-y1 - cy1) / Ry);
            if (!sweep && dt > 0) dt -= 2 * Math.PI;
            if (sweep && dt < 0) dt += 2 * Math.PI;
            int segs = (int)Math.Ceiling(Math.Abs(dt) / (Math.PI / 2));
            double step = dt / segs;
            double k = 4.0 / 3 * Math.Tan(step / 4);
            PointF P(double t) => new PointF((float)(cx + Rx * Math.Cos(t) * cos - Ry * Math.Sin(t) * sin), (float)(cy + Rx * Math.Cos(t) * sin + Ry * Math.Sin(t) * cos));
            PointF D(double t) => new PointF((float)(-Rx * Math.Sin(t) * cos - Ry * Math.Cos(t) * sin), (float)(-Rx * Math.Sin(t) * sin + Ry * Math.Cos(t) * cos));
            var from = a;
            for (int i = 0; i < segs; i++)
            {
                double s0 = t1 + i * step, s1 = s0 + step;
                var d0 = D(s0); var d1 = D(s1); var to = i == segs - 1 ? b : P(s1);
                p.AddBezier(from,
                    new PointF((float)(from.X + k * d0.X), (float)(from.Y + k * d0.Y)),
                    new PointF((float)(to.X - k * d1.X), (float)(to.Y - k * d1.Y)), to);
                from = to;
            }
        }
    }
}
