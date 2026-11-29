using System;
using System.Collections.Generic;
using PulseDeck.Core;
using Xunit;

namespace PulseDeck.Tests
{
    public class TemplateTests
    {
        private static JObj Parse(string json) => Json.ParseObject(json);

        [Fact]
        public void SanitizeClampsGridAndPositions()
        {
            var t = TemplateStore.Sanitize(Parse(
                "{\"name\":\"a\\u0007b\",\"theme\":\"hacker\",\"grid\":{\"columns\":999,\"rows\":-2}," +
                "\"widgets\":[{\"type\":\"gauge\",\"x\":50,\"y\":50,\"w\":99,\"h\":99,\"options\":{\"metric\":\"cpu.temp\",\"evil\":\"<x>\"}}]}"));
            Assert.Equal("ab", t.Str("name"));
            Assert.Equal("dark", t.Str("theme"));
            Assert.Equal((long)TemplateStore.MaxGrid, t.Obj("grid")["columns"]);
            Assert.Equal(1L, t.Obj("grid")["rows"]);
            var w = (JObj)((List<object>)t["widgets"])[0];
            Assert.Equal((long)TemplateStore.MaxGrid - 1, w["x"]); // x=50 ramené dans la grille
            Assert.Equal(0L, w["y"]);
            Assert.Equal(1L, w["w"]);
            Assert.Equal(1L, w["h"]);
            Assert.False(w.Obj("options").ContainsKey("evil"));
            Assert.Equal("cpu.temp", w.Obj("options").Str("metric"));
        }

        [Theory]
        [InlineData("{\"widgets\":[{\"type\":\"script\"}]}")]
        [InlineData("{\"widgets\":[{\"type\":\"button\",\"options\":{\"action\":{\"kind\":\"shell.exec\"}}}]}")]
        [InlineData("{\"widgets\":[{\"type\":\"button\",\"options\":{\"action\":{\"kind\":\"keyboard.hotkey\",\"keys\":[\"r\"]}}}]}")]
        [InlineData("{\"widgets\":\"nope\"}")]
        public void SanitizeRejectsDangerousContent(string json) =>
            Assert.Throws<FormatException>(() => TemplateStore.Sanitize(Parse(json)));

        [Fact]
        public void SanitizeDeduplicatesWidgetIdsAndFiltersColors()
        {
            var t = TemplateStore.Sanitize(Parse(
                "{\"widgets\":[{\"id\":\"a\",\"type\":\"button\",\"options\":{\"color\":\"red;x\",\"icon\":\"../x\"}},{\"id\":\"a\",\"type\":\"clock\"}]}"));
            var ws = (List<object>)t["widgets"];
            Assert.NotEqual(((JObj)ws[0]).Str("id"), ((JObj)ws[1]).Str("id"));
            var o = ((JObj)ws[0]).Obj("options");
            Assert.False(o.ContainsKey("color"));
            Assert.False(o.ContainsKey("icon"));
        }

        [Theory]
        [InlineData("Gaming Paysage", "gaming-paysage")]
        [InlineData("Bureau & Média", "bureau-media")]
        [InlineData("../../etc", "etc")]
        [InlineData("", "profil")]
        public void SlugIsSafe(string name, string expected) => Assert.Equal(expected, TemplateStore.Slug(name));

        [Theory]
        [InlineData("gaming-paysage", true)]
        [InlineData("..\\x", false)]
        [InlineData("a/b", false)]
        [InlineData("CON", false)]
        [InlineData("con", false)]
        [InlineData("lpt1", false)]
        [InlineData("console", true)]
        public void TemplateIds(string id, bool ok) => Assert.Equal(ok, TemplateStore.IsValidId(id));
    }
}
