using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using PulseDeck.Core;
using PulseDeck.Net;
using PulseDeck.Obs;
using Xunit;

namespace PulseDeck.Tests
{
    /// <summary>Protocole obs-websocket v5 contre un faux serveur OBS local (OBS n'est pas requis).</summary>
    public class ObsTests
    {
        private const string Password = "mot-de-passe-de-test";
        private const string Salt = "c2VsLWRlLXRlc3Q=";
        private const string Challenge = "ZOOmZGVmaS1kZS10ZXN0";

        private static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int p = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return p;
        }

        /// <summary>Faux OBS : Hello avec authentification, réponses aux requêtes, événement de scène.</summary>
        private static HttpServer FakeObs(int port, List<string> received)
        {
            var server = new HttpServer(req =>
            {
                string accept = WsConnection.ValidateHandshake(req);
                return Task.FromResult(WsConnection.UpgradeResponse(accept, async (stream, ct) =>
                {
                    var ws = new WsConnection(stream);
                    await ws.SendTextAsync("{\"op\":0,\"d\":{\"obsWebSocketVersion\":\"5.5.0\",\"rpcVersion\":1,\"authentication\":{\"challenge\":\"" + Challenge + "\",\"salt\":\"" + Salt + "\"}}}");
                    string scene = "Jeu";
                    await ws.RunAsync(async text =>
                    {
                        var msg = Json.ParseObject(text);
                        var d = msg.Obj("d");
                        if (msg.Num("op") == 1)
                        {
                            bool ok = d.Str("authentication") == ObsClient.AuthString(Password, Salt, Challenge);
                            if (ok) await ws.SendTextAsync("{\"op\":2,\"d\":{\"negotiatedRpcVersion\":1}}");
                            else await ws.CloseAsync();
                            return;
                        }
                        string type = d.Str("requestType"), id = d.Str("requestId");
                        lock (received) received.Add(type);
                        JObj data = new JObj();
                        bool result = true;
                        switch (type)
                        {
                            case "GetSceneList":
                                data = Json.ParseObject("{\"currentProgramSceneName\":\"" + scene + "\",\"scenes\":[{\"sceneName\":\"Pause\",\"sceneIndex\":0},{\"sceneName\":\"Jeu\",\"sceneIndex\":1}]}");
                                break;
                            case "GetStreamStatus": data = Json.ParseObject("{\"outputActive\":false}"); break;
                            case "GetRecordStatus": data = Json.ParseObject("{\"outputActive\":true,\"outputPaused\":false}"); break;
                            case "GetReplayBufferStatus": result = false; break; // tampon non configuré
                            case "SetCurrentProgramScene":
                                scene = d.Obj("requestData").Str("sceneName");
                                await ws.SendTextAsync("{\"op\":5,\"d\":{\"eventType\":\"CurrentProgramSceneChanged\",\"eventIntent\":4,\"eventData\":{\"sceneName\":\"" + scene + "\"}}}");
                                break;
                        }
                        var resp = new JObj
                        {
                            ["op"] = 7L,
                            ["d"] = new JObj
                            {
                                ["requestType"] = type, ["requestId"] = id,
                                ["requestStatus"] = new JObj { ["result"] = result, ["code"] = result ? 100L : 604L, ["comment"] = result ? null : "replay buffer non configuré" },
                                ["responseData"] = data,
                            },
                        };
                        await ws.SendTextAsync(Json.Serialize(resp));
                    }, ct);
                }));
            });
            server.Start(new[] { "127.0.0.1" }, port);
            return server;
        }

        private static Config TestConfig(int port, string password)
        {
            var c = new Config(Path.Combine(Path.GetTempPath(), "pulsedeck-obs-" + Guid.NewGuid().ToString("N") + ".json"));
            c.Set("obs.enabled", true);
            c.Set("obs.port", (long)port);
            c.Set("obs.password", password);
            return c;
        }

        [Fact]
        public async Task ConnectsAuthenticatesAndFollowsEvents()
        {
            int port = FreePort();
            var received = new List<string>();
            var server = FakeObs(port, received);
            var obs = new ObsClient(TestConfig(port, Password));
            try
            {
                await obs.EnsureConnectedAsync();
                Assert.True(obs.Connected);
                Assert.Equal("Jeu", obs.Scene);
                Assert.Equal(new[] { "Jeu", "Pause" }, obs.Scenes);
                Assert.True(obs.Recording);
                Assert.False(obs.Streaming);
                Assert.Null(obs.ReplayActive);

                await obs.CommandAsync("obs.scene", new JObj { ["scene"] = "Pause" });
                for (int i = 0; i < 50 && obs.Scene != "Pause"; i++) await Task.Delay(20);
                Assert.Equal("Pause", obs.Scene);
                lock (received) Assert.Contains("SetCurrentProgramScene", received);
            }
            finally
            {
                obs.Disconnect();
                server.Stop();
            }
        }

        [Fact]
        public async Task WrongPasswordIsReported()
        {
            int port = FreePort();
            var server = FakeObs(port, new List<string>());
            var obs = new ObsClient(TestConfig(port, "mauvais"));
            try
            {
                var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => obs.EnsureConnectedAsync());
                Assert.False(obs.Connected);
                Assert.NotNull(obs.LastError);
            }
            finally { server.Stop(); }
        }

        [Fact]
        public async Task ObsClosedGivesFriendlyError()
        {
            var obs = new ObsClient(TestConfig(FreePort(), ""));
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => obs.EnsureConnectedAsync());
            Assert.Contains("OBS", ex.Message);
        }
    }
}
