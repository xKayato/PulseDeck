using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using PulseDeck.Core;
using PulseDeck.Media;

namespace PulseDeck.Actions
{
    /// <summary>Exécution des actions de boutons. LISTE FERMÉE : aucune action ne peut exécuter une commande
    /// ou un script. Seule exception encadrée : « app.launch » ouvre une application de la liste blanche
    /// définie sur le PC (Launchers) — le bouton ne contient qu'un identifiant, jamais un chemin.</summary>
    public sealed class ActionRunner
    {
        public static readonly string[] Kinds =
        {
            "keyboard.hotkey",
            "media.play_pause", "media.next", "media.prev", "media.seek",
            "audio.mic_toggle", "audio.mic_mute", "audio.mic_unmute",
            "audio.master_mute", "audio.master_volume",
            "audio.app_mute", "audio.app_volume",
            "discord.toggle_mute", "discord.toggle_deafen",
            "ui.switch_template", "ui.switch_theme",
            "app.launch",
            "obs.scene", "obs.stream_toggle", "obs.record_toggle", "obs.record_pause",
            "obs.replay_toggle", "obs.replay_save", "obs.mute_toggle",
            "macro",
        };

        public const int MacroMaxSteps = 20;
        public const int MacroMaxDelayMs = 5000;
        public const int MacroMaxTotalMs = 15000;
        /// <summary>Une macro à la fois : deux appuis rapides ne s'entremêlent pas.</summary>
        private readonly System.Threading.SemaphoreSlim _macroLock = new System.Threading.SemaphoreSlim(1, 1);

        private static readonly Regex ProcessName = new Regex(@"^[\w .()+-]{1,64}(\.exe)?\z", RegexOptions.CultureInvariant);
        private readonly PulseApp _app;

        public ActionRunner(PulseApp app) { _app = app; }

        /// <summary>Validation sans exécution (utilisée aussi par l'éditeur).</summary>
        public static void Validate(JObj action)
        {
            string kind = action?.Str("kind") ?? throw new ArgumentException("action sans 'kind'");
            if (!Kinds.Contains(kind)) throw new ArgumentException("action inconnue : " + kind);
            switch (kind)
            {
                case "keyboard.hotkey":
                    if (!(action.Get("keys") is List<object>)) throw new ArgumentException("touches attendues sous forme de liste");
                    Keyboard.Validate(Strings(action.Get("keys")));
                    break;
                case "audio.app_mute":
                case "audio.app_volume":
                    string p = action.Str("process");
                    if (p == null || !ProcessName.IsMatch(p)) throw new ArgumentException("nom de processus invalide");
                    break;
                case "macro":
                    ValidateMacro(action);
                    break;
                case "app.launch":
                    if (!Launchers.IsValidId(action.Str("launcher"))) throw new ArgumentException("application à lancer invalide");
                    break;
                case "obs.scene":
                    if (!ObsName(action.Str("scene"))) throw new ArgumentException("scène OBS invalide");
                    break;
                case "obs.mute_toggle":
                    if (!ObsName(action.Str("input"))) throw new ArgumentException("source audio OBS invalide");
                    break;
            }
        }

        /// <summary>Macro = suite d'étapes : actions de la liste blanche (pas de macro imbriquée ni
        /// d'action d'interface) et pauses bornées.</summary>
        private static void ValidateMacro(JObj macro)
        {
            if (!(macro.Get("steps") is List<object> steps) || steps.Count == 0) throw new ArgumentException("macro sans étape");
            if (steps.Count > MacroMaxSteps) throw new ArgumentException($"macro : {MacroMaxSteps} étapes maximum");
            double total = 0;
            int n = 0;
            foreach (var s in steps)
            {
                n++;
                if (!(s is JObj step)) throw new ArgumentException($"macro : étape {n} invalide");
                if (step.Get("delay_ms") != null)
                {
                    double d = step.Num("delay_ms", -1);
                    if (!(d >= 0 && d <= MacroMaxDelayMs)) throw new ArgumentException($"macro : pause de 0 à {MacroMaxDelayMs} ms");
                    total += d;
                    continue;
                }
                string kind = step.Str("kind");
                if (kind == "macro" || (kind != null && kind.StartsWith("ui."))) throw new ArgumentException($"macro : étape {n} non autorisée ({kind})");
                try { Validate(step); }
                catch (ArgumentException ex) { throw new ArgumentException($"macro, étape {n} : {ex.Message}"); }
            }
            if (total > MacroMaxTotalMs) throw new ArgumentException($"macro : {MacroMaxTotalMs / 1000} s de pauses au total maximum");
        }

        private static bool ObsName(string s) => !string.IsNullOrWhiteSpace(s) && s.Length <= 64 && !s.Any(char.IsControl);

        private static IEnumerable<string> Strings(object v) =>
            v is List<object> l ? l.OfType<string>() : v is string s ? s.Split('+') : Enumerable.Empty<string>();

        public async Task<JObj> RunAsync(JObj action)
        {
            Validate(action);
            string kind = action.Str("kind");
            var result = new JObj { ["ok"] = true, ["kind"] = kind };
            if (SafeMode.On && !kind.StartsWith("ui."))
            {
                Log.Info($"[mode test] action validée sans effet : {kind}");
                result["dry_run"] = true;
                return result;
            }
            switch (kind)
            {
                case "macro":
                    if (!await _macroLock.WaitAsync(0).ConfigureAwait(false)) throw new InvalidOperationException("une macro est déjà en cours");
                    try
                    {
                        int done = 0;
                        foreach (var step in ((List<object>)action.Get("steps")).OfType<JObj>())
                        {
                            if (step.Get("delay_ms") != null)
                                await Task.Delay((int)step.Num("delay_ms")).ConfigureAwait(false);
                            else
                                await RunAsync(step).ConfigureAwait(false);
                            done++;
                        }
                        result["steps"] = (long)done;
                    }
                    finally { _macroLock.Release(); }
                    break;
                case "keyboard.hotkey":
                    Keyboard.Send(Strings(action.Get("keys")));
                    break;
                case "media.play_pause": result["ok"] = await _app.Smtc.CommandAsync("play_pause").ConfigureAwait(false); break;
                case "media.next": result["ok"] = await _app.Smtc.CommandAsync("next").ConfigureAwait(false); break;
                case "media.prev": result["ok"] = await _app.Smtc.CommandAsync("prev").ConfigureAwait(false); break;
                case "media.seek":
                    double delta = Math.Max(-600, Math.Min(600, action.Num("delta_s", 10)));
                    result["ok"] = await _app.Smtc.CommandAsync("seek", delta).ConfigureAwait(false);
                    break;
                case "audio.mic_toggle": result["mic_muted"] = CoreAudio.SetMicMute(null); break;
                case "audio.mic_mute": result["mic_muted"] = CoreAudio.SetMicMute(true); break;
                case "audio.mic_unmute": result["mic_muted"] = CoreAudio.SetMicMute(false); break;
                case "audio.master_mute": CoreAudio.ToggleMasterMute(); break;
                case "audio.master_volume":
                    CoreAudio.SetMaster(Level(action, "level"), Level(action, "delta"), null);
                    break;
                case "audio.app_mute":
                    result["sessions"] = (long)CoreAudio.SetAppVolume(action.Str("process"), null, null, null, toggleMute: true);
                    break;
                case "audio.app_volume":
                    result["sessions"] = (long)CoreAudio.SetAppVolume(action.Str("process"), Level(action, "level"), Level(action, "delta"), null);
                    break;
                case "discord.toggle_mute":
                case "discord.toggle_deafen":
                    // API locale de Discord (pas de touche simulée : fonctionne en jeu)
                    await _app.Discord.EnsureConnectedAsync().ConfigureAwait(false);
                    if (kind == "discord.toggle_mute") await _app.Discord.SetVoiceAsync(!_app.Discord.SelfMute, null).ConfigureAwait(false);
                    else await _app.Discord.SetVoiceAsync(null, !_app.Discord.SelfDeaf).ConfigureAwait(false);
                    result["self_mute"] = _app.Discord.SelfMute;
                    result["self_deaf"] = _app.Discord.SelfDeaf;
                    break;
                case "ui.switch_template":
                case "ui.switch_theme":
                    result["client"] = true; // exécutée par le navigateur
                    break;
                case "app.launch":
                    result["launched"] = _app.Launchers.Launch(action.Str("launcher"));
                    break;
                default:
                    if (kind.StartsWith("obs.")) result["obs"] = await _app.Obs.CommandAsync(kind, action).ConfigureAwait(false);
                    break;
            }
            _app.Audio.Invalidate();
            return result;
        }

        /// <summary>Niveaux exprimés en % (0-100) dans les templates.</summary>
        private static float? Level(JObj a, string key) =>
            a.Get(key) == null ? (float?)null : (float)(Math.Max(-100, Math.Min(100, a.Num(key))) / 100.0);
    }
}
