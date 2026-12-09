using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using PulseDeck.Core;
using PulseDeck.Net;

namespace PulseDeck.NativeDeck
{
    /// <summary>Dashboard natif plein écran pour un 2e écran : dessiné en GDI+, sans navigateur.
    /// Mêmes profils, thèmes, seuils et actions que le dashboard web. Redessiné uniquement quand
    /// une donnée arrive (1 Hz) ; les collecteurs suivent les mêmes règles de veille.</summary>
    public sealed class DeckForm : Form
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private readonly PulseApp _app;
        private readonly Hub.LocalSubscriber _sub = new Hub.LocalSubscriber();
        private readonly Dictionary<string, JObj> _data = new Dictionary<string, JObj>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<double?>> _hist = new Dictionary<string, List<double?>>(StringComparer.Ordinal);
        private readonly List<KeyValuePair<RectangleF, Action<PointF>>> _hits = new List<KeyValuePair<RectangleF, Action<PointF>>>();
        private readonly Stopwatch _mediaClock = new Stopwatch();
        /// <summary>Un seul redessin par seconde au maximum (les données arrivent à des instants différents) :
        /// ~10 ms de dessin par seconde, soit environ 1 % d'un cœur au pire.</summary>
        private readonly Timer _tick = new Timer { Interval = 1000 };
        private bool _dirty, _playing;
        private JObj _tpl;
        private DeckTheme _theme;
        private string _pressed;
        private string _toast;
        private DateTime _toastUntil;
        private Point _dragStart;
        private Image _thumb;
        private string _thumbUrl;

        public string TemplateId => _tpl?.Str("id");

        private Screen _screen;
        private bool _windowed;

        public DeckForm(PulseApp app, Screen screen, string templateId, bool windowed = false)
        {
            _app = app;
            _screen = screen;
            Text = "PulseDeck";
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(320, 200);
            SetWindowed(windowed);
            KeyPreview = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Icon = Tray.TrayContext.DrawIcon(Color.FromArgb(79, 140, 255));
            TopMost = app.Config.GetBool("native.topmost", false);

            _sub.OnData = (topic, d) =>
            {
                if (IsDisposed) return;
                try { BeginInvoke((Action)(() => OnData(topic, d))); } catch (InvalidOperationException) { }
            };
            _tick.Tick += (s, e) =>
            {
                if (!_dirty && !_playing) return; // rien de nouveau : aucun dessin
                _dirty = false;
                Invalidate();
            };
            _tick.Start();
            ContextMenuStrip = BuildMenu();
            LoadTemplate(templateId);
            _app.Hub.AddLocal(_sub);
            Sync();
        }

        // ------------------------------------------------- plein écran / fenêtre flottante
        /// <summary>Plein écran sur le moniteur choisi, ou fenêtre flottante redimensionnable
        /// (position et taille mémorisées).</summary>
        public void SetWindowed(bool windowed)
        {
            _windowed = windowed;
            if (windowed)
            {
                FormBorderStyle = FormBorderStyle.Sizable;
                ShowInTaskbar = true;
                var saved = ParseBounds(_app.Config.GetString("native.window_bounds", ""));
                var area = _screen.WorkingArea;
                Bounds = saved.HasValue && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(saved.Value))
                    ? saved.Value
                    : new Rectangle(area.X + area.Width / 4, area.Y + area.Height / 4, Math.Max(640, area.Width / 2), Math.Max(300, area.Height / 2));
            }
            else
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                Bounds = _screen.Bounds;
            }
            _app.Config.Set("native.mode", windowed ? "window" : "fullscreen");
            Invalidate();
        }

        private static Rectangle? ParseBounds(string s)
        {
            var p = (s ?? "").Split(',');
            if (p.Length != 4) return null;
            if (int.TryParse(p[0], out int x) && int.TryParse(p[1], out int y) && int.TryParse(p[2], out int w) && int.TryParse(p[3], out int h) && w >= 320 && h >= 200)
                return new Rectangle(x, y, w, h);
            return null;
        }

        private void SaveBounds()
        {
            if (_windowed && WindowState == FormWindowState.Normal)
                _app.Config.Set("native.window_bounds", $"{Left},{Top},{Width},{Height}");
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            SaveBounds();
        }

        // ---------------------------------------------------------------- profils
        private void LoadTemplate(string id)
        {
            _tpl = _app.Templates.Get(id) ?? _app.Templates.Get(_app.Config.GetString("dashboard.template", "gaming-paysage"))
                   ?? _app.Templates.List().Select(t => _app.Templates.Get(t.Str("id"))).FirstOrDefault()
                   ?? new JObj { ["id"] = "vide", ["name"] = "Vide", ["widgets"] = new List<object>() };
            _theme = DeckTheme.Get(_app.Config.GetString("native.theme", "") is string t && t.Length > 0 ? t : _tpl.Str("theme"));
            BackColor = _theme.Bg;
            _hist.Clear();
            _app.Config.Set("native.template", _tpl.Str("id"));
        }

        private void Switch(int delta)
        {
            var list = _app.Templates.List();
            if (list.Count < 2) return;
            int i = Math.Max(0, list.FindIndex(t => t.Str("id") == TemplateId));
            var next = list[(i + delta + list.Count) % list.Count].Str("id");
            LoadTemplate(next);
            Sync();
            Toast(_tpl.Str("name"));
            Invalidate();
        }

        private IEnumerable<JObj> Widgets => (_tpl.Get("widgets") as List<object> ?? new List<object>()).OfType<JObj>();

        /// <summary>Topics nécessaires aux widgets affichés (les autres collecteurs restent en veille).</summary>
        private void Sync()
        {
            var topics = new HashSet<string>(StringComparer.Ordinal) { "templates" };
            foreach (var w in Widgets)
            {
                var o = w.Obj("options") ?? new JObj();
                var keys = new List<string>();
                if (o.Str("metric") is string m0) keys.Add(m0);
                if (o.Get("metrics") is List<object> ms) keys.AddRange(ms.OfType<string>());
                switch (w.Str("type"))
                {
                    case "gauge": case "value": case "card": topics.Add("sensors"); foreach (var t in DeckMetrics.Needs(keys)) topics.Add(t); break;
                    case "chart": topics.Add("sensors"); topics.Add("history"); foreach (var t in DeckMetrics.Needs(keys)) topics.Add(t); break;
                    case "cores": topics.Add("sensors"); topics.Add("cores"); break;
                    case "mixer": topics.Add("mixer"); break;
                    case "obs": topics.Add("obs"); break;
                    case "fps": topics.Add("sensors"); topics.Add("fps"); break;
                    case "clock": topics.Add("clock"); break;
                    case "htop": topics.Add("htop"); break;
                    case "selfmon": topics.Add("selfmon"); break;
                    case "media": topics.Add("media"); topics.Add("audio"); break;
                    case "discord": topics.Add("discord"); break;
                    case "button":
                        var k = o.Obj("action")?.Str("kind") ?? "";
                        if (k.StartsWith("audio.mic") || k == "audio.master_mute") topics.Add("audio");
                        if (k.StartsWith("discord.")) topics.Add("discord");
                        if (k.StartsWith("obs.")) topics.Add("obs");
                        break;
                }
            }
            _app.Hub.SetLocalTopics(_sub, topics);
        }

        private void OnData(string topic, JObj d)
        {
            if (topic == "templates")
            {
                if (d.Str("changed") == TemplateId) { LoadTemplate(TemplateId); Sync(); Invalidate(); }
                return;
            }
            if (topic == "history")
            {
                foreach (var key in DeckMetrics.All.Keys)
                {
                    var hk = DeckMetrics.Get(key).History;
                    if (hk != null && d.Obj("series")?.Get(hk) is List<object> s)
                        _hist[key] = s.Select(v => v == null ? (double?)null : Json.ToDouble(v)).ToList();
                }
                _dirty = true;
                return;
            }
            _data[topic] = d;
            if (topic == "sensors") DeckMetrics.LearnHw(d);
            if (topic == "sensors")
                foreach (var key in DeckMetrics.All.Keys.Where(k => DeckMetrics.Get(k).History != null))
                {
                    if (!_hist.TryGetValue(key, out var list)) _hist[key] = list = new List<double?>();
                    list.Add(DeckMetrics.Value(d, key, null));
                    if (list.Count > 900) list.RemoveRange(0, list.Count - 900);
                }
            if (topic == "media")
            {
                _mediaClock.Restart();
                _playing = d.Str("status") == "playing"; // progression redessinée chaque seconde
                LoadThumb(d.Str("thumb"));
            }
            _dirty = true;
        }

        private void LoadThumb(string url)
        {
            if (url == _thumbUrl) return;
            _thumbUrl = url;
            _thumb?.Dispose();
            _thumb = null;
            var bytes = _app.Smtc.Thumb;
            if (url == null || bytes == null) return;
            try
            {
                using (var ms = new MemoryStream(bytes))
                using (var img = Image.FromStream(ms, false, false)) // en-tête lu sans décoder toute l'image
                {
                    if (img.Width <= 0 || img.Height <= 0 || (long)img.Width * img.Height > 16_000_000) return;
                    // Copie réduite (≤ 512 px) : mémoire bornée quelle que soit la pochette
                    double k = Math.Min(1.0, 512.0 / Math.Max(img.Width, img.Height));
                    var bmp = new Bitmap(Math.Max(1, (int)(img.Width * k)), Math.Max(1, (int)(img.Height * k)));
                    using (var g = Graphics.FromImage(bmp)) g.DrawImage(img, 0, 0, bmp.Width, bmp.Height);
                    _thumb = bmp;
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is OverflowException || ex is OutOfMemoryException || ex is System.Runtime.InteropServices.ExternalException)
            {
                _thumb = null;
            }
        }

        private void Toast(string text)
        {
            _toast = text;
            _toastUntil = DateTime.UtcNow.AddSeconds(2);
            var t = new Timer { Interval = 2100 };
            t.Tick += (s, e) => { t.Dispose(); Invalidate(); };
            t.Start();
        }

        // -------------------------------------------------------------------- menu
        private ContextMenuStrip BuildMenu()
        {
            var menu = new ContextMenuStrip();
            menu.Opening += (s, e) =>
            {
                menu.Items.Clear();
                var profiles = new ToolStripMenuItem("Profil");
                foreach (var t in _app.Templates.List())
                {
                    string id = t.Str("id");
                    profiles.DropDownItems.Add(new ToolStripMenuItem(t.Str("name"), null, (a, b) => { LoadTemplate(id); Sync(); Invalidate(); }) { Checked = id == TemplateId });
                }
                menu.Items.Add(profiles);
                var themes = new ToolStripMenuItem("Thème");
                var names = new Dictionary<string, string> { ["dark"] = "Sombre", ["light"] = "Clair", ["oled"] = "OLED", ["neon"] = "Néon", ["cyberpunk"] = "Cyberpunk" };
                themes.DropDownItems.Add(new ToolStripMenuItem("Thème du profil", null, (a, b) => SetTheme("")) { Checked = string.IsNullOrEmpty(_app.Config.GetString("native.theme", "")) });
                foreach (var n in DeckTheme.Order)
                {
                    string id = n;
                    themes.DropDownItems.Add(new ToolStripMenuItem(names[n], null, (a, b) => SetTheme(id)) { Checked = _app.Config.GetString("native.theme", "") == n });
                }
                menu.Items.Add(themes);
                menu.Items.Add(new ToolStripMenuItem(_windowed ? "Plein écran (F11)" : "Fenêtre flottante (F11)", null, (a, b) => SetWindowed(!_windowed)));
                menu.Items.Add(new ToolStripMenuItem("Toujours au premier plan", null, (a, b) => { TopMost = !TopMost; _app.Config.Set("native.topmost", TopMost); }) { Checked = TopMost });
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("Fermer (Échap)", null, (a, b) => Close());
            };
            return menu;
        }

        private void SetTheme(string name)
        {
            _app.Config.Set("native.theme", name);
            _theme = DeckTheme.Get(name.Length > 0 ? name : _tpl.Str("theme"));
            BackColor = _theme.Bg;
            Invalidate();
        }

        // ------------------------------------------------------------------ entrées
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) Close();
            else if (e.KeyCode == Keys.F11) SetWindowed(!_windowed);
            else if (e.KeyCode == Keys.Right) Switch(1);
            else if (e.KeyCode == Keys.Left) Switch(-1);
            base.OnKeyDown(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            _dragStart = e.Location;
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            int dx = e.X - _dragStart.X, dy = e.Y - _dragStart.Y;
            // Glisser (écran tactile ou souris) : profil suivant / précédent
            if (Math.Abs(dx) > 120 && Math.Abs(dx) > 2 * Math.Abs(dy)) { Switch(dx < 0 ? 1 : -1); return; }
            foreach (var hit in _hits.AsEnumerable().Reverse())
                if (hit.Key.Contains(e.Location)) { hit.Value(e.Location); return; }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (ModifierKeys.HasFlag(Keys.Shift)) Switch(e.Delta < 0 ? 1 : -1);
        }

        private async void RunAction(JObj action, string pressedId)
        {
            if (action == null) return;
            _pressed = pressedId;
            Invalidate();
            var flash = new Timer { Interval = 180 };
            flash.Tick += (s, e) => { flash.Dispose(); _pressed = null; Invalidate(); };
            flash.Start();
            string kind = action.Str("kind");
            if (kind == "ui.switch_theme")
            {
                string t = action.Str("theme");
                if (t == "next" || string.IsNullOrEmpty(t)) t = DeckTheme.Order[(Array.IndexOf(DeckTheme.Order, _theme.Name) + 1) % DeckTheme.Order.Length];
                SetTheme(t);
                return;
            }
            if (kind == "ui.switch_template") { LoadTemplate(action.Str("template")); Sync(); Invalidate(); return; }
            try { await _app.Actions.RunAsync(action); }
            catch (Exception ex) { Toast(ex.GetBaseException().Message); Invalidate(); }
        }

        // ------------------------------------------------------------------- rendu
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(_theme.Bg);
            _hits.Clear();

            var grid = _tpl.Obj("grid") ?? new JObj();
            int cols = Math.Max(1, (int)grid.Num("columns", 12)), rows = Math.Max(1, (int)grid.Num("rows", 6));
            float pad = Math.Max(6, ClientSize.Height / 120f), gap = pad;
            float cw = (ClientSize.Width - 2 * pad - (cols - 1) * gap) / cols;
            float ch = (ClientSize.Height - 2 * pad - (rows - 1) * gap) / rows;
            float k = Math.Max(0.7f, Math.Min(2.6f, Math.Min(cw, ch) / 70f)); // échelle des textes

            foreach (var w in Widgets)
            {
                float x = pad + (float)w.Num("x") * (cw + gap), y = pad + (float)w.Num("y") * (ch + gap);
                float ww = (float)w.Num("w", 1) * cw + ((float)w.Num("w", 1) - 1) * gap, hh = (float)w.Num("h", 1) * ch + ((float)w.Num("h", 1) - 1) * gap;
                var r = new RectangleF(x, y, ww, hh);
                try { DrawWidget(g, w, r, k); }
                catch (Exception ex) { Log.Debug("Rendu natif " + w.Str("type") + " : " + ex.Message); }
            }

            if (_toast != null && DateTime.UtcNow < _toastUntil)
            {
                using (var f = new Font("Segoe UI", 14 * k / 1.4f))
                {
                    var size = g.MeasureString(_toast, f);
                    var tr = new RectangleF((ClientSize.Width - size.Width) / 2 - 16, ClientSize.Height - size.Height - 40, size.Width + 32, size.Height + 14);
                    using (var p = Rounded(tr, 10)) using (var b = new SolidBrush(_theme.Surface2)) g.FillPath(b, p);
                    using (var b = new SolidBrush(_theme.Text)) g.DrawString(_toast, f, b, tr.X + 16, tr.Y + 7);
                }
            }
        }

        // -------------------------------------------------------------- utilitaires
        private static GraphicsPath Rounded(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            rad = Math.Max(0.5f, Math.Min(rad, Math.Min(r.Width, r.Height) / 2));
            p.AddArc(r.X, r.Y, 2 * rad, 2 * rad, 180, 90);
            p.AddArc(r.Right - 2 * rad, r.Y, 2 * rad, 2 * rad, 270, 90);
            p.AddArc(r.Right - 2 * rad, r.Bottom - 2 * rad, 2 * rad, 2 * rad, 0, 90);
            p.AddArc(r.X, r.Bottom - 2 * rad, 2 * rad, 2 * rad, 90, 90);
            p.CloseFigure();
            return p;
        }

        private GraphicsPath PanelPath(RectangleF r)
        {
            if (!_theme.Clipped) return Rounded(r, _theme.Radius);
            float c = 14;
            var p = new GraphicsPath();
            p.AddLines(new[] { new PointF(r.X, r.Y), new PointF(r.Right - c, r.Y), new PointF(r.Right, r.Y + c), new PointF(r.Right, r.Bottom),
                               new PointF(r.X + c, r.Bottom), new PointF(r.X, r.Bottom - c) });
            p.CloseFigure();
            return p;
        }

        /// <summary>Plus grande police qui fait tenir le texte dans la largeur et la hauteur données.</summary>
        private Font Fit(Graphics g, string text, float maxW, float maxH, FontStyle style, bool num)
        {
            float size = Math.Max(6f, maxH);
            var f = F(size, style, num);
            float w = g.MeasureString(text, f).Width;
            if (w > maxW)
            {
                f.Dispose();
                f = F(size * maxW / w * 0.98f, style, num);
            }
            return f;
        }

        private Font F(float size, FontStyle style = FontStyle.Regular, bool num = false) =>
            new Font(num && _theme.Mono ? "Consolas" : "Segoe UI", Math.Max(6f, size), style, GraphicsUnit.Pixel);

        private void DrawText(Graphics g, string s, Font f, Color c, RectangleF r, StringAlignment h = StringAlignment.Near, StringAlignment v = StringAlignment.Near)
        {
            using (var b = new SolidBrush(c))
            using (var sf = new StringFormat { Alignment = h, LineAlignment = v, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(s ?? "", f, b, r, sf);
        }

        private Color AlertColor(string state, Color normal) => state == "crit" ? _theme.Crit : state == "warn" ? _theme.Warn : normal;

        /// <summary>Panneau + titre + sous-titre ; renvoie la zone de contenu.</summary>
        private RectangleF DrawPanel(Graphics g, RectangleF r, string title, string subtitle, string state, JObj o, float k, Color? surface = null)
        {
            Color bg = surface ?? (DeckTheme.TryParse(o.Str("background"), out var c) ? c : _theme.Surface);
            using (var p = PanelPath(r))
            {
                using (var b = new SolidBrush(bg)) g.FillPath(b, p);
                Color border = state == "" ? _theme.Border : AlertColor(state, _theme.Border);
                using (var pen = new Pen(border, state == "" ? 1f : 2f)) g.DrawPath(pen, p);
                if (_theme.Clipped) using (var pen = new Pen(state == "crit" ? _theme.Crit : Accent(o), 3f)) g.DrawLine(pen, r.X + 1.5f, r.Y, r.X + 1.5f, r.Bottom - 14);
            }
            float px = 10 * k / 1.3f + 4, py = 8 * k / 1.3f + 3;
            var inner = new RectangleF(r.X + px, r.Y + py, r.Width - 2 * px, r.Height - 2 * py);
            if (!string.IsNullOrEmpty(title))
            {
                using (var f = F(11 * k, FontStyle.Bold))
                {
                    string t = (_theme.Clipped ? "// " : "") + title.ToUpper(Fr);
                    DrawText(g, t, f, _theme.Clipped ? Accent(o) : _theme.Muted, new RectangleF(inner.X, inner.Y, inner.Width, f.Height + 2));
                    inner.Y += f.Height + 1; inner.Height -= f.Height + 1;
                }
            }
            if (!string.IsNullOrEmpty(subtitle) && o.Str("subtitle") != "none")
            {
                using (var f = F(10 * k))
                {
                    DrawText(g, subtitle, f, DeckTheme.Mix(_theme.Muted, Accent(o), 0.45f), new RectangleF(inner.X, inner.Y, inner.Width, f.Height + 2));
                    inner.Y += f.Height + 2; inner.Height -= f.Height + 2;
                }
            }
            return inner;
        }

        private Color Accent(JObj o) => DeckTheme.TryParse(o?.Str("color"), out var c) ? c : _theme.Accent;

        private string Sub(JObj o, string key)
        {
            string s = o.Str("subtitle");
            if (s == "none") return null;
            if (!string.IsNullOrEmpty(s) && s != "auto") return s;
            return _data.TryGetValue("sensors", out var f) ? DeckMetrics.Device(f, key, o.Str("gpu")) : null;
        }

        // ------------------------------------------------------------------ widgets
        private void DrawWidget(Graphics g, JObj w, RectangleF r, float k)
        {
            var o = w.Obj("options") ?? new JObj();
            _data.TryGetValue("sensors", out var frame);
            switch (w.Str("type"))
            {
                case "gauge": DrawGauge(g, o, r, k, frame); break;
                case "value": DrawValue(g, o, r, k, frame); break;
                case "card": DrawCard(g, o, r, k, frame); break;
                case "chart": DrawChart(g, o, r, k, frame); break;
                case "clock": DrawClock(g, o, r, k); break;
                case "fps": DrawFps(g, o, r, k, frame); break;
                case "htop": DrawHtop(g, o, r, k); break;
                case "selfmon": DrawSelfmon(g, o, r, k); break;
                case "media": DrawMedia(g, o, r, k); break;
                case "button": DrawButton(g, w, o, r, k); break;
                case "discord": DrawDiscord(g, o, r, k); break;
                case "cores": DrawCores(g, o, r, k, frame); break;
                case "mixer": DrawMixer(g, o, r, k); break;
                case "obs": DrawObs(g, o, r, k); break;
                default: DrawPanel(g, r, w.Str("type"), null, "", o, k); break;
            }
        }

        private void DrawGauge(Graphics g, JObj o, RectangleF r, float k, JObj frame)
        {
            string key = o.Str("metric") ?? "cpu.load";
            var d = DeckMetrics.Get(key);
            double? v = DeckMetrics.Value(frame, key, o.Str("gpu"));
            string state = DeckMetrics.State(v, key, o);
            var c = DrawPanel(g, r, o.Str("label") ?? d.Label, Sub(o, key), state, o, k);
            float size = Math.Min(c.Width, c.Height) * 0.92f;
            var arc = new RectangleF(c.X + (c.Width - size) / 2, c.Y + (c.Height - size) / 2, size, size);
            float stroke = Math.Max(4, size * 0.075f);
            arc.Inflate(-stroke / 2, -stroke / 2);
            double min = o.Get("min") != null ? o.Num("min") : d.Min ?? 0, max = o.Get("max") != null ? o.Num("max") : d.Max ?? 100;
            float frac = v.HasValue ? (float)Math.Max(0, Math.Min(1, (v.Value - min) / (max - min == 0 ? 1 : max - min))) : 0;
            using (var pen = new Pen(_theme.Track, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(pen, arc, 135, 270);
            if (frac > 0.002f)
                using (var pen = new Pen(AlertColor(state, Accent(o)), stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(pen, arc, 135, 270 * frac);
            using (var f = F(size * 0.24f, FontStyle.Bold, true))
                DrawText(g, DeckMetrics.Format(v, key), f, AlertColor(state, _theme.Text), new RectangleF(arc.X, arc.Y + arc.Height * 0.28f, arc.Width, f.Height), StringAlignment.Center);
            using (var f = F(size * 0.1f))
                DrawText(g, o.Str("unit") ?? d.Unit, f, _theme.Muted, new RectangleF(arc.X, arc.Y + arc.Height * 0.55f, arc.Width, f.Height), StringAlignment.Center);
            using (var f = F(size * 0.085f))
                DrawText(g, d.Long, f, _theme.Muted, new RectangleF(arc.X - 10, arc.Bottom - f.Height * 1.2f, arc.Width + 20, f.Height), StringAlignment.Center);
        }

        private void DrawValue(Graphics g, JObj o, RectangleF r, float k, JObj frame)
        {
            string key = o.Str("metric") ?? "cpu.load";
            var d = DeckMetrics.Get(key);
            double? v = DeckMetrics.Value(frame, key, o.Str("gpu"));
            string state = DeckMetrics.State(v, key, o);
            var c = DrawPanel(g, r, o.Str("label") ?? d.Long, Sub(o, key), state, o, k);
            int? digits = o.Get("digits") != null ? (int?)o.Num("digits") : null;
            using (var f = F(Math.Min(c.Height * 0.7f, c.Width * 0.32f), FontStyle.Bold, true))
            using (var fu = F(f.Size * 0.45f))
            {
                string txt = DeckMetrics.Format(v, key, digits);
                var sz = g.MeasureString(txt, f);
                float y = c.Y + (c.Height - f.Height) / 2;
                DrawText(g, txt, f, AlertColor(state, _theme.Text), new RectangleF(c.X, y, c.Width, f.Height));
                DrawText(g, o.Str("unit") ?? d.Unit, fu, _theme.Muted, new RectangleF(c.X + sz.Width - f.Size * 0.15f, y + f.Height - fu.Height * 1.25f, c.Width, fu.Height));
            }
        }

        private void DrawCard(Graphics g, JObj o, RectangleF r, float k, JObj frame)
        {
            string kind = o.Str("kind") ?? "cpu";
            var titles = new Dictionary<string, string> { ["cpu"] = "Processeur", ["gpu"] = "Carte graphique", ["ram"] = "Mémoire" };
            var rowsData = new List<Tuple<string, string, double?, string>>();
            string name = "";
            string worst = "";
            Func<double?, string, string> fmt = (v, u) => v.HasValue ? v.Value.ToString("N0", Fr) + " " + u : "--";
            if (frame != null)
            {
                if (kind == "cpu" && frame.Obj("cpu") is JObj c)
                {
                    name = DeckMetrics.ShortName(c.Str("name"));
                    double? load = N(c, "load"), temp = N(c, "temp");
                    rowsData.Add(Tuple.Create("Charge", fmt(load, "%"), load / 100, DeckMetrics.State(load, "cpu.load", o)));
                    rowsData.Add(Tuple.Create("Temp", fmt(temp, "°C"), temp / 100, DeckMetrics.State(temp, "cpu.temp", o)));
                    rowsData.Add(Tuple.Create("Fréq", fmt(N(c, "clock_mhz"), "MHz"), (double?)null, ""));
                    rowsData.Add(Tuple.Create("Conso", fmt(N(c, "power_w"), "W"), (double?)null, ""));
                }
                else if (kind == "gpu" && DeckMetrics.GpuOf(frame, o.Str("gpu")) is JObj gp)
                {
                    name = DeckMetrics.ShortName(gp.Str("name"));
                    double? load = N(gp, "load"), temp = N(gp, "temp"), vu = N(gp, "vram_used_mb"), vt = N(gp, "vram_total_mb");
                    rowsData.Add(Tuple.Create("Charge", fmt(load, "%"), load / 100, DeckMetrics.State(load, "gpu.load", o)));
                    rowsData.Add(Tuple.Create("Temp", fmt(temp, "°C"), temp / 100, DeckMetrics.State(temp, "gpu.temp", o)));
                    rowsData.Add(Tuple.Create("VRAM", vu.HasValue ? $"{vu / 1024:0.0}/{vt / 1024:0} Go" : "--", vt > 0 ? vu / vt : null, DeckMetrics.State(N(gp, "vram_pct"), "vram.pct", o)));
                    rowsData.Add(Tuple.Create("Fréq", fmt(N(gp, "clock_mhz"), "MHz"), (double?)null, ""));
                    rowsData.Add(Tuple.Create("Conso", fmt(N(gp, "power_w"), "W"), (double?)null, ""));
                    if (N(gp, "fan_pct") == null && N(gp, "fan_rpm") != null)
                        rowsData.Add(Tuple.Create("Ventilo", fmt(N(gp, "fan_rpm"), "tr/min"), (double?)Math.Min(1, N(gp, "fan_rpm").Value / 3500), ""));
                    else
                        rowsData.Add(Tuple.Create("Ventilo", fmt(N(gp, "fan_pct"), "%"), N(gp, "fan_pct") / 100, ""));
                }
                else if (kind == "ram" && frame.Obj("ram") is JObj rm)
                {
                    double? pct = N(rm, "pct"), used = N(rm, "used_gb"), total = N(rm, "total_gb");
                    name = total.HasValue ? $"{Math.Round(total.Value)} Go" + (N(rm, "speed_mts") is double s ? $" @ {s:0} MT/s" : "") : "";
                    rowsData.Add(Tuple.Create("Utilisée", fmt(pct, "%"), pct / 100, DeckMetrics.State(pct, "ram.pct", o)));
                    rowsData.Add(Tuple.Create("Go", used.HasValue ? $"{used:0.0}/{total:0} Go" : "--", total > 0 ? used / total : null, ""));
                    rowsData.Add(Tuple.Create("Vitesse", fmt(N(rm, "speed_mts"), "MT/s"), (double?)null, ""));
                }
            }
            foreach (var row in rowsData) if (row.Item4 == "crit" || (row.Item4 == "warn" && worst == "")) worst = row.Item4;
            string sub = o.Str("subtitle") == "none" ? null : !string.IsNullOrEmpty(o.Str("subtitle")) && o.Str("subtitle") != "auto" ? o.Str("subtitle") : name;
            var area = DrawPanel(g, r, o.Str("label") ?? titles[kind], sub, worst, o, k);
            if (rowsData.Count == 0) return;
            float rh = Math.Min(area.Height / rowsData.Count, 26 * k);
            float y = area.Y + (area.Height - rh * rowsData.Count) / 2;
            using (var fk = F(Math.Min(rh * 0.42f, 12 * k)))
            using (var fv = F(Math.Min(rh * 0.5f, 14 * k), FontStyle.Bold, true))
            {
                float labelW = area.Width * 0.22f, valueW = area.Width * 0.32f, barW = area.Width - labelW - valueW - 12;
                foreach (var row in rowsData)
                {
                    DrawText(g, row.Item1.ToUpper(Fr), fk, _theme.Muted, new RectangleF(area.X, y, labelW, rh), StringAlignment.Near, StringAlignment.Center);
                    var bar = new RectangleF(area.X + labelW + 4, y + rh / 2 - 3, barW, 6);
                    using (var b = new SolidBrush(_theme.Track)) using (var p = Rounded(bar, 3)) g.FillPath(b, p);
                    if (row.Item3.HasValue && row.Item3 > 0)
                    {
                        var fill = new RectangleF(bar.X, bar.Y, (float)(bar.Width * Math.Min(1, row.Item3.Value)), bar.Height);
                        using (var b = new SolidBrush(AlertColor(row.Item4, Accent(o)))) using (var p = Rounded(fill, 3)) g.FillPath(b, p);
                    }
                    DrawText(g, row.Item2, fv, AlertColor(row.Item4, _theme.Text), new RectangleF(area.Right - valueW, y, valueW, rh), StringAlignment.Far, StringAlignment.Center);
                    y += rh;
                }
            }
        }

        private static double? N(JObj o, string key) => o?.Get(key) == null ? (double?)null : Json.ToDouble(o.Get(key));

        private void DrawChart(Graphics g, JObj o, RectangleF r, float k, JObj frame)
        {
            var keys = (o.Get("metrics") as List<object>)?.OfType<string>().Take(4).ToList();
            if (keys == null || keys.Count == 0) keys = new List<string> { "cpu.load", "gpu.load" };
            bool same = keys.All(x => x.Split('.')[0] == keys[0].Split('.')[0]);
            var c = DrawPanel(g, r, o.Str("label") ?? "Historique", same ? Sub(o, keys[0]) : null, "", o, k);
            int window = (int)Math.Max(30, Math.Min(900, o.Num("window", 120)));
            float legendH;
            using (var fl = F(10.5f * k)) legendH = fl.Height * (keys.Count > 2 && c.Width < 420 ? 2 : 1) + 4;
            var plot = new RectangleF(c.X, c.Y + 2, c.Width, c.Height - legendH - 4);
            bool pct = keys.All(x => DeckMetrics.Get(x).Max == 100);
            double max = 100;
            if (!pct)
            {
                max = 10;
                foreach (var key in keys) if (_hist.TryGetValue(key, out var l)) foreach (var v in l.Skip(Math.Max(0, l.Count - window))) if (v > max) max = v.Value;
                max = Math.Ceiling(max * 1.15 / 10) * 10;
            }
            using (var pen = new Pen(Color.FromArgb(70, _theme.Border)) { DashStyle = DashStyle.Dash })
                foreach (var f in new[] { 0.25f, 0.5f, 0.75f }) g.DrawLine(pen, plot.X, plot.Y + plot.Height * f, plot.Right, plot.Y + plot.Height * f);
            var colors = _theme.Series;
            if (DeckTheme.TryParse(o.Str("color"), out var own)) colors[0] = own;
            for (int s = 0; s < keys.Count; s++)
            {
                if (!_hist.TryGetValue(keys[s], out var list) || list.Count < 2) continue;
                var pts = new List<PointF>();
                int start = Math.Max(0, list.Count - window), offset = window - (list.Count - start);
                using (var pen = new Pen(colors[s], Math.Max(1.5f, 2 * k / 1.3f)) { LineJoin = LineJoin.Round })
                {
                    for (int i = start; i < list.Count; i++)
                    {
                        if (!list[i].HasValue) { if (pts.Count > 1) g.DrawLines(pen, pts.ToArray()); pts.Clear(); continue; }
                        float px = plot.X + (i - start + offset) / (float)(window - 1) * plot.Width;
                        float py = plot.Bottom - (float)(Math.Max(0, Math.Min(max, list[i].Value)) / max) * plot.Height;
                        pts.Add(new PointF(px, py));
                    }
                    if (pts.Count > 1) g.DrawLines(pen, pts.ToArray());
                }
            }
            using (var fl = F(10.5f * k))
            using (var fb = F(10.5f * k, FontStyle.Bold, true))
            {
                float x = c.X, y = c.Bottom - legendH + 2;
                for (int s = 0; s < keys.Count; s++)
                {
                    var d = DeckMetrics.Get(keys[s]);
                    double? v = DeckMetrics.Value(frame, keys[s], o.Str("gpu"));
                    string label = d.Long + " ", val = DeckMetrics.Format(v, keys[s]) + (d.Unit == "%" ? "%" : "");
                    float lw = g.MeasureString(label, fl).Width, vw = g.MeasureString(val, fb).Width;
                    if (x + 14 + lw + vw > c.Right && x > c.X) { x = c.X; y += fl.Height; }
                    using (var b = new SolidBrush(colors[s])) g.FillRectangle(b, x, y + fl.Height / 2 - 1.5f, 10, 3);
                    using (var b = new SolidBrush(_theme.Muted)) g.DrawString(label, fl, b, x + 14, y);
                    using (var b = new SolidBrush(_theme.Text)) g.DrawString(val, fb, b, x + 14 + lw + 2, y);
                    x += 14 + lw + vw + 16;
                }
            }
        }

        private void DrawClock(Graphics g, JObj o, RectangleF r, float k)
        {
            var c = DrawPanel(g, r, o.Str("label"), null, "", o, k);
            DateTime now = _data.TryGetValue("clock", out var d) ? DateTimeOffset.FromUnixTimeMilliseconds((long)d.Num("epoch_ms")).ToLocalTime().DateTime : DateTime.Now;
            string time = now.ToString(o.Bool("seconds") ? "HH:mm:ss" : "HH:mm", Fr);
            bool date = o.Get("date") as bool? != false;
            float th = date ? c.Height * 0.62f : c.Height * 0.8f;
            using (var f = Fit(g, time, c.Width * 0.96f, th, FontStyle.Bold, true))
                DrawText(g, time, f, _theme.Text, new RectangleF(c.X, c.Y, c.Width, date ? c.Height * 0.72f : c.Height), StringAlignment.Center, StringAlignment.Center);
            if (date)
                using (var f = F(Math.Min(13 * k, c.Height * 0.16f)))
                    DrawText(g, now.ToString("dddd d MMMM", Fr), f, _theme.Muted, new RectangleF(c.X, c.Y + c.Height * 0.72f, c.Width, c.Height * 0.28f), StringAlignment.Center, StringAlignment.Center);
        }

        private void DrawFps(Graphics g, JObj o, RectangleF r, float k, JObj frame)
        {
            var fps = frame?.Obj("fps");
            var c = DrawPanel(g, r, o.Str("label") ?? "FPS", Sub(o, "fps.avg"), "", o, k);
            double? avg = N(fps, "avg"), low = N(fps, "low1");
            using (var f = Fit(g, avg.HasValue ? Math.Round(avg.Value).ToString(Fr) : "000", c.Width * 0.9f, c.Height * 0.55f, FontStyle.Bold, true))
                DrawText(g, avg.HasValue ? Math.Round(avg.Value).ToString(Fr) : "--", f, _theme.Text, new RectangleF(c.X, c.Y, c.Width, c.Height * 0.66f), StringAlignment.Center, StringAlignment.Center);
            using (var f = F(Math.Min(12 * k, c.Height * 0.14f)))
            {
                DrawText(g, "1 % low " + (low.HasValue ? Math.Round(low.Value).ToString(Fr) : "--"), f, _theme.Muted,
                    new RectangleF(c.X, c.Y + c.Height * 0.66f, c.Width, c.Height * 0.17f), StringAlignment.Center, StringAlignment.Center);
                DrawText(g, fps?.Str("src") != null ? "via " + fps.Str("src") : "module FPS inactif", f, _theme.Muted,
                    new RectangleF(c.X, c.Y + c.Height * 0.83f, c.Width, c.Height * 0.17f), StringAlignment.Center, StringAlignment.Center);
            }
        }

        /// <summary>Mélangeur natif : un clic sur la barre règle le volume, un clic sur le nom coupe/rétablit.</summary>
        private void DrawMixer(Graphics g, JObj o, RectangleF r, float k)
        {
            var c = DrawPanel(g, r, o.Str("label") ?? "Mélangeur", null, "", o, k);
            if (!_data.TryGetValue("mixer", out var d) || !(d.Get("apps") is List<object> all)) return;
            var wanted = (o.Get("apps") as List<object>)?.OfType<string>().Select(a => a.ToLowerInvariant().Replace(".exe", "")).ToList() ?? new List<string>();
            bool showSystem = o.Get("showSystem") is bool ss && ss, activeOnly = o.Get("activeOnly") is bool ao && ao;
            var apps = all.OfType<JObj>().Where(a => showSystem || a.Str("process") != "#system")
                .Where(a => wanted.Count > 0 ? wanted.Contains((a.Str("process") ?? "").ToLowerInvariant()) : !activeOnly || a.Bool("active")).ToList();
            using (var f = F(11.5f * k))
            {
                float rh = Math.Max(f.Height * 2.1f, 26 * k), y = c.Y;
                foreach (var a in apps)
                {
                    if (y + rh > c.Bottom + 1) break;
                    string proc = a.Str("process");
                    bool muted = a.Bool("muted");
                    double vol = a.Num("volume");
                    var nameR = new RectangleF(c.X, y, c.Width, f.Height);
                    DrawText(g, a.Str("name") + (muted ? " (muet)" : ""), f, a.Bool("active") ? _theme.Text : _theme.Muted, nameR);
                    var bar = new RectangleF(c.X, y + f.Height + 3 * k, c.Width, Math.Max(4, 6 * k));
                    using (var b = new SolidBrush(_theme.Track)) g.FillRectangle(b, bar);
                    using (var b = new SolidBrush(muted ? _theme.Muted : Accent(o))) g.FillRectangle(b, bar.X, bar.Y, bar.Width * (float)Math.Max(0, Math.Min(1, vol / 100)), bar.Height);
                    var hit = new RectangleF(bar.X, bar.Y - 6 * k, bar.Width, bar.Height + 12 * k);
                    _hits.Add(new KeyValuePair<RectangleF, Action<PointF>>(hit, p => MixerCommand(proc, (float)Math.Max(0, Math.Min(1, (p.X - bar.X) / bar.Width)), false)));
                    _hits.Add(new KeyValuePair<RectangleF, Action<PointF>>(nameR, _ => MixerCommand(proc, null, true)));
                    y += rh;
                }
            }
        }

        private void MixerCommand(string process, float? level, bool toggleMute)
        {
            try
            {
                Media.CoreAudio.SetAppVolume(process, level, null, null, toggleMute);
                _app.Mixer.Invalidate();
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is System.Runtime.InteropServices.COMException)
            {
                Log.Debug("Mélangeur : " + ex.Message);
            }
        }

        private void DrawCores(Graphics g, JObj o, RectangleF r, float k, JObj frame)
        {
            var c = DrawPanel(g, r, o.Str("label") ?? "Cœurs CPU", Sub(o, "cpu.load"), "", o, k);
            if (!(frame?.Obj("cores")?.Get("load") is List<object> loads) || loads.Count == 0) return;
            bool numbers = !(o.Get("numbers") is bool nb) || nb;
            float gap = 3 * k, bw = (c.Width - gap * (loads.Count - 1)) / loads.Count;
            using (var f = F(Math.Max(7, Math.Min(10 * k, bw * 0.5f)), FontStyle.Regular, true))
            {
                float numH = numbers ? f.Height : 0;
                for (int i = 0; i < loads.Count; i++)
                {
                    double v = Json.ToDouble(loads[i], 0);
                    var bar = new RectangleF(c.X + i * (bw + gap), c.Y, bw, c.Height - numH);
                    using (var b = new SolidBrush(_theme.Track)) g.FillRectangle(b, bar);
                    float hgt = bar.Height * (float)Math.Max(0, Math.Min(1, v / 100));
                    string st = DeckMetrics.State(v, "cpu.load", o);
                    using (var b = new SolidBrush(AlertColor(st, Accent(o)))) g.FillRectangle(b, bar.X, bar.Bottom - hgt, bar.Width, hgt);
                    if (numbers) DrawText(g, v.ToString("0", Fr), f, _theme.Muted, new RectangleF(bar.X - 4, bar.Bottom, bar.Width + 8, numH), StringAlignment.Center);
                }
            }
        }

        private void DrawHtop(Graphics g, JObj o, RectangleF r, float k)
        {
            var c = DrawPanel(g, r, o.Str("label") ?? "Applications", null, "", o, k);
            if (!_data.TryGetValue("htop", out var d) || !(d.Get("items") is List<object> items)) return;
            string sort = o.Str("sortBy") ?? "cpu";
            int count = (int)Math.Max(1, Math.Min(30, o.Num("count", 8)));
            Func<JObj, double> key = sort == "ram" ? (Func<JObj, double>)(x => x.Num("ram_mb")) : sort == "disk" ? (x => x.Num("disk_kbps")) : (x => x.Num("cpu"));
            var rows = items.OfType<JObj>().OrderByDescending(key).Take(count).ToList();
            using (var fh = F(10 * k, FontStyle.Bold))
            using (var fr = F(11.5f * k, FontStyle.Regular, true))
            {
                float rh = Math.Min((c.Height - fh.Height) / Math.Max(1, count), fr.Height * 1.35f);
                float nameW = c.Width * 0.46f, colW = (c.Width - nameW) / 3;
                string[] heads = { "CPU", "RAM", "DISQUE" };
                string[] keys = { "cpu", "ram", "disk" };
                DrawText(g, "NOM", fh, _theme.Muted, new RectangleF(c.X, c.Y, nameW, fh.Height));
                for (int i = 0; i < 3; i++)
                {
                    var hr = new RectangleF(c.X + nameW + i * colW, c.Y, colW, fh.Height);
                    DrawText(g, heads[i], fh, keys[i] == sort ? Accent(o) : _theme.Muted, hr, StringAlignment.Far);
                    string kk = keys[i];
                    _hits.Add(new KeyValuePair<RectangleF, Action<PointF>>(hr, _ => { o["sortBy"] = kk; Invalidate(); }));
                }
                float y = c.Y + fh.Height + 2;
                foreach (var x in rows)
                {
                    if (y + rh > c.Bottom + 1) break;
                    using (var pen = new Pen(_theme.Border)) g.DrawLine(pen, c.X, y, c.Right, y);
                    string name = (x.Str("name") ?? "?").Replace(".exe", "") + (x.Num("count") > 1 ? $" ×{x.Num("count"):0}" : "");
                    DrawText(g, name, fr, _theme.Text, new RectangleF(c.X, y, nameW, rh), StringAlignment.Near, StringAlignment.Center);
                    double ram = x.Num("ram_mb"), disk = x.Num("disk_kbps");
                    string[] vals =
                    {
                        x.Num("cpu").ToString("0.0", Fr) + "%",
                        ram >= 1024 ? (ram / 1024).ToString("0.0", Fr) + " Go" : ram.ToString("0", Fr) + " Mo",
                        disk >= 1024 ? (disk / 1024).ToString("0.0", Fr) + " Mo/s" : disk.ToString("0", Fr) + " Ko/s",
                    };
                    for (int i = 0; i < 3; i++)
                        DrawText(g, vals[i], fr, _theme.Text, new RectangleF(c.X + nameW + i * colW, y, colW, rh), StringAlignment.Far, StringAlignment.Center);
                    y += rh;
                }
            }
        }

        private void DrawSelfmon(Graphics g, JObj o, RectangleF r, float k)
        {
            var c = DrawPanel(g, r, o.Str("label") ?? "PulseDeck · consommation", null, "", o, k);
            if (!_data.TryGetValue("selfmon", out var d)) return;
            string[] labels = { "CPU", "RAM PRIVÉE", "WORKING SET", "THREADS", "ÉCRANS" };
            string[] vals =
            {
                d.Num("cpu_pct").ToString("0.00", Fr) + " %", d.Num("private_mb").ToString("0.0", Fr) + " Mo",
                d.Num("working_set_mb").ToString("0.0", Fr) + " Mo", d.Num("threads").ToString("0", Fr), d.Obj("websocket")?.Num("clients").ToString("0", Fr) ?? "--",
            };
            float kw = c.Width / labels.Length;
            using (var fk = F(9.5f * k)) using (var fv = F(14 * k, FontStyle.Bold, true))
            {
                for (int i = 0; i < labels.Length; i++)
                {
                    var box = new RectangleF(c.X + i * kw, c.Y, kw - 6, fk.Height + fv.Height + 8);
                    using (var p = Rounded(box, 8)) using (var b = new SolidBrush(_theme.Surface2)) g.FillPath(b, p);
                    DrawText(g, labels[i], fk, _theme.Muted, new RectangleF(box.X + 6, box.Y + 3, box.Width - 8, fk.Height));
                    DrawText(g, vals[i], fv, _theme.Text, new RectangleF(box.X + 6, box.Y + fk.Height + 3, box.Width - 8, fv.Height));
                }
                if (o.Get("showModules") as bool? == false || !(d.Get("modules") is List<object> mods)) return;
                float y = c.Y + fk.Height + fv.Height + 16;
                using (var fr = F(11 * k))
                    foreach (var m in mods.OfType<JObj>())
                    {
                        if (y + fr.Height > c.Bottom) break;
                        string st = m.Str("status");
                        Color dot = st == "running" ? _theme.Ok : st == "standby" ? _theme.C2 : st == "unavailable" || st == "error" ? _theme.Crit : _theme.Track;
                        using (var b = new SolidBrush(dot)) g.FillEllipse(b, c.X, y + fr.Height / 2 - 3.5f, 7, 7);
                        DrawText(g, (m.Str("parent") != null ? "↳ " : "") + m.Str("label"), fr, _theme.Text, new RectangleF(c.X + 12, y, c.Width * 0.45f, fr.Height));
                        DrawText(g, m.Obj("cost")?.Num("avg_ms").ToString("0.00", Fr) + " ms", fr, _theme.Text, new RectangleF(c.X + c.Width * 0.45f, y, c.Width * 0.15f, fr.Height), StringAlignment.Far);
                        DrawText(g, m.Str("detail") ?? st, fr, _theme.Muted, new RectangleF(c.X + c.Width * 0.63f, y, c.Width * 0.37f, fr.Height));
                        y += fr.Height + 2;
                    }
            }
        }

        private void DrawMedia(Graphics g, JObj o, RectangleF r, float k)
        {
            _data.TryGetValue("media", out var m);
            _data.TryGetValue("audio", out var a);
            bool active = m != null && m.Bool("active");
            string app = active ? m.Str("app") : null;
            var c = DrawPanel(g, r, (o.Str("label") ?? "Lecture en cours") + (app != null ? " · " + app : ""), null, "", o, k);
            float art = Math.Min(c.Height * 0.48f, c.Width * 0.28f);
            var artR = new RectangleF(c.X, c.Y + 2, art, art);
            using (var p = Rounded(artR, 8))
            {
                using (var b = new SolidBrush(_theme.Surface2)) g.FillPath(b, p);
                if (_thumb != null && active) { var st = g.Save(); g.SetClip(p); g.DrawImage(_thumb, artR); g.Restore(st); }
                else SvgIcons.Draw(g, "disc-3", artR.X + art * 0.25f, artR.Y + art * 0.25f, art * 0.5f, _theme.Muted, 1.5f);
            }
            float tx = artR.Right + 12, tw = c.Right - tx;
            using (var ft = F(Math.Min(16 * k, art * 0.22f), FontStyle.Bold))
            using (var fa = F(Math.Min(12.5f * k, art * 0.17f)))
            {
                DrawText(g, active ? m.Str("title") ?? "Titre inconnu" : "Aucune lecture", ft, _theme.Text, new RectangleF(tx, artR.Y, tw, ft.Height + 2));
                string artist = active ? string.Join(" · ", new[] { m.Str("artist"), m.Str("album") }.Where(s => !string.IsNullOrEmpty(s))) : "Lancez une musique ou une vidéo sur le PC";
                DrawText(g, artist, fa, _theme.Muted, new RectangleF(tx, artR.Y + ft.Height + 4, tw, fa.Height + 2));
                // progression interpolée
                double dur = active ? m.Num("duration_s") : 0, pos = active ? m.Num("position_s") : 0;
                if (active && m.Str("status") == "playing") pos += _mediaClock.Elapsed.TotalSeconds;
                if (dur > 0) pos = Math.Min(pos, dur);
                float by = artR.Bottom - fa.Height - 6;
                string sp = dur > 0 || pos > 0 ? Time(pos) : "--:--", sd = dur > 0 ? Time(dur) : "--:--";
                float lw = g.MeasureString("00:00:00", fa).Width * 0.75f;
                DrawText(g, sp, fa, _theme.Muted, new RectangleF(tx, by, lw, fa.Height));
                DrawText(g, sd, fa, _theme.Muted, new RectangleF(c.Right - lw, by, lw, fa.Height), StringAlignment.Far);
                var bar = new RectangleF(tx + lw + 6, by + fa.Height / 2 - 2, tw - 2 * lw - 12, 4);
                using (var b = new SolidBrush(_theme.Track)) g.FillRectangle(b, bar);
                if (dur > 0) using (var b = new SolidBrush(Accent(o))) g.FillRectangle(b, bar.X, bar.Y, (float)(bar.Width * pos / dur), bar.Height);
            }
            // commandes
            float bs = Math.Min(c.Height * 0.2f, c.Width / 7f);
            float cy = artR.Bottom + (c.Bottom - artR.Bottom - (o.Get("showVolume") as bool? == false ? 0 : bs * 0.6f)) / 2 - bs / 2;
            var buttons = new[]
            {
                Tuple.Create("skip-back", "prev", 0.0), Tuple.Create("rotate-ccw", "seek", -10.0),
                Tuple.Create(active && m.Str("status") == "playing" ? "pause" : "play", "play_pause", 0.0),
                Tuple.Create("rotate-cw", "seek", 10.0), Tuple.Create("skip-forward", "next", 0.0),
            };
            float total = buttons.Length * bs + (buttons.Length - 1) * bs * 0.35f, bx = c.X + (c.Width - total) / 2;
            foreach (var bt in buttons)
            {
                bool primary = bt.Item2 == "play_pause";
                var br = new RectangleF(bx, cy, bs, bs);
                if (primary) using (var b = new SolidBrush(Accent(o))) g.FillEllipse(b, br);
                else using (var pen = new Pen(_theme.Border)) g.DrawEllipse(pen, br);
                SvgIcons.Draw(g, bt.Item1, br.X + bs * 0.27f, br.Y + bs * 0.27f, bs * 0.46f, primary ? _theme.Bg : _theme.Text);
                string cmd = bt.Item2; double delta = bt.Item3;
                _hits.Add(new KeyValuePair<RectangleF, Action<PointF>>(br, _ => MediaCmd(cmd, delta)));
                bx += bs * 1.35f;
            }
            if (o.Get("showVolume") as bool? == false) return;
            float vy = c.Bottom - bs * 0.45f;
            double vol = a != null ? a.Num("volume", 0) : 0;
            bool muted = a != null && a.Bool("muted");
            var vb = new RectangleF(c.X + bs * 0.6f, vy - 3, c.Width - bs * 1.4f, 6);
            SvgIcons.Draw(g, muted ? "volume-x" : "volume-2", c.X, vy - bs * 0.2f, bs * 0.4f, muted ? _theme.Crit : _theme.Muted);
            _hits.Add(new KeyValuePair<RectangleF, Action<PointF>>(new RectangleF(c.X, vy - bs * 0.25f, bs * 0.5f, bs * 0.5f), _ => Audio(null, true)));
            using (var b = new SolidBrush(_theme.Track)) using (var p = Rounded(vb, 3)) g.FillPath(b, p);
            using (var b = new SolidBrush(Accent(o))) using (var p = Rounded(new RectangleF(vb.X, vb.Y, (float)(vb.Width * vol / 100), vb.Height), 3)) g.FillPath(b, p);
            using (var f = F(10 * k)) DrawText(g, muted ? "muet" : vol.ToString("0", Fr), f, _theme.Muted, new RectangleF(vb.Right + 4, vy - f.Height / 2, bs * 0.8f, f.Height));
            var hitBar = new RectangleF(vb.X, vb.Y - 10, vb.Width, vb.Height + 20);
            _hits.Add(new KeyValuePair<RectangleF, Action<PointF>>(hitBar, p => Audio(Math.Round((p.X - vb.X) / vb.Width * 100), false)));
        }

        private static string Time(double s)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, s));
            return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        }

        private async void MediaCmd(string cmd, double delta)
        {
            try { await _app.Smtc.CommandAsync(cmd, delta); }
            catch (Exception ex) { Toast(ex.GetBaseException().Message); Invalidate(); }
        }

        private void Audio(double? volume, bool toggleMute)
        {
            try
            {
                if (volume.HasValue) Media.CoreAudio.SetMaster((float)(Math.Max(0, Math.Min(100, volume.Value)) / 100), null, null);
                if (toggleMute) Media.CoreAudio.ToggleMasterMute();
                _app.Audio.Invalidate();
            }
            catch (InvalidOperationException ex) { Toast(ex.Message); Invalidate(); }
        }

        private void DrawButton(Graphics g, JObj w, JObj o, RectangleF r, float k)
        {
            var action = o.Obj("action");
            string kind = action?.Str("kind") ?? "";
            bool alert = false;
            string icon = o.Str("icon") ?? "zap", label = o.Str("label") ?? "";
            if (kind.StartsWith("audio.mic") && _data.TryGetValue("audio", out var a) && a.Bool("mic_muted")) { alert = true; icon = "mic-off"; label = o.Str("labelActive") ?? "Micro coupé"; }
            if (kind == "audio.master_mute" && _data.TryGetValue("audio", out var a2) && a2.Bool("muted")) { alert = true; icon = "volume-x"; }
            if (kind == "discord.toggle_mute" && _data.TryGetValue("discord", out var d1) && d1.Bool("self_mute")) { alert = true; icon = "mic-off"; label = o.Str("labelActive") ?? label; }
            if (kind == "discord.toggle_deafen" && _data.TryGetValue("discord", out var d2) && d2.Bool("self_deaf")) { alert = true; label = o.Str("labelActive") ?? label; }
            if (kind.StartsWith("obs.") && _data.TryGetValue("obs", out var ob))
            {
                bool on = kind == "obs.stream_toggle" ? ob.Bool("streaming")
                    : kind == "obs.record_toggle" ? ob.Bool("recording")
                    : kind == "obs.record_pause" ? ob.Bool("record_paused")
                    : kind == "obs.replay_toggle" ? ob.Bool("replay")
                    : kind == "obs.mute_toggle" ? ob.Obj("inputs_muted")?.Bool(action.Str("input") ?? "") == true
                    : kind == "obs.scene" && ob.Str("scene") == action.Str("scene");
                if (on) { alert = kind != "obs.scene"; label = o.Str("labelActive") ?? label; }
            }
            Color accent = Accent(o);
            bool pressed = _pressed == w.Str("id");
            var rr = pressed ? RectangleF.Inflate(r, -r.Width * 0.03f, -r.Height * 0.03f) : r;
            Color bg = alert ? DeckTheme.Mix(_theme.Surface, _theme.Crit, 0.22f) : DeckTheme.Mix(_theme.Surface, accent, pressed ? 0.3f : 0.12f);
            DrawPanel(g, rr, null, null, alert ? "crit" : "", o, k, bg);
            using (var f = F(12 * k, FontStyle.Bold))
            {
                float isz = Math.Min(rr.Height - f.Height - 24, rr.Width * 0.45f);
                SvgIcons.Draw(g, icon, rr.X + (rr.Width - isz) / 2, rr.Y + (rr.Height - isz - f.Height - 6) / 2, isz, alert ? _theme.Crit : accent);
                DrawText(g, label, f, _theme.Text, new RectangleF(rr.X + 4, rr.Y + (rr.Height + isz - f.Height) / 2 + 6, rr.Width - 8, f.Height + 2), StringAlignment.Center);
            }
            _hits.Add(new KeyValuePair<RectangleF, Action<PointF>>(r, _ => RunAction(action, w.Str("id"))));
        }

        /// <summary>OBS natif : scène courante, LIVE/REC, une case par scène (clic = changer de scène).</summary>
        private void DrawObs(Graphics g, JObj o, RectangleF r, float k)
        {
            _data.TryGetValue("obs", out var d);
            bool live = d != null && d.Bool("streaming"), rec = d != null && d.Bool("recording");
            var c = DrawPanel(g, r, o.Str("label") ?? "OBS", null, live || rec ? "crit" : "", o, k);
            using (var fb = F(10 * k, FontStyle.Bold))
            using (var f = F(12 * k))
            {
                if (d == null || !d.Bool("connected"))
                {
                    string msg = d == null || !d.Bool("enabled") ? "OBS non configuré (éditeur → OBS)" : d.Str("error") ?? "Connexion à OBS…";
                    DrawText(g, msg, f, _theme.Muted, c);
                    return;
                }
                float x = c.X;
                foreach (var (txt, on) in new[] { ("LIVE", live), (d.Bool("record_paused") ? "PAUSE" : "REC", rec) })
                {
                    var sz = g.MeasureString(txt, fb);
                    var badge = new RectangleF(x, c.Y, sz.Width + 6 * k, fb.Height + 2 * k);
                    using (var b = new SolidBrush(on ? _theme.Crit : _theme.Track)) g.FillRectangle(b, badge);
                    DrawText(g, txt, fb, on ? Color.White : _theme.Muted, badge, StringAlignment.Center, StringAlignment.Center);
                    x = badge.Right + 6 * k;
                }
                DrawText(g, d.Str("scene") ?? "", f, _theme.Text, new RectangleF(x, c.Y, c.Right - x, fb.Height + 2 * k), StringAlignment.Near, StringAlignment.Center);
                if (o.Get("showScenes") is bool ss && !ss) return;
                var scenes = (d.Get("scenes") as List<object>)?.OfType<string>().ToList() ?? new List<string>();
                if (scenes.Count == 0) return;
                float top = c.Y + fb.Height + 8 * k, gap = 6 * k;
                int cols = Math.Max(1, (int)(c.Width / (110 * k)));
                int rows = (int)Math.Ceiling(scenes.Count / (double)cols);
                float cw = (c.Width - gap * (cols - 1)) / cols, ch = Math.Min(38 * k, (c.Bottom - top - gap * (rows - 1)) / Math.Max(1, rows));
                if (ch < f.Height) return;
                for (int i = 0; i < scenes.Count; i++)
                {
                    string name = scenes[i];
                    var cell = new RectangleF(c.X + (i % cols) * (cw + gap), top + (i / cols) * (ch + gap), cw, ch);
                    bool active = name == d.Str("scene");
                    using (var b = new SolidBrush(active ? DeckTheme.Mix(_theme.Surface, Accent(o), 0.3f) : _theme.Track)) g.FillRectangle(b, cell);
                    DrawText(g, name, f, _theme.Text, RectangleF.Inflate(cell, -4, 0), StringAlignment.Center, StringAlignment.Center);
                    _hits.Add(new KeyValuePair<RectangleF, Action<PointF>>(cell, _ => RunAction(new JObj { ["kind"] = "obs.scene", ["scene"] = name }, null)));
                }
            }
        }

        private void DrawDiscord(Graphics g, JObj o, RectangleF r, float k)
        {
            _data.TryGetValue("discord", out var d);
            bool alert = d != null && (d.Bool("self_mute") || d.Bool("self_deaf"));
            var c = DrawPanel(g, r, o.Str("label") ?? "Discord", null, alert ? "warn" : "", o, k);
            string head, info = "";
            if (d == null || !d.Bool("configured") || !d.Bool("authorized")) { head = "Discord non configuré"; info = "Sur le PC : éditeur → Discord"; }
            else if (!d.Bool("connected")) { head = "Discord non lancé"; info = d.Str("error") ?? ""; }
            else if (d.Obj("channel") == null) { head = "Pas en vocal"; info = d.Str("user") != null ? "Connecté : " + d.Str("user") : ""; }
            else head = d.Obj("channel").Str("name") ?? "Salon vocal";
            bool controls = o.Get("showControls") as bool? != false;
            float bs = Math.Min(40 * k / 1.2f, c.Height * 0.22f);
            using (var fh = F(14 * k, FontStyle.Bold)) using (var fm = F(12.5f * k))
            {
                DrawText(g, head, fh, _theme.Text, new RectangleF(c.X, c.Y, c.Width, fh.Height + 2));
                float y = c.Y + fh.Height + 6, bottom = c.Bottom - (controls ? bs + 8 : 0);
                if (d?.Get("members") is List<object> members && o.Get("showMembers") as bool? != false)
                {
                    foreach (var m in members.OfType<JObj>())
                    {
                        if (y + fm.Height > bottom - fm.Height) break;
                        bool speaking = m.Bool("speaking");
                        var dot = new RectangleF(c.X, y + fm.Height / 2 - 4, 8, 8);
                        using (var b = new SolidBrush(speaking ? Color.FromArgb(59, 165, 93) : _theme.Track)) g.FillEllipse(b, dot);
                        if (speaking) using (var pen = new Pen(Color.FromArgb(110, 59, 165, 93), 3)) g.DrawEllipse(pen, RectangleF.Inflate(dot, 2, 2));
                        DrawText(g, m.Str("name"), m.Bool("me") ? F(12.5f * k, FontStyle.Bold) : fm, speaking || m.Bool("me") ? _theme.Text : _theme.Muted, new RectangleF(c.X + 14, y, c.Width - 34, fm.Height));
                        if (m.Bool("deafened") || m.Bool("muted"))
                            SvgIcons.Draw(g, m.Bool("deafened") ? "headphones" : "mic-off", c.Right - fm.Height, y + 1, fm.Height - 2, _theme.Crit);
                        y += fm.Height + 3;
                    }
                }
                else if (info.Length > 0) DrawText(g, info, fm, _theme.Muted, new RectangleF(c.X, y, c.Width, fm.Height));
            }
            if (!controls) return;
            var mic = new RectangleF(c.X + c.Width / 2 - bs - 6, c.Bottom - bs, bs, bs);
            var deaf = new RectangleF(c.X + c.Width / 2 + 6, c.Bottom - bs, bs, bs);
            bool sm = d != null && d.Bool("self_mute"), sd = d != null && d.Bool("self_deaf");
            using (var pen = new Pen(sm ? _theme.Crit : _theme.Border)) g.DrawEllipse(pen, mic);
            using (var pen = new Pen(sd ? _theme.Crit : _theme.Border)) g.DrawEllipse(pen, deaf);
            SvgIcons.Draw(g, sm ? "mic-off" : "mic", mic.X + bs * 0.27f, mic.Y + bs * 0.27f, bs * 0.46f, sm ? _theme.Crit : _theme.Text);
            SvgIcons.Draw(g, "headphones", deaf.X + bs * 0.27f, deaf.Y + bs * 0.27f, bs * 0.46f, sd ? _theme.Crit : _theme.Text);
            _hits.Add(new KeyValuePair<RectangleF, Action<PointF>>(mic, _ => RunAction(new JObj { ["kind"] = "discord.toggle_mute" }, null)));
            _hits.Add(new KeyValuePair<RectangleF, Action<PointF>>(deaf, _ => RunAction(new JObj { ["kind"] = "discord.toggle_deafen" }, null)));
        }

        // ------------------------------------------------------------- fermeture
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            SaveBounds();
            _tick.Stop();
            _app.Hub.RemoveLocal(_sub);
            _thumb?.Dispose();
            base.OnFormClosed(e);
        }
    }
}
