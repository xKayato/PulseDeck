using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PulseDeck.Setup
{
    /// <summary>Installateur de PulseDeck : copie l'application dans %LOCALAPPDATA%\Programs\PulseDeck,
    /// crée les raccourcis, l'entrée « Applications installées » et, en option, le démarrage avec Windows et
    /// la règle de pare-feu « réseaux privés ». Aucun droit administrateur (sauf pour le pare-feu, demandé à part).
    /// Option /silent : installation sans fenêtre avec les choix par défaut.</summary>
    internal static class Program
    {
        public static readonly string Version = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
        public static string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "PulseDeck");
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PulseDeck";

        [STAThread]
        private static int Main(string[] args)
        {
            bool silent = args.Any(a => a.Equals("/silent", StringComparison.OrdinalIgnoreCase) || a.Equals("/S", StringComparison.Ordinal));
            // Options d'automatisation : /dir=CHEMIN /nolaunch /nostartup /noshortcut /noregistry
            var opts = new Options();
            foreach (var a in args)
            {
                if (a.StartsWith("/dir=", StringComparison.OrdinalIgnoreCase)) InstallDir = Path.GetFullPath(a.Substring(5).Trim('"'));
                else if (a.Equals("/nolaunch", StringComparison.OrdinalIgnoreCase)) opts.Launch = false;
                else if (a.Equals("/nostartup", StringComparison.OrdinalIgnoreCase)) opts.Startup = false;
                else if (a.Equals("/noshortcut", StringComparison.OrdinalIgnoreCase)) opts.StartMenu = false;
                else if (a.Equals("/noregistry", StringComparison.OrdinalIgnoreCase)) opts.Registry = false;
            }
            if (silent)
            {
                try { Installer.Run(opts, _ => { }); return 0; }
                catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm());
            return 0;
        }
    }

    internal sealed class Options
    {
        public bool StartMenu = true, Desktop, Startup = true, Firewall, Launch = true, Registry = true;
    }

    internal static class Installer
    {
        public static void Run(Options o, Action<string> progress)
        {
            string dir = Program.InstallDir, exe = Path.Combine(dir, "PulseDeck.exe");

            progress("Fermeture de PulseDeck…");
            foreach (var p in Process.GetProcessesByName("PulseDeck"))
            {
                try
                {
                    // Uniquement l'instance installée (jamais une copie de développement ou de test)
                    if (string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(5000); }
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException) { }
                finally { p.Dispose(); }
            }

            progress("Copie des fichiers…");
            Directory.CreateDirectory(dir);
            // Anciennes ressources remplacées en entier (fichiers supprimés d'une version à l'autre)
            foreach (var sub in new[] { "web", "templates" })
            {
                string d = Path.Combine(dir, sub);
                if (Directory.Exists(d)) Directory.Delete(d, true);
            }
            using (var res = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
            using (var zip = new ZipArchive(res ?? throw new InvalidOperationException("installateur incomplet"), ZipArchiveMode.Read))
            {
                string root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
                foreach (var entry in zip.Entries)
                {
                    string target = Path.GetFullPath(Path.Combine(dir, entry.FullName));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // jamais hors du dossier
                    if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\")) { Directory.CreateDirectory(target); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    entry.ExtractToFile(target, true);
                }
            }

            progress("Raccourcis…");
            string desc = "PulseDeck — monitoring PC et Stream Deck";
            string menuLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "PulseDeck.lnk");
            string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "PulseDeck.lnk");
            string startupLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "PulseDeck.lnk");
            if (o.StartMenu) Shortcut(menuLnk, exe, desc);
            if (o.Desktop) Shortcut(desktopLnk, exe, desc);
            if (o.Startup) Shortcut(startupLnk, exe, desc);
            else if (File.Exists(startupLnk)) File.Delete(startupLnk);

            if (o.Registry)
            {
            progress("Inscription dans « Applications installées »…");
            using (var key = Registry.CurrentUser.CreateSubKey(Program.UninstallKey))
            {
                key.SetValue("DisplayName", "PulseDeck");
                key.SetValue("DisplayVersion", Program.Version);
                key.SetValue("Publisher", "xKayato");
                key.SetValue("DisplayIcon", exe + ",0");
                key.SetValue("InstallLocation", dir);
                key.SetValue("URLInfoAbout", "https://github.com/xKayato/PulseDeck");
                key.SetValue("UninstallString", $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{Path.Combine(dir, "uninstall.ps1")}\"");
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                key.SetValue("EstimatedSize", (int)(DirSize(dir) / 1024), RegistryValueKind.DWord);
            }
            }

            if (o.Firewall)
            {
                progress("Pare-feu (autorisation administrateur)…");
                string script = Path.Combine(dir, "scripts", "firewall-private.ps1");
                // Le script demande lui-même l'élévation (UAC) et crée une règle « réseaux privés uniquement »
                var psi = new ProcessStartInfo("powershell.exe",
                    $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" -ExePath \"{exe}\"")
                { UseShellExecute = false, CreateNoWindow = true };
                using (var p = Process.Start(psi)) p.WaitForExit(120000);
            }

            if (o.Launch)
            {
                progress("Démarrage de PulseDeck…");
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = dir })?.Dispose();
            }
            progress("PulseDeck " + Program.Version + " est installé.");
        }

        private static long DirSize(string dir) =>
            new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);

        private static void Shortcut(string path, string target, string description)
        {
            var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell indisponible");
            object shell = Activator.CreateInstance(type);
            try
            {
                object link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
                var t = link.GetType();
                t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { target });
                t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { Path.GetDirectoryName(target) });
                t.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { description });
                t.InvokeMember("IconLocation", BindingFlags.SetProperty, null, link, new object[] { target + ",0" });
                t.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            }
            finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
        }
    }

    internal sealed class SetupForm : Form
    {
        private readonly CheckBox _menu, _desktop, _startup, _firewall, _launch;
        private readonly Button _install, _cancel;
        private readonly Label _status;
        private bool _done;

        public SetupForm()
        {
            Text = "Installation de PulseDeck " + Program.Version;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            Font = new Font("Segoe UI", 9.5f);
            BackColor = Color.FromArgb(24, 27, 34);
            ForeColor = Color.FromArgb(230, 233, 240);
            ClientSize = new Size(520, 470);

            var logo = new PictureBox
            {
                Image = Icon.ExtractAssociatedIcon(Application.ExecutablePath).ToBitmap(),
                SizeMode = PictureBoxSizeMode.Zoom, Location = new Point(24, 22), Size = new Size(48, 48),
            };
            var title = new Label { Text = "PulseDeck", Font = new Font("Segoe UI Semibold", 18f), AutoSize = true, Location = new Point(84, 18) };
            var subtitle = new Label
            {
                Text = "Monitoring PC et Stream Deck sur votre téléphone",
                ForeColor = Color.FromArgb(138, 144, 160), AutoSize = true, Location = new Point(86, 52),
            };
            var where = new Label
            {
                Text = "Installé pour votre compte uniquement, sans droits administrateur :\n" + Program.InstallDir,
                ForeColor = Color.FromArgb(138, 144, 160), Location = new Point(24, 92), Size = new Size(472, 40),
            };
            _menu = Check("Raccourci dans le menu Démarrer", true, 140);
            _desktop = Check("Raccourci sur le Bureau", false, 168);
            _startup = Check("Lancer PulseDeck au démarrage de Windows (discret, 0 % CPU en veille)", true, 196);
            _firewall = Check("Autoriser les téléphones dans le pare-feu, réseaux privés uniquement\n(droits administrateur ; sinon Windows le proposera au 1er lancement)", false, 224, 46);
            _launch = Check("Lancer PulseDeck à la fin de l'installation", true, 276);
            var note = new Label
            {
                Text = "Logiciel libre (licence MIT), 100 % user-mode : aucun pilote, aucune injection,\nrien ne quitte votre réseau local. Développé avec l'assistance de l'IA (voir README).",
                ForeColor = Color.FromArgb(138, 144, 160), Location = new Point(24, 312), Size = new Size(472, 60),
            };
            _status = new Label { Location = new Point(24, 378), Size = new Size(472, 36), ForeColor = Color.FromArgb(79, 140, 255) };
            _install = new Button
            {
                Text = "Installer", Location = new Point(300, 422), Size = new Size(100, 32), FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(79, 140, 255), ForeColor = Color.White,
            };
            _install.FlatAppearance.BorderSize = 0;
            _cancel = new Button
            {
                Text = "Annuler", Location = new Point(410, 422), Size = new Size(86, 32), FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(38, 42, 52), ForeColor = ForeColor,
            };
            _cancel.FlatAppearance.BorderColor = Color.FromArgb(60, 66, 80);
            _install.Click += async (s, e) => await InstallAsync();
            _cancel.Click += (s, e) => Close();
            AcceptButton = _install;
            CancelButton = _cancel;
            Controls.AddRange(new Control[] { logo, title, subtitle, where, _menu, _desktop, _startup, _firewall, _launch, note, _status, _install, _cancel });
        }

        private CheckBox Check(string text, bool value, int y, int height = 24)
        {
            var c = new CheckBox { Text = text, Checked = value, Location = new Point(24, y), Size = new Size(472, height), FlatStyle = FlatStyle.System };
            Controls.Add(c);
            return c;
        }

        private async Task InstallAsync()
        {
            if (_done) { Close(); return; }
            var o = new Options { StartMenu = _menu.Checked, Desktop = _desktop.Checked, Startup = _startup.Checked, Firewall = _firewall.Checked, Launch = _launch.Checked };
            foreach (Control c in Controls) if (c is CheckBox) c.Enabled = false;
            _install.Enabled = _cancel.Enabled = false;
            try
            {
                await Task.Run(() => Installer.Run(o, msg => BeginInvoke((Action)(() => _status.Text = msg))));
                _status.Text = "PulseDeck " + Program.Version + " est installé. Icône dans la barre des tâches → « Connecter un téléphone ».";
                _done = true;
                _install.Text = "Terminer";
                _install.Enabled = true;
            }
            catch (Exception ex)
            {
                _status.ForeColor = Color.FromArgb(255, 77, 79);
                _status.Text = "Échec : " + ex.Message;
                MessageBox.Show(this, ex.Message, "Installation de PulseDeck", MessageBoxButtons.OK, MessageBoxIcon.Error);
                _cancel.Enabled = true;
            }
        }
    }
}
