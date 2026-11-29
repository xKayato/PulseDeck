using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using PulseDeck.Core;
using PulseDeck.Native;

namespace PulseDeck.Sensors
{
    /// <summary>FPS et 1 % low via Intel PresentMon (sous-processus officiel, signé par Intel).
    /// PresentMon lit les événements ETW de Windows (DxgKrnl/DXGI) : AUCUNE injection dans les jeux.
    /// Ne tourne que si le module est activé ET qu'un widget FPS est affiché.</summary>
    public sealed class PresentMonProvider : SensorProvider
    {
        public override string Name => "presentmon";
        public override string Label => "PresentMon (FPS)";
        public override int IdleCloseTicks => 5; // coûteux : arrêté vite quand plus personne ne regarde

        private const string Session = "PulseDeck";
        private const double WindowAvgS = 1.0, WindowLowS = 10.0;
        private static readonly HashSet<string> Ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "dwm.exe", "<unknown>", "<error>", "explorer.exe", "PulseDeck.exe",
        };

        private sealed class Frame { public double At; public double Ms; }
        private sealed class Track { public string App; public readonly Queue<Frame> Frames = new Queue<Frame>(); }

        private readonly object _gate = new object();
        private readonly Dictionary<int, Track> _tracks = new Dictionary<int, Track>();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private Process _proc;
        private JobObject _job;
        private string _fatal;
        private SensorContext _ctx;

        public static string ExePath()
        {
            // Version installée : uniquement à côté de l'exe. Compilation (bin\…) : dépôt parent.
            var dirs = Paths.IsDevBuild
                ? new[] { Paths.AppDir, Path.Combine(Paths.AppDir, "..", "..", "..", ".."), Path.Combine(Paths.AppDir, "..", "..") }
                : new[] { Paths.AppDir };
            foreach (var dir in dirs)
            {
                var p = Path.GetFullPath(Path.Combine(dir, "vendor", "presentmon", "PresentMon.exe"));
                if (File.Exists(p)) return p;
            }
            return null;
        }

        /// <summary>Seulement si un écran affiche des FPS et qu'Afterburner/RTSS ne les fournit pas déjà.</summary>
        public override bool IsNeeded(SensorFrame f) => f.FpsWanted && f.FpsData.Avg == null;

        public override void Open(SensorContext ctx)
        {
            _ctx = ctx;
            string exe = ExePath() ?? throw new InvalidOperationException("PresentMon non installé (install.ps1 -Fps)");
            _fatal = null;
            lock (_gate) _tracks.Clear();
            var psi = new ProcessStartInfo(exe)
            {
                Arguments = "--output_stdout --no_console_stats --stop_existing_session --session_name " + Session +
                            " --v1_metrics --no_track_display --no_track_gpu --no_track_input --exclude dwm.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            _proc = Process.Start(psi) ?? throw new InvalidOperationException("PresentMon n'a pas démarré");
            try
            {
                _job = new JobObject();
                _job.Add(_proc);
            }
            catch (Exception ex) { Log.Debug("Job PresentMon : " + ex.Message); }
            var proc = _proc;
            new Thread(() => ReadStdout(proc)) { IsBackground = true, Name = "presentmon-out", Priority = ThreadPriority.BelowNormal }.Start();
            new Thread(() => ReadStderr(proc)) { IsBackground = true, Name = "presentmon-err" }.Start();

            // Laisse le temps à PresentMon de signaler un refus d'accès ETW
            Thread.Sleep(400);
            if (_fatal != null) { Close(); throw new InvalidOperationException(_fatal); }
            if (proc.HasExited) { Close(); throw new InvalidOperationException($"PresentMon s'est arrêté (code {proc.ExitCode})"); }
            Detail = "capture ETW active";
        }

        private void ReadStderr(Process p)
        {
            try
            {
                string line;
                while ((line = p.StandardError.ReadLine()) != null)
                {
                    if (line.IndexOf("access denied", StringComparison.OrdinalIgnoreCase) >= 0)
                        _fatal = "droits ETW manquants : ajoutez votre compte au groupe « Utilisateurs du journal de performances » (install.ps1 -Fps), puis reconnectez-vous";
                    else if (line.StartsWith("error", StringComparison.OrdinalIgnoreCase) && _fatal == null)
                        _fatal = "PresentMon : " + line.Substring(Math.Min(line.Length, 7)).Trim();
                }
            }
            catch (Exception) { /* processus terminé */ }
        }

        private void ReadStdout(Process p)
        {
            int colApp = -1, colPid = -1, colMs = -1;
            try
            {
                string line;
                while ((line = p.StandardOutput.ReadLine()) != null)
                {
                    var cols = line.Split(',');
                    if (colMs < 0)
                    {
                        colApp = Array.FindIndex(cols, c => c.Equals("Application", StringComparison.OrdinalIgnoreCase));
                        colPid = Array.FindIndex(cols, c => c.Equals("ProcessID", StringComparison.OrdinalIgnoreCase));
                        colMs = Array.FindIndex(cols, c => c.Equals("MsBetweenPresents", StringComparison.OrdinalIgnoreCase));
                        if (colMs < 0) colMs = Array.FindIndex(cols, c => c.Equals("FrameTime", StringComparison.OrdinalIgnoreCase));
                        continue;
                    }
                    if (cols.Length <= Math.Max(colMs, Math.Max(colApp, colPid))) continue;
                    if (Ignored.Contains(cols[colApp])) continue;
                    if (!int.TryParse(cols[colPid], NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid)) continue;
                    if (!double.TryParse(cols[colMs], NumberStyles.Float, CultureInfo.InvariantCulture, out double ms)) continue;
                    if (ms <= 0 || ms > 2000) continue;
                    double now = _clock.Elapsed.TotalSeconds;
                    lock (_gate)
                    {
                        if (!_tracks.TryGetValue(pid, out var t)) _tracks[pid] = t = new Track { App = cols[colApp] };
                        t.Frames.Enqueue(new Frame { At = now, Ms = ms });
                        while (t.Frames.Count > 0 && now - t.Frames.Peek().At > WindowLowS) t.Frames.Dequeue();
                        if (t.Frames.Count > 20000) t.Frames.Dequeue();
                    }
                }
            }
            catch (Exception) { /* processus terminé */ }
        }

        public override void Poll(SensorFrame f)
        {
            if (_fatal != null) throw new InvalidOperationException(_fatal);
            if (_proc == null || _proc.HasExited) throw new InvalidOperationException("PresentMon arrêté");
            double now = _clock.Elapsed.TotalSeconds;
            int fg = ForegroundPid();
            Track target = null;
            lock (_gate)
            {
                foreach (var pid in _tracks.Keys.ToList())
                {
                    var q = _tracks[pid].Frames;
                    while (q.Count > 0 && now - q.Peek().At > WindowLowS) q.Dequeue();
                    if (q.Count == 0) _tracks.Remove(pid);
                }
                // Cible : l'application au premier plan si elle affiche des images, sinon la plus active
                if (fg != 0 && _tracks.TryGetValue(fg, out var fgTrack) && fgTrack.Frames.Any(x => now - x.At <= 2)) target = fgTrack;
                else target = _tracks.Values.OrderByDescending(t => t.Frames.Count(x => now - x.At <= WindowAvgS)).FirstOrDefault();
                if (target == null) { Detail = "aucune application 3D détectée"; return; }

                var recent = target.Frames.Where(x => now - x.At <= WindowAvgS).Select(x => x.Ms).ToList();
                var all = target.Frames.Select(x => x.Ms).OrderBy(x => x).ToList();
                if (recent.Count == 0 || all.Count < 5) return;
                double avgMs = recent.Average();
                f.FpsData.Avg = 1000.0 / avgMs;
                f.FpsData.FrameTimeMs = avgMs;
                f.FpsData.Low1 = 1000.0 / Percentile(all, 0.99);
                f.FpsData.Low01 = 1000.0 / Percentile(all, 0.999);
                f.FpsData.Src = "PresentMon";
                f.FpsData.App = target.App;
                Detail = $"{target.App} : {f.FpsData.Avg:0} FPS";
            }
        }

        private static double Percentile(List<double> sorted, double p)
        {
            int idx = (int)Math.Ceiling(p * sorted.Count) - 1;
            return sorted[Math.Max(0, Math.Min(sorted.Count - 1, idx))];
        }

        public override void Close()
        {
            var proc = _proc;
            _proc = null;
            if (proc != null)
            {
                try { if (!proc.HasExited) proc.Kill(); } catch (Exception) { }
                proc.Dispose();
                // La session ETW survit à la mort du processus : on la ferme proprement
                StopSession();
            }
            _job?.Dispose();
            _job = null;
            lock (_gate) _tracks.Clear();
        }

        private static void StopSession()
        {
            string exe = ExePath();
            if (exe == null) return;
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(exe, "--terminate_existing_session --session_name " + Session)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                }))
                {
                    p?.WaitForExit(3000);
                }
            }
            catch (Exception ex) { Log.Debug("Arrêt session PresentMon : " + ex.Message); }
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);

        private static int ForegroundPid()
        {
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero) return 0;
            GetWindowThreadProcessId(h, out int pid);
            return pid;
        }
    }
}
