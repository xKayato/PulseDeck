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

            using (var mutex = new Mutex(true, @"Local\PulseDeck_SingleInstance", out bool first))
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
                    app = new PulseApp(new Config());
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
