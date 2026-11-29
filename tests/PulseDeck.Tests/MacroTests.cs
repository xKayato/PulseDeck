using System;
using System.Collections.Generic;
using PulseDeck.Actions;
using PulseDeck.Core;
using Xunit;

namespace PulseDeck.Tests
{
    public class MacroTests
    {
        private static JObj Macro(params object[] steps) => new JObj { ["kind"] = "macro", ["steps"] = new List<object>(steps) };
        private static JObj Hotkey(params string[] keys) => new JObj { ["kind"] = "keyboard.hotkey", ["keys"] = new List<object>(keys) };
        private static JObj Delay(double ms) => new JObj { ["delay_ms"] = ms };

        [Fact]
        public void ValidMacro() =>
            ActionRunner.Validate(Macro(Hotkey("ctrl", "shift", "m"), Delay(200), new JObj { ["kind"] = "audio.mic_toggle" }));

        [Fact]
        public void EmptyMacroRejected() => Assert.Throws<ArgumentException>(() => ActionRunner.Validate(Macro()));

        [Fact]
        public void NestedMacroRejected() =>
            Assert.Throws<ArgumentException>(() => ActionRunner.Validate(Macro(Macro(Hotkey("f13")))));

        [Fact]
        public void UiStepRejected() =>
            Assert.Throws<ArgumentException>(() => ActionRunner.Validate(Macro(new JObj { ["kind"] = "ui.switch_theme" })));

        [Fact]
        public void TextTypingStillImpossible() =>
            Assert.Throws<ArgumentException>(() => ActionRunner.Validate(Macro(Hotkey("r"), Hotkey("u"), Hotkey("n"))));

        [Fact]
        public void DelaysAreBounded()
        {
            Assert.Throws<ArgumentException>(() => ActionRunner.Validate(Macro(Delay(6000))));
            Assert.Throws<ArgumentException>(() => ActionRunner.Validate(Macro(Delay(5000), Delay(5000), Delay(5000), Delay(5000))));
            Assert.Throws<ArgumentException>(() => ActionRunner.Validate(Macro(Delay(-1))));
        }

        [Fact]
        public void StepCountBounded()
        {
            var steps = new object[ActionRunner.MacroMaxSteps + 1];
            for (int i = 0; i < steps.Length; i++) steps[i] = Hotkey("f13");
            Assert.Throws<ArgumentException>(() => ActionRunner.Validate(Macro(steps)));
        }

        [Fact]
        public void SanitizeKeepsMacroSteps()
        {
            var t = TemplateStore.Sanitize(Json.ParseObject(
                "{\"widgets\":[{\"type\":\"button\",\"options\":{\"action\":{\"kind\":\"macro\",\"steps\":[" +
                "{\"kind\":\"keyboard.hotkey\",\"keys\":[\"F13\"],\"evil\":1},{\"delay_ms\":250.7}]}}}]}"));
            var a = ((JObj)((List<object>)t["widgets"])[0]).Obj("options").Obj("action");
            var steps = (List<object>)a["steps"];
            Assert.Equal(2, steps.Count);
            Assert.False(((JObj)steps[0]).ContainsKey("evil"));
            Assert.Equal(251.0, ((JObj)steps[1])["delay_ms"]);
        }
    }
}
