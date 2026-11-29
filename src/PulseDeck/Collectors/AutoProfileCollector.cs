using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using PulseDeck.Core;

namespace PulseDeck.Collectors
{
    /// <summary>Profil automatique selon le jeu (désactivé par défaut). Toutes les 2 s : quel programme est au
    /// premier plan ? S'il correspond à une règle, le profil associé est PROPOSÉ aux écrans (chaque écran
    /// décide : demander, toujours, jamais). Le profil reste tant que le jeu tourne, même en Alt+Tab ;
    /// à sa fermeture, retour au profil de base. Aucun accès au jeu : seulement le nom de son processus.</summary>
    public sealed class AutoProfileCollector : Collector
    {
        public override string Name => "autoprofile";
        public override string Label => "Profil automatique (jeu au premier plan)";
        public override string Topic => "autoprofile";
        public override int IntervalMs => 2000;

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

        private readonly Dictionary<uint, string> _names = new Dictionary<uint, string>();
        private Process _game;
        private string _gameName, _gameProcess, _template, _published;

        public AutoProfileCollector(PulseApp app) : base(app) { }

        public override void Start()
        {
            Source = "Windows (fenêtre au premier plan)";
            _published = null; // un écran qui arrive reçoit l'état courant
        }

        public static List<JObj> Rules(Config config) =>
            (config.Get("autoprofile.rules") as List<object>)?.OfType<JObj>().ToList() ?? new List<JObj>();

        private string ProcessName(uint pid)
        {
            if (_names.TryGetValue(pid, out var n)) return n;
            if (_names.Count > 512) _names.Clear();
            try { using (var p = Process.GetProcessById((int)pid)) n = p.ProcessName + ".exe"; }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException) { n = null; }
            _names[pid] = n;
            return n;
        }

        public override JObj Collect()
        {
            if (!App.Config.GetBool("autoprofile.enabled", false))
            {
                if (_published == "off") return null;
                _published = "off";
                ReleaseGame();
                return new JObj { ["enabled"] = false };
            }

            // Jeu détecté : on le garde tant qu'il tourne (Alt+Tab vers Discord ne change pas le profil)
            if (_game != null)
            {
                bool exited;
                try { exited = _game.HasExited; }
                catch (InvalidOperationException) { exited = true; }
                if (exited) { Log.Info($"Profil automatique : {_gameName} fermé"); ReleaseGame(); }
                else
                {
                    // Règles modifiées dans l'éditeur pendant le jeu : nom / profil mis à jour, ou jeu retiré de la liste
                    var current = Rules(App.Config).FirstOrDefault(r => string.Equals(r.Str("process"), _gameProcess, StringComparison.OrdinalIgnoreCase));
                    if (current == null) ReleaseGame();
                    else { _gameName = current.Str("label") ?? _gameProcess.Replace(".exe", ""); _template = current.Str("template"); }
                }
            }
            if (_game == null)
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
                string name = pid == 0 ? null : ProcessName(pid);
                var rule = name == null ? null : Rules(App.Config).FirstOrDefault(r => string.Equals(r.Str("process"), name, StringComparison.OrdinalIgnoreCase));
                if (rule != null)
                {
                    try
                    {
                        _game = Process.GetProcessById((int)pid);
                        _gameProcess = name;
                        _gameName = rule.Str("label") ?? name.Replace(".exe", "");
                        _template = rule.Str("template");
                        Log.Info($"Profil automatique : {_gameName} → {_template}");
                    }
                    catch (ArgumentException) { _game = null; }
                }
            }

            string target = _game != null ? _template : App.Config.GetString("autoprofile.fallback", "");
            string key = (target ?? "") + "|" + (_gameName ?? "");
            if (key == _published) return null;
            _published = key;
            return new JObj
            {
                ["enabled"] = true,
                ["template"] = string.IsNullOrEmpty(target) ? null : target,
                ["game"] = _game != null ? _gameName : null,
                ["reason"] = _game != null ? "game" : "fallback",
            };
        }

        private void ReleaseGame()
        {
            _game?.Dispose();
            _game = null;
            _gameName = _gameProcess = _template = null;
        }

        /// <summary>Programmes ayant une fenêtre visible (pour choisir un jeu dans l'éditeur).</summary>
        public static List<string> WindowedProcesses()
        {
            var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcesses())
            {
                try { if (p.MainWindowHandle != IntPtr.Zero && p.SessionId != 0) set.Add(p.ProcessName + ".exe"); }
                catch (InvalidOperationException) { }
                finally { p.Dispose(); }
            }
            return set.ToList();
        }
    }
}
