using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using PulseDeck.Core;
using PulseDeck.Media;

namespace PulseDeck.Actions
{
    /// <summary>Exécution des actions de boutons. LISTE FERMÉE : aucune action ne peut lancer un programme,
    /// un script ou une commande shell.</summary>
    public sealed class ActionRunner
    {
        public static readonly string[] Kinds =
        {
            "keyboard.hotkey",
            "media.play_pause", "media.next", "media.prev", "media.seek",
            "audio.mic_toggle", "audio.mic_mute", "audio.mic_unmute",
            "audio.master_mute", "audio.master_volume",
            "audio.app_mute", "audio.app_volume",
            "ui.switch_template", "ui.switch_theme",
        };

        private static readonly Regex ProcessName = new Regex(@"^[\w .()+-]{1,64}(\.exe)?$", RegexOptions.CultureInvariant);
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
                    Keyboard.Validate(Strings(action.Get("keys")));
                    break;
                case "audio.app_mute":
                case "audio.app_volume":
                    string p = action.Str("process");
                    if (p == null || !ProcessName.IsMatch(p)) throw new ArgumentException("nom de processus invalide");
                    break;
            }
        }

        private static IEnumerable<string> Strings(object v) =>
            v is List<object> l ? l.OfType<string>() : v is string s ? s.Split('+') : Enumerable.Empty<string>();

        public async Task<JObj> RunAsync(JObj action)
        {
            Validate(action);
            string kind = action.Str("kind");
            var result = new JObj { ["ok"] = true, ["kind"] = kind };
            switch (kind)
            {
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
                case "ui.switch_template":
                case "ui.switch_theme":
                    result["client"] = true; // exécutée par le navigateur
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
