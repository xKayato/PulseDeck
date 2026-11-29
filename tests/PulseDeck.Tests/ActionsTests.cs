using System;
using System.Collections.Generic;
using PulseDeck.Actions;
using PulseDeck.Core;
using Xunit;

namespace PulseDeck.Tests
{
    public class ActionsTests
    {
        [Theory]
        [InlineData("ctrl", "shift", "m")]
        [InlineData("f13")]
        [InlineData("alt", "f10")]
        [InlineData("win", "shift", "s")]
        [InlineData("media_play_pause")]
        public void AllowedHotkeys(params string[] keys) => Keyboard.Validate(keys);

        [Theory]
        [InlineData("r")]                     // frappe de texte
        [InlineData("shift", "r")]            // Shift seul n'est pas un vrai modificateur
        [InlineData("space")]
        [InlineData("ctrl", "a", "b")]        // deux touches principales
        [InlineData("ctrl", "ctrl")]
        [InlineData("ctrl", "lwin")]          // touche inconnue
        [InlineData("ctrl", "shift", "alt", "win", "x")]  // trop de touches
        [InlineData("CTRL", "Alt", "Delete")]  // audit : raccourcis système sensibles
        [InlineData("win", "r")]
        [InlineData("win", "x")]
        [InlineData("alt", "f4")]
        [InlineData("ctrl", "shift", "esc")]
        [InlineData("shift", "delete")]
        [InlineData("delete")]
        [InlineData("ctrl", "shift", "enter")]
        public void RejectedHotkeys(params string[] keys) => Assert.Throws<ArgumentException>(() => Keyboard.Validate(keys));

        [Fact]
        public void ModifiersAreSentFirst() =>
            Assert.Equal(new[] { "ctrl", "shift", "m" }, Keyboard.Validate(new[] { "m", "ctrl", "shift" }));

        [Theory]
        [InlineData("shell.exec")]
        [InlineData("process.start")]
        [InlineData("")]
        public void UnknownKindsAreRejected(string kind) =>
            Assert.Throws<ArgumentException>(() => ActionRunner.Validate(new JObj { ["kind"] = kind }));

        [Theory]
        [InlineData("Discord.exe", true)]
        [InlineData("Spotify", true)]
        [InlineData("..\\evil", false)]
        [InlineData("a|b", false)]
        [InlineData("", false)]
        public void ProcessNamesAreValidated(string name, bool ok)
        {
            var action = new JObj { ["kind"] = "audio.app_mute", ["process"] = name };
            if (ok) ActionRunner.Validate(action);
            else Assert.Throws<ArgumentException>(() => ActionRunner.Validate(action));
        }

        [Fact]
        public void HotkeyActionValidatesKeys()
        {
            ActionRunner.Validate(new JObj { ["kind"] = "keyboard.hotkey", ["keys"] = new List<object> { "ctrl", "f13" } });
            Assert.Throws<ArgumentException>(() =>
                ActionRunner.Validate(new JObj { ["kind"] = "keyboard.hotkey", ["keys"] = new List<object> { "x" } }));
        }

        [Fact]
        public void KeysMustBeAList() =>
            Assert.Throws<ArgumentException>(() => ActionRunner.Validate(new JObj { ["kind"] = "keyboard.hotkey", ["keys"] = "ctrl+shift+m" }));

        [Fact]
        public void MacroDelayNaNIsRejected()
        {
            var macro = new JObj { ["kind"] = "macro", ["steps"] = new List<object> { new JObj { ["delay_ms"] = "NaN" }, new JObj { ["kind"] = "media.next" } } };
            Assert.Throws<ArgumentException>(() => ActionRunner.Validate(macro));
        }
    }
}
