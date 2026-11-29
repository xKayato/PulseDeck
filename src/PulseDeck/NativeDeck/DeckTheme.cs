using System.Collections.Generic;
using System.Drawing;

namespace PulseDeck.NativeDeck
{
    /// <summary>Les 5 thèmes du dashboard web, transposés pour le rendu natif (mêmes couleurs).</summary>
    public sealed class DeckTheme
    {
        public string Name;
        public Color Bg, Surface, Surface2, Border, Text, Muted, Accent, C1, C2, C3, C4, Ok, Warn, Crit, Track;
        public float Radius = 14f;
        public bool Mono;        // chiffres en police à chasse fixe (Cyberpunk)
        public bool Glow;        // halo léger (Néon)
        public bool Clipped;     // coins coupés (Cyberpunk)

        private static Color H(string hex) => ColorTranslator.FromHtml(hex);

        public static readonly string[] Order = { "dark", "light", "oled", "neon", "cyberpunk" };

        public static DeckTheme Get(string name)
        {
            switch (name)
            {
                case "light":
                    return new DeckTheme
                    {
                        Name = name, Bg = H("#eef1f6"), Surface = H("#ffffff"), Surface2 = H("#f4f6fa"), Border = H("#dde2ea"),
                        Text = H("#141821"), Muted = H("#5d6576"), Accent = H("#2f6bff"), C1 = H("#2f6bff"), C2 = H("#0f9f6e"),
                        C3 = H("#d9840b"), C4 = H("#e0365a"), Ok = H("#18a058"), Warn = H("#d98a00"), Crit = H("#e02e3c"), Track = H("#e4e8ef"),
                    };
                case "oled":
                    return new DeckTheme
                    {
                        Name = name, Bg = H("#000000"), Surface = H("#000000"), Surface2 = H("#0a0a0a"), Border = H("#141414"),
                        Text = H("#f2f2f2"), Muted = H("#7d7d7d"), Accent = H("#3d8bff"), C1 = H("#3d8bff"), C2 = H("#27d796"),
                        C3 = H("#ffb02e"), C4 = H("#ff5277"), Ok = H("#2ecc71"), Warn = H("#f5a623"), Crit = H("#ff4d4f"), Track = H("#161616"),
                    };
                case "neon":
                    return new DeckTheme
                    {
                        Name = name, Bg = H("#07060f"), Surface = H("#0f0d1e"), Surface2 = H("#17142c"), Border = H("#2a2350"),
                        Text = H("#ece8ff"), Muted = H("#8f87b8"), Accent = H("#00f0ff"), C1 = H("#00f0ff"), C2 = H("#ff2bd6"),
                        C3 = H("#b8ff2b"), C4 = H("#ffae00"), Ok = H("#2bff88"), Warn = H("#ffd000"), Crit = H("#ff2b5e"), Track = H("#1d1838"),
                        Glow = true,
                    };
                case "cyberpunk":
                    return new DeckTheme
                    {
                        Name = name, Bg = H("#0b0b10"), Surface = H("#14131b"), Surface2 = H("#1c1a25"), Border = H("#3a3420"),
                        Text = H("#f5f0e1"), Muted = H("#a39d86"), Accent = H("#fcee0a"), C1 = H("#fcee0a"), C2 = H("#00f0ff"),
                        C3 = H("#ff003c"), C4 = H("#b06bff"), Ok = H("#00ff9f"), Warn = H("#fcee0a"), Crit = H("#ff003c"), Track = H("#24222d"),
                        Radius = 2f, Mono = true, Clipped = true,
                    };
                default:
                    return new DeckTheme
                    {
                        Name = "dark", Bg = H("#0f1115"), Surface = H("#171a21"), Surface2 = H("#1f232c"), Border = H("#262b36"),
                        Text = H("#e8eaf0"), Muted = H("#8a91a2"), Accent = H("#4f8cff"), C1 = H("#4f8cff"), C2 = H("#2ecc9a"),
                        C3 = H("#ffb547"), C4 = H("#ff6b8b"), Ok = H("#2ecc71"), Warn = H("#f5a623"), Crit = H("#ff4d4f"), Track = H("#262b36"),
                    };
            }
        }

        public Color[] Series => new[] { C1, C2, C3, C4 };

        public static Color Mix(Color a, Color b, float t) => Color.FromArgb(
            (int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

        public static bool TryParse(string hex, out Color c)
        {
            c = Color.Empty;
            if (hex == null || hex.Length != 7 || hex[0] != '#') return false;
            try { c = ColorTranslator.FromHtml(hex); return true; }
            catch (System.Exception) { return false; }
        }
    }
}
