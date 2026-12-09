using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using PulseDeck.Core;

namespace PulseDeck.Tray
{
    /// <summary>Icône discrète de la barre des tâches (NotifyIcon natif) et son menu.</summary>
    public sealed class TrayContext : ApplicationContext
    {
        public const string RepoUrl = "https://github.com/xKayato/PulseDeck";

        private readonly PulseApp _app;
        private readonly NotifyIcon _icon;
        private readonly ToolStripMenuItem _pauseItem;
        private readonly ToolStripMenuItem _startupItem;
        private readonly Icon _iconNormal;
        private readonly Icon _iconPaused;
        private readonly SynchronizationContext _ui;
        private PairingForm _pairing;

        public TrayContext(PulseApp app)
        {
            _app = app;
            _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            _iconNormal = DrawIcon(Color.FromArgb(79, 140, 255));
            _iconPaused = DrawIcon(Color.FromArgb(138, 144, 160));

            var menu = new ContextMenuStrip();
            var editor = new ToolStripMenuItem("Personnaliser le dashboard…", null, (s, e) => OpenUrl(_app.LocalUrl("/editor")));
            editor.Font = new Font(editor.Font, FontStyle.Bold);
            menu.Items.Add(editor);
            menu.Items.Add("Connecter un téléphone (QR Code)…", null, (s, e) => ShowPairing());
            menu.Items.Add("Ouvrir le dashboard sur ce PC", null, (s, e) => OpenUrl(_app.LocalUrl("/dashboard")));
            var native = new ToolStripMenuItem("Écran secondaire (fenêtre native)");
            native.DropDownOpening += (s, e) => FillNativeMenu(native);
            native.DropDownItems.Add("…");
            menu.Items.Add(native);
            menu.Items.Add(new ToolStripSeparator());
            _pauseItem = new ToolStripMenuItem("Mettre en pause", null, (s, e) => TogglePause());
            menu.Items.Add(_pauseItem);
            _startupItem = new ToolStripMenuItem("Démarrer avec Windows", null, (s, e) => ToggleStartup()) { Checked = Startup.IsEnabled };
            menu.Items.Add(_startupItem);
            var networks = new ToolStripMenuItem("Réseaux en profil Public");
            networks.DropDownOpening += (s, e) => FillPublicNetworks(networks);
            networks.DropDownItems.Add("…");
            menu.Items.Add(networks);
            var security = new ToolStripMenuItem("Sécurité et fichiers");
            security.DropDownItems.Add("Nouveau PIN et token…", null, (s, e) => ConfirmRegenerate(null, _app));
            security.DropDownItems.Add("Ouvrir le dossier de configuration", null, (s, e) => OpenUrl(Paths.DataDir));
            security.DropDownItems.Add("Ouvrir le journal", null, (s, e) => OpenUrl(Paths.LogFile));
            menu.Items.Add(security);
            menu.Items.Add("À propos de PulseDeck", null, (s, e) => ShowAbout());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quitter", null, (s, e) => ExitThread());
            menu.Opening += (s, e) => _startupItem.Checked = Startup.IsEnabled;

            _icon = new NotifyIcon
            {
                Icon = _iconNormal,
                Text = "PulseDeck",
                ContextMenuStrip = menu,
                Visible = true,
            };
            _icon.DoubleClick += (s, e) => OpenUrl(_app.LocalUrl("/editor"));
            _icon.BalloonTipClicked += (s, e) => ShowPairing();
            _app.Hub.ClientsChanged += n => _ui.Post(_ => UpdateTooltip(n), null);

            RestoreDeck();

            if (!_app.Config.GetBool("ui.first_run_done", false))
            {
                _icon.ShowBalloonTip(8000, "PulseDeck est prêt",
                    "Cliquez ici pour afficher le QR Code et connecter votre téléphone.", ToolTipIcon.Info);
                _app.Config.Set("ui.first_run_done", true);
            }
        }

        // ------------------------------------------------------- fenêtre native (2e écran)
        private NativeDeck.DeckForm _deck;

        private void FillNativeMenu(ToolStripMenuItem root)
        {
            root.DropDownItems.Clear();
            string current = _deck != null && !_deck.IsDisposed ? _app.Config.GetString("native.screen", "") : null;
            int n = 1;
            foreach (var sc in Screen.AllScreens)
            {
                var screen = sc;
                string label = $"Écran {n++} — {sc.Bounds.Width}×{sc.Bounds.Height}" + (sc.Primary ? " (principal)" : "");
                root.DropDownItems.Add(new ToolStripMenuItem("Plein écran : " + label, null, (s, e) => OpenDeck(screen, windowed: false))
                { Checked = current == sc.DeviceName && _app.Config.GetString("native.mode", "fullscreen") != "window" });
            }
            root.DropDownItems.Add(new ToolStripMenuItem("Fenêtre flottante (déplaçable, redimensionnable)", null, (s, e) =>
                OpenDeck(Screen.FromPoint(Cursor.Position), windowed: true))
            { Checked = current != null && _app.Config.GetString("native.mode", "fullscreen") == "window" });
            root.DropDownItems.Add(new ToolStripSeparator());
            var close = new ToolStripMenuItem("Fermer la fenêtre native", null, (s, e) => CloseDeck()) { Enabled = current != null };
            root.DropDownItems.Add(close);
            root.DropDownItems.Add(new ToolStripMenuItem("Rouvrir au démarrage", null, (s, e) =>
                _app.Config.Set("native.open", !_app.Config.GetBool("native.open", false)))
            { Checked = _app.Config.GetBool("native.open", false) });
        }

        private void OpenDeck(Screen screen, bool windowed)
        {
            CloseDeck(remember: false);
            _app.Config.Set("native.screen", screen.DeviceName);
            _deck = new NativeDeck.DeckForm(_app, screen, _app.Config.GetString("native.template", null), windowed);
            _deck.FormClosed += (s, e) => { if (ReferenceEquals(s, _deck)) _deck = null; };
            _deck.Show();
            _app.Config.Set("native.open", true);
        }

        private void CloseDeck(bool remember = true)
        {
            if (_deck != null && !_deck.IsDisposed) _deck.Close();
            _deck = null;
            if (remember) _app.Config.Set("native.open", false);
        }

        /// <summary>Au démarrage : rouvre la fenêtre native sur le même écran si demandé.</summary>
        private void RestoreDeck()
        {
            if (!_app.Config.GetBool("native.open", false)) return;
            string name = _app.Config.GetString("native.screen", "");
            var screen = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == name) ?? Screen.PrimaryScreen;
            bool windowed = _app.Config.GetString("native.mode", "fullscreen") == "window";
            if (screen != null && (windowed || screen.DeviceName == name)) OpenDeck(screen, windowed);
        }

        // ------------------------------------------------- réseaux en profil Public
        /// <summary>Cartes réseau en profil Public : l'utilisateur peut en autoriser une explicitement
        /// (ex. son Ethernet que Windows a classé « Public »). Désactivé par défaut.</summary>
        private void FillPublicNetworks(ToolStripMenuItem root)
        {
            root.DropDownItems.Clear();
            var allowed = _app.AllowedPublicAdapters();
            var publicAdapters = Net.NetworkCategory.Adapters()
                .Where(a => a.Category == Net.NetworkCategory.Public && a.Ips.Any(ip => Net.Security.IsPrivate(ip)))
                .ToList();
            if (publicAdapters.Count == 0)
            {
                root.DropDownItems.Add(new ToolStripMenuItem("Aucune carte réseau en profil Public") { Enabled = false });
                return;
            }
            foreach (var a in publicAdapters)
            {
                var adapter = a;
                string ips = string.Join(", ", a.Ips.Where(ip => Net.Security.IsPrivate(ip)));
                root.DropDownItems.Add(new ToolStripMenuItem($"Autoriser « {a.Name} » ({ips})", null, (s, e) => TogglePublicAdapter(adapter, !allowed.Contains(adapter.Id)))
                { Checked = allowed.Contains(a.Id), ToolTipText = a.Description });
            }
            root.DropDownItems.Add(new ToolStripSeparator());
            root.DropDownItems.Add(new ToolStripMenuItem("Conseil : passer le réseau en « Privé » dans Windows est préférable", null,
                (s, e) => OpenUrl("ms-settings:network-status")));
        }

        private void TogglePublicAdapter(Net.NetworkCategory.Adapter adapter, bool allow)
        {
            if (allow)
            {
                var answer = MessageBox.Show(
                    $"Autoriser les téléphones à se connecter par « {adapter.Name} », que Windows classe en réseau PUBLIC ?\n\n" +
                    "À faire seulement si c'est votre réseau de confiance (box à la maison). Sur un réseau partagé " +
                    "(hôtel, école, travail), d'autres appareils pourraient tenter de se connecter à PulseDeck " +
                    "(ils ont quand même besoin du QR Code ou du PIN).\n\n" +
                    "Le pare-feu sera réglé pour cette carte uniquement et le sous-réseau local uniquement " +
                    "(confirmation administrateur de Windows).\n\n" +
                    "Plus sûr : passer ce réseau en « Privé » dans les paramètres réseau de Windows.",
                    "PulseDeck — réseau en profil Public", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.OK) return;
            }
            _app.SetPublicAdapterAllowed(adapter.Id, allow);
            Log.Info($"Carte « {adapter.Name} » en profil Public : {(allow ? "autorisée" : "bloquée")} par l'utilisateur");
            // Noms des cartes encore autorisées (le script pare-feu travaille par nom de carte)
            var allowedIds = _app.AllowedPublicAdapters();
            string names = string.Join(";", Net.NetworkCategory.Adapters().Where(a => allowedIds.Contains(a.Id)).Select(a => a.Name));
            System.Threading.Tasks.Task.Run(() =>
            {
                bool firewallOk = UpdateFirewall(names);
                _ui.Post(_ =>
                {
                    try { _app.Rebind(); }
                    catch (Exception ex) { Log.Error("Réécoute impossible", ex); }
                    _icon.ShowBalloonTip(6000, "PulseDeck",
                        allow
                            ? (firewallOk ? $"« {adapter.Name} » autorisée : les téléphones peuvent se connecter." : $"« {adapter.Name} » autorisée, mais le pare-feu n'a pas été modifié (confirmation refusée ?).")
                            : $"« {adapter.Name} » de nouveau bloquée.",
                        firewallOk ? ToolTipIcon.Info : ToolTipIcon.Warning);
                }, null);
            });
        }

        /// <summary>Règles de pare-feu PulseDeck (script fourni, qui demande lui-même l'élévation).</summary>
        private bool UpdateFirewall(string publicInterfaces)
        {
            string script = System.IO.Path.Combine(Paths.AppDir, "scripts", "firewall-private.ps1");
            if (!System.IO.File.Exists(script) && Paths.IsDevBuild)
                script = System.IO.Path.GetFullPath(System.IO.Path.Combine(Paths.AppDir, "..", "..", "..", "..", "scripts", "firewall-private.ps1"));
            if (!System.IO.File.Exists(script)) { Log.Warn("Script pare-feu introuvable : " + script); return false; }
            string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
            string args = $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" -ExePath \"{exe}\" -Port {_app.Port}";
            if (!string.IsNullOrEmpty(publicInterfaces)) args += $" -PublicInterfaces \"{publicInterfaces}\"";
            try
            {
                using (var p = Process.Start(new ProcessStartInfo("powershell.exe", args) { UseShellExecute = false, CreateNoWindow = true }))
                {
                    if (!p.WaitForExit(180000)) return false;
                    return p.ExitCode == 0;
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
            {
                Log.Warn("Pare-feu non modifié : " + ex.Message);
                return false;
            }
        }

        private void UpdateTooltip(int clients)
        {
            string state = _app.Scheduler.Paused ? "en pause" : clients == 0 ? "en veille" : $"{clients} écran(s) connecté(s)";
            _icon.Text = "PulseDeck — " + state;
        }

        private void ShowPairing()
        {
            if (_pairing == null || _pairing.IsDisposed)
            {
                _pairing = new PairingForm(_app);
                _pairing.FormClosed += (s, e) => { _pairing.Dispose(); _pairing = null; };
                _pairing.Show();
            }
            _pairing.Activate();
        }

        private void TogglePause()
        {
            bool paused = !_app.Scheduler.Paused;
            _app.Scheduler.SetPaused(paused);
            _pauseItem.Text = paused ? "Reprendre" : "Mettre en pause";
            _icon.Icon = paused ? _iconPaused : _iconNormal;
            UpdateTooltip(_app.Hub.ClientCount);
        }

        private void ToggleStartup()
        {
            try
            {
                if (Startup.IsEnabled) Startup.Disable(); else Startup.Enable();
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "PulseDeck", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            _startupItem.Checked = Startup.IsEnabled;
        }

        /// <summary>Régénère token + PIN : tous les téléphones devront être appairés de nouveau.</summary>
        public static bool ConfirmRegenerate(IWin32Window owner, PulseApp app)
        {
            var answer = MessageBox.Show(owner,
                "Un nouveau PIN et un nouveau token vont être générés.\n\n" +
                "Tous les téléphones et tablettes connectés seront déconnectés et devront être appairés à nouveau " +
                "(QR Code ou PIN).\n\nÀ faire si vous pensez que le QR Code ou le PIN a été vu par quelqu'un d'autre.",
                "PulseDeck — Nouveau PIN et token", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.OK) return false;
            app.RegenerateSecrets();
            MessageBox.Show(owner, "Nouveau PIN : " + app.Config.Pin, "PulseDeck", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }

        private static void ShowAbout()
        {
            var r = MessageBox.Show(
                $"PulseDeck {PulseApp.Version}\nMonitoring PC et Stream Deck sur téléphone.\n\n" +
                "Logiciel libre sous licence MIT. 100 % user-mode : aucun pilote, aucune injection.\n" +
                "Aucune donnée collectée, rien ne quitte votre réseau local.\n\n" +
                "Transparence IA : développé avec l'assistance de l'IA (Claude d'Anthropic ; audits de sécurité " +
                "avec Claude), sous la direction et la validation de son auteur. " +
                "Le logiciel ne contient aucune fonctionnalité d'IA.\n\n" +
                "Icônes : Lucide (ISC). Crédits complets : CREDITS.md.\n\n" +
                "Ouvrir la page du projet sur GitHub ?",
                "À propos de PulseDeck", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (r == DialogResult.Yes) OpenUrl(RepoUrl);
        }

        private static void OpenUrl(string target)
        {
            // Ouverture locale uniquement (jamais déclenchable depuis le réseau)
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("Ouverture impossible", ex); }
        }

        protected override void ExitThreadCore()
        {
            _pairing?.Close();
            if (_deck != null && !_deck.IsDisposed) _deck.Close(); // l'option « rouvrir au démarrage » est conservée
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
