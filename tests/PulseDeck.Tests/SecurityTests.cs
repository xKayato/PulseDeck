using PulseDeck.Net;
using Xunit;

namespace PulseDeck.Tests
{
    public class SecurityTests
    {
        [Theory]
        [InlineData("127.0.0.1")]
        [InlineData("10.1.2.3")]
        [InlineData("172.16.0.5")]
        [InlineData("172.31.255.1")]
        [InlineData("192.168.1.20")]
        [InlineData("::1")]
        [InlineData("::ffff:192.168.1.20")]
        public void PrivateIpsAreAllowed(string ip) => Assert.True(Security.IsPrivate(ip));

        [Theory]
        [InlineData("8.8.8.8")]
        [InlineData("172.32.0.1")]
        [InlineData("100.64.0.1")]
        [InlineData("169.254.1.1")]
        [InlineData("2001:db8::1")]
        [InlineData("")]
        [InlineData(null)]
        [InlineData("abc")]
        public void PublicOrInvalidIpsAreRefused(string ip) => Assert.False(Security.IsPrivate(ip));

        [Theory]
        [InlineData("192.168.1.20:8787")]
        [InlineData("127.0.0.1")]
        [InlineData("localhost:8787")]
        [InlineData("[::1]:8787")]
        public void LocalHostHeadersAreAllowed(string host) => Assert.True(Security.IsLocalHostHeader(host));

        [Fact]
        public void OwnMachineNameIsAllowed()
        {
            Assert.True(Security.IsLocalHostHeader(System.Environment.MachineName + ":8787"));
            Assert.True(Security.IsLocalHostHeader(System.Environment.MachineName.ToLowerInvariant() + ".local"));
        }

        [Theory]
        [InlineData("evil.example.com")]
        [InlineData("attacker.io:8787")]
        [InlineData("")]
        [InlineData(null)]
        [InlineData("a b")]
        [InlineData("evil.local:8787")]      // audit : nom quelconque résolu en local (DNS rebinding)
        [InlineData("box.home.arpa")]
        [InlineData("autre-pc")]
        public void RebindingHostHeadersAreRefused(string host) => Assert.False(Security.IsLocalHostHeader(host));

        [Theory]
        [InlineData("127.0.0.1:8787")]
        [InlineData("localhost")]
        [InlineData("[::1]:8787")]
        public void EditorAcceptsLoopbackHost(string host) => Assert.True(Security.IsLoopbackHostHeader(host));

        [Theory]
        [InlineData("192.168.1.29:8787")]
        [InlineData("evil.local:8787")]
        [InlineData("127.0.0.1.evil.com")]
        [InlineData("127.0.0.1:8787@evil.com")]
        [InlineData("localhost.evil.com")]
        [InlineData(null)]
        public void EditorRefusesOtherHosts(string host) => Assert.False(Security.IsLoopbackHostHeader(host));

        [Fact]
        public void TokenComparison()
        {
            Assert.True(Security.TokenMatches("abc", "abc"));
            Assert.False(Security.TokenMatches("abd", "abc"));
            Assert.False(Security.TokenMatches("abcd", "abc"));
            Assert.False(Security.TokenMatches("", ""));
            Assert.False(Security.TokenMatches(null, "abc"));
        }

        [Fact]
        public void PinGuardLocksOutPerIp()
        {
            double now = 0;
            var g = new PinGuard(3, 60, () => now);
            for (int i = 0; i < 3; i++)
            {
                Assert.Equal(0, g.RetryAfter("1.1.1.1"));
                g.RecordFailure("1.1.1.1");
            }
            Assert.True(g.RetryAfter("1.1.1.1") > 0);
            Assert.Equal(0, g.RetryAfter("2.2.2.2"));
            now = 61;
            Assert.Equal(0, g.RetryAfter("1.1.1.1"));
        }

        [Fact]
        public void PinGuardGlobalLockout()
        {
            double now = 0;
            var g = new PinGuard(2, 60, () => now);
            for (int i = 0; i < 2 * PinGuard.GlobalLimitFactor; i++) g.RecordFailure("10.0.0." + i);
            Assert.True(g.RetryAfter("10.0.0.250") > 0);
        }

        [Theory]
        [InlineData("../secret.txt")]
        [InlineData("shared/../../x")]
        [InlineData("C:/Windows/win.ini")]
        [InlineData("shared\\base.css")]
        [InlineData("")]
        public void StaticTraversalIsBlocked(string rel) => Assert.Null(StaticFiles.Resolve(System.IO.Path.GetTempPath(), rel));

        [Fact]
        public void WebSocketAcceptKeyMatchesRfcExample() =>
            Assert.Equal("s3pPLMBiTxaQ9kYGzzhZRbK+xOo=", WsConnection.AcceptKey("dGhlIHNhbXBsZSBub25jZQ=="));
    }
}
