using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using PulseDeck.Core;
using PulseDeck.Tray;

[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]

namespace PulseDeck
{
    internal static class Program
    {
        [DllImport("kernel32.dll")] private static extern bool AttachConsole(int pid);
        [DllImport("kernel32.dll")] private static extern bool AllocConsole();

        private static string ArgValue(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        private static void RunSnapshot(PulseApp app, string file, string template, string theme)
        {
            if (theme != null) app.Config.Set("native.theme", theme, persist: false);
            var screen = System.Windows.Forms.Screen.PrimaryScreen;
            var form = new NativeDeck.DeckForm(app, screen, template)
            {
                StartPosition = FormStartPosition.Manual,
                Bounds = new System.Drawing.Rectangle(-32000, -32000, 1920, 720), // hors écran
                ShowInTaskbar = false,
            };
            var timer = new System.Windows.Forms.Timer { Interval = 5000 };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                using (var bmp = new System.Drawing.Bitmap(form.Width, form.Height))
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    for (int i = 0; i < 10; i++) form.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
                    System.IO.File.WriteAllText(file + ".txt", $"rendu complet moyen : {sw.Elapsed.TotalMilliseconds / 10:0.0} ms");
                    bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                }
                form.Close();
                Application.ExitThread();
            };
            form.Shown += (s, e) => { form.Bounds = new System.Drawing.Rectangle(-32000, -32000, 1920, 720); timer.Start(); };
            Application.Run(form);
        }

        /// <summary>PulseDeck.exe [--console] [--debug]</summary>
        [STAThread]
        private static int Main(string[] args)
        {
            bool console = args.Contains("--console");
            bool debug = args.Contains("--debug");
            SafeMode.On = args.Contains("--safe-actions");
            if (console && !AttachConsole(-1)) AllocConsole();
            Log.Init(Paths.LogFile, debug ? LogLevel.Debug : LogLevel.Info, console);

            // --port N : instance de développement/test à côté de l'instance normale
            int portOverride = 0;
            int pi = Array.IndexOf(args, "--port");
            if (pi >= 0 && pi + 1 < args.Length) int.TryParse(args[pi + 1], out portOverride);
            string mutexName = @"Local\PulseDeck_SingleInstance" + (portOverride > 0 ? "_" + portOverride : "");

            using (var mutex = new Mutex(true, mutexName, out bool first))
            {
                if (!first)
                {
                    Log.Error("PulseDeck est déjà en cours d'exécution.");
                    return 1;
                }

                if (SafeMode.On) Log.Warn("Mode test (--safe-actions) : aucune action n'aura d'effet sur le PC");
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Error("Exception non gérée", e.ExceptionObject as Exception);
                System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, e) =>
                {
                    Log.Warn("Tâche non observée : " + e.Exception.GetBaseException().Message);
                    e.SetObserved();
                };

                // Le thread pool démarre petit : on évite les pics de threads inutiles.
                ThreadPool.SetMinThreads(2, 2);

                PulseApp app;
                try
                {
                    var config = new Config();
                    if (portOverride >= 1024 && portOverride <= 65535) config.PortOverride = portOverride;
                    app = new PulseApp(config);
                    app.Start();
                }
                catch (Exception ex)
                {
                    Log.Error("Démarrage impossible", ex);
                    if (!console) MessageBox.Show(ex.Message, "PulseDeck", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 2;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                // --deck-snapshot fichier.png [--template id] [--theme nom] : capture de la fenêtre native
                // (outil de test : rendu hors écran après 5 s de données, puis arrêt)
                int si = Array.IndexOf(args, "--deck-snapshot");
                if (si >= 0 && si + 1 < args.Length)
                {
                    RunSnapshot(app, args[si + 1], ArgValue(args, "--template"), ArgValue(args, "--theme"));
                    app.Stop();
                    return 0;
                }

                Application.Run(new TrayContext(app));

                app.Stop();
                Log.Info("PulseDeck arrêté.");
                return 0;
            }
        }
    }
}
