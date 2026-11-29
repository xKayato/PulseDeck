using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using PulseDeck.Core;

namespace PulseDeck.Tray
{
    /// <summary>Icône discrète de la barre des tâches (NotifyIcon natif).
    /// Le menu complet (éditeur, QR Code) arrive au jalon 6.</summary>
    public sealed class TrayContext : ApplicationContext
    {
        private readonly PulseApp _app;
        private readonly NotifyIcon _icon;
        private readonly ToolStripMenuItem _pauseItem;
        private readonly Icon _iconNormal;
        private readonly Icon _iconPaused;

        public TrayContext(PulseApp app)
        {
            _app = app;
            _iconNormal = DrawIcon(Color.FromArgb(79, 140, 255));
            _iconPaused = DrawIcon(Color.FromArgb(138, 144, 160));

            var menu = new ContextMenuStrip();
            var editorItem = new ToolStripMenuItem("Personnaliser le dashboard…", null, (s, e) => OpenUrl(_app.LocalUrl("/editor")));
            editorItem.Font = new Font(editorItem.Font, FontStyle.Bold);
            menu.Items.Add(editorItem);
            menu.Items.Add("Ouvrir le dashboard (ce PC)", null, (s, e) => OpenUrl(_app.LocalUrl("/dashboard")));
            _pauseItem = new ToolStripMenuItem("Mettre en pause", null, (s, e) => TogglePause());
            menu.Items.Add(_pauseItem);
            menu.Items.Add("Ouvrir le dossier de configuration", null, (s, e) => OpenUrl(Paths.DataDir));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quitter", null, (s, e) => ExitThread());

            _icon = new NotifyIcon
            {
                Icon = _iconNormal,
                Text = "PulseDeck",
                ContextMenuStrip = menu,
                Visible = true,
            };
            _icon.DoubleClick += (s, e) => OpenUrl(_app.LocalUrl("/editor"));
        }

        private void TogglePause()
        {
            bool paused = !_app.Scheduler.Paused;
            _app.Scheduler.SetPaused(paused);
            _pauseItem.Text = paused ? "Reprendre" : "Mettre en pause";
            _icon.Icon = paused ? _iconPaused : _iconNormal;
            _icon.Text = paused ? "PulseDeck (en pause)" : "PulseDeck";
        }

        private static void OpenUrl(string target)
        {
            // Ouverture locale uniquement (jamais déclenchable depuis le réseau)
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("Ouverture impossible", ex); }
        }

        protected override void ExitThreadCore()
        {
            _icon.Visible = false;
            _icon.Dispose();
            base.ExitThreadCore();
        }

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr handle);

        /// <summary>Icône « pulsation » dessinée en code (aucun fichier binaire requis).</summary>
        internal static Icon DrawIcon(Color color)
        {
            int size = SystemInformation.SmallIconSize.Width >= 24 ? 32 : 16;
            using (var bmp = new Bitmap(size, size))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    float s = size / 16f;
                    using (var bg = new SolidBrush(Color.FromArgb(24, 27, 34)))
                        g.FillEllipse(bg, 0, 0, size - 1, size - 1);
                    using (var pen = new Pen(color, 1.8f * s) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawLines(pen, new[]
                        {
                            new PointF(2.5f * s, 8.5f * s), new PointF(5.5f * s, 8.5f * s), new PointF(7f * s, 4f * s),
                            new PointF(9f * s, 12.5f * s), new PointF(10.5f * s, 8.5f * s), new PointF(13.5f * s, 8.5f * s),
                        });
                    }
                }
                IntPtr h = bmp.GetHicon();
                try { return (Icon)Icon.FromHandle(h).Clone(); }
                finally { DestroyIcon(h); }
            }
        }
    }
}
