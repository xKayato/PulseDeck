using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using PulseDeck.Core;
using PulseDeck.Tray;

namespace PulseDeck
{
    internal static class Program
    {
        [DllImport("kernel32.dll")] private static extern bool AttachConsole(int pid);
        [DllImport("kernel32.dll")] private static extern bool AllocConsole();

        /// <summary>PulseDeck.exe [--console] [--debug]</summary>
        [STAThread]
        private static int Main(string[] args)
        {
            bool console = args.Contains("--console");
            bool debug = args.Contains("--debug");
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
                    if (portOverride >= 1024 && portOverride <= 65535) config.Set("server.port", (long)portOverride, persist: false);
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
                Application.Run(new TrayContext(app));

                app.Stop();
                Log.Info("PulseDeck arrêté.");
                return 0;
            }
        }
    }
}
