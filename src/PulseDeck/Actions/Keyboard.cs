using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace PulseDeck.Actions
{
    /// <summary>Raccourcis clavier via Win32 SendInput, limités à une LISTE BLANCHE de touches.
    /// Un raccourci = une combinaison unique (pas de saisie de texte, pas de séquences).</summary>
    public static class Keyboard
    {
        public const int MaxKeys = 4;

        private sealed class Key
        {
            public ushort Vk;
            public bool Modifier, Extended, NeedsModifier;
        }

        private static readonly Dictionary<string, Key> Keys = BuildKeys();

        /// <summary>Raccourcis système refusés même s'ils sont composés de touches autorisées : boîte
        /// « Exécuter », menu Win+X, Ctrl+Alt+Suppr, gestionnaire des tâches, fermeture de fenêtre,
        /// suppression définitive, exécution en administrateur. (Modificateurs triés, touche en dernier.)</summary>
        private static readonly HashSet<string> Blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "win+r", "shift+win+r", "win+x", "alt+ctrl+delete", "ctrl+shift+esc", "alt+f4", "shift+delete",
            "ctrl+shift+enter", "alt+ctrl+shift+enter", "shift+win+enter",
        };

        private static Dictionary<string, Key> BuildKeys()
        {
            var k = new Dictionary<string, Key>(StringComparer.OrdinalIgnoreCase);
            void Add(string name, ushort vk, bool mod = false, bool ext = false, bool needsMod = false) =>
                k[name] = new Key { Vk = vk, Modifier = mod, Extended = ext, NeedsModifier = needsMod };

            Add("ctrl", 0x11, mod: true); Add("shift", 0x10, mod: true); Add("alt", 0x12, mod: true); Add("win", 0x5B, mod: true, ext: true);
            // Lettres, chiffres et touches de saisie : uniquement avec Ctrl, Alt ou Win (aucune frappe de texte)
            for (char c = 'A'; c <= 'Z'; c++) Add(c.ToString(), c, needsMod: true);
            for (char c = '0'; c <= '9'; c++) Add(c.ToString(), c, needsMod: true);
            Add("space", 0x20, needsMod: true); Add("enter", 0x0D, needsMod: true); Add("tab", 0x09, needsMod: true);
            Add("backspace", 0x08, needsMod: true);
            // Touches de fonction F1-F24 (F13-F24 : idéales pour des raccourcis sans conflit)
            for (int i = 1; i <= 24; i++) Add("f" + i, (ushort)(0x70 + i - 1));
            Add("esc", 0x1B);
            Add("up", 0x26, ext: true); Add("down", 0x28, ext: true); Add("left", 0x25, ext: true); Add("right", 0x27, ext: true);
            Add("home", 0x24, ext: true); Add("end", 0x23, ext: true); Add("pageup", 0x21, ext: true); Add("pagedown", 0x22, ext: true);
            Add("insert", 0x2D, ext: true); Add("delete", 0x2E, ext: true, needsMod: true); Add("printscreen", 0x2C, ext: true); Add("pause", 0x13);
            Add("scrolllock", 0x91);
            // Multimédia
            Add("media_play_pause", 0xB3, ext: true); Add("media_next", 0xB0, ext: true); Add("media_prev", 0xB1, ext: true);
            Add("media_stop", 0xB2, ext: true); Add("volume_mute", 0xAD, ext: true); Add("volume_down", 0xAE, ext: true);
            Add("volume_up", 0xAF, ext: true);
            return k;
        }

        public static IEnumerable<string> AllowedKeys => Keys.Keys;

        /// <summary>Valide une combinaison ; lève ArgumentException si elle sort de la liste blanche.</summary>
        public static List<string> Validate(IEnumerable<string> keys)
        {
            var list = (keys ?? Enumerable.Empty<string>()).Select(x => (x ?? "").Trim().ToLowerInvariant()).Where(x => x.Length > 0).ToList();
            if (list.Count == 0 || list.Count > MaxKeys) throw new ArgumentException($"1 à {MaxKeys} touches attendues");
            if (list.Distinct().Count() != list.Count) throw new ArgumentException("touche en double");
            foreach (var name in list)
                if (!Keys.ContainsKey(name)) throw new ArgumentException($"touche non autorisée : {name}");
            var main = list.Where(n => !Keys[n].Modifier).ToList();
            if (main.Count > 1) throw new ArgumentException("une seule touche principale par raccourci");
            bool strongModifier = list.Any(n => n == "ctrl" || n == "alt" || n == "win");
            string combo = string.Join("+", list.Where(n => Keys[n].Modifier).OrderBy(n => n, StringComparer.Ordinal).Concat(main));
            if (Blocked.Contains(combo))
                throw new ArgumentException($"raccourci système non autorisé : {combo} (exécution, fermeture, suppression ou sécurité de Windows)");
            if (main.Count == 1 && Keys[main[0]].NeedsModifier && !strongModifier)
                throw new ArgumentException($"« {main[0]} » doit être combinée avec Ctrl, Alt ou Win");
            // modificateurs d'abord, touche principale en dernier
            return list.Where(n => Keys[n].Modifier).Concat(main).ToList();
        }

        /// <summary>Envoie la combinaison (appui dans l'ordre, relâchement en ordre inverse).</summary>
        public static void Send(IEnumerable<string> keys)
        {
            var ordered = Validate(keys);
            var inputs = new List<INPUT>();
            foreach (var n in ordered) inputs.Add(Make(Keys[n], false));
            for (int i = ordered.Count - 1; i >= 0; i--) inputs.Add(Make(Keys[ordered[i]], true));
            var arr = inputs.ToArray();
            uint sent = SendInput((uint)arr.Length, arr, Marshal.SizeOf(typeof(INPUT)));
            if (sent != arr.Length)
                throw new InvalidOperationException("SendInput bloqué (application au premier plan lancée en administrateur, ou anti-cheat)");
        }

        private static INPUT Make(Key k, bool up) => new INPUT
        {
            type = 1, // INPUT_KEYBOARD
            u = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = k.Vk,
                    dwFlags = (up ? 0x0002u : 0) | (k.Extended ? 0x0001u : 0),
                },
            },
        };

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT { public uint type; public InputUnion u; }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    }
}
