using System;
using System.Collections.Generic;
using PulseDeck.Core;
using Xunit;

namespace PulseDeck.Tests
{
    public class JsonTests
    {
        [Fact]
        public void RoundTrip()
        {
            var src = "{\"a\":1,\"b\":-2.5,\"c\":\"x\\\"y\\n\",\"d\":[true,false,null],\"e\":{\"f\":\"\\u00e9\"}}";
            var o = Json.ParseObject(src);
            Assert.Equal(1L, o["a"]);
            Assert.Equal(-2.5, o["b"]);
            Assert.Equal("x\"y\n", o["c"]);
            Assert.Equal(3, ((List<object>)o["d"]).Count);
            Assert.Equal("é", o.Obj("e").Str("f"));
            Assert.Equal(src.Replace("\\u00e9", "é"), Json.Serialize(o));
        }

        [Fact]
        public void NaNBecomesNull() => Assert.Equal("[null,1.5]", Json.Serialize(new object[] { double.NaN, 1.5 }));

        [Fact]
        public void EscapesHtmlAndControlChars() =>
            Assert.Equal("\"\\u003c/script>\\u0001\\u2028\"", Json.Serialize("</script>\u0001\u2028"));

        [Theory]
        [InlineData("{")]
        [InlineData("{\"a\":}")]
        [InlineData("[1,]")]
        [InlineData("\"abc")]
        [InlineData("{} x")]
        [InlineData("tru")]
        public void InvalidJsonThrows(string s) => Assert.Throws<FormatException>(() => Json.Parse(s));

        [Fact]
        public void DepthIsLimited() =>
            Assert.Throws<FormatException>(() => Json.Parse(new string('[', 200) + new string(']', 200)));
    }
}
