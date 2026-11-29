using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using PulseDeck.Core;

namespace PulseDeck.Net
{
    /// <summary>Hub WebSocket : abonnements par topic, diffusion, mode veille.
    /// Protocole : voir docs/protocol.md.</summary>
    public sealed class Hub
    {
        public sealed class Client
        {
            public WsConnection Ws;
            public IPAddress Ip;
            public HashSet<string> Topics = new HashSet<string>(StringComparer.Ordinal);
            public DateTime ConnectedAt = DateTime.UtcNow;
        }

        private readonly PulseApp _app;
        private readonly object _gate = new object();
        private readonly List<Client> _clients = new List<Client>();
        public long MessagesOut;
        public long BytesOut;

        public Hub(PulseApp app) { _app = app; }

        public int ClientCount { get { lock (_gate) return _clients.Count + _locals.Count; } }

        /// <summary>Nombre d'écrans connectés (infobulle de la barre des tâches).</summary>
        public event Action<int> ClientsChanged;

        // ------------------------------------------------------------------ topics
        public HashSet<string> KnownTopics()
        {
            var set = new HashSet<string>(StringComparer.Ordinal) { "modules", "templates" };
            foreach (var c in _app.Scheduler.Collectors)
            {
                set.Add(c.Topic);
                foreach (var t in c.WakeTopics) set.Add(t);
            }
            return set;
        }

        public HashSet<string> ActiveTopics()
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            lock (_gate)
            {
                foreach (var c in _clients) set.UnionWith(c.Topics);
                foreach (var l in _locals) set.UnionWith(l.Topics);
            }
            return set;
        }

        private void SyncScheduler() => _app.Scheduler.SetActiveTopics(ActiveTopics());

        // ----------------------------------------------- abonnés internes (fenêtre native)
        /// <summary>Abonné dans le même processus (fenêtre native du 2e écran) : pas de réseau,
        /// mêmes règles de veille que les écrans distants.</summary>
        public sealed class LocalSubscriber
        {
            public readonly HashSet<string> Topics = new HashSet<string>(StringComparer.Ordinal);
            public Action<string, JObj> OnData;
        }

        private readonly List<LocalSubscriber> _locals = new List<LocalSubscriber>();

        public void AddLocal(LocalSubscriber s)
        {
            lock (_gate) _locals.Add(s);
            SyncScheduler();
            ClientsChanged?.Invoke(ClientCount);
        }

        public void RemoveLocal(LocalSubscriber s)
        {
            lock (_gate) _locals.Remove(s);
            SyncScheduler();
            ClientsChanged?.Invoke(ClientCount);
        }

        /// <summary>Change les topics d'un abonné interne et lui envoie les dernières valeurs connues.</summary>
        public void SetLocalTopics(LocalSubscriber s, IEnumerable<string> topics)
        {
            var known = KnownTopics();
            List<string> added;
            lock (_gate)
            {
                var wanted = new HashSet<string>(topics.Where(known.Contains), StringComparer.Ordinal);
                added = wanted.Where(t => !s.Topics.Contains(t)).ToList();
                s.Topics.Clear();
                s.Topics.UnionWith(wanted);
            }
            SyncScheduler();
            foreach (var t in added)
            {
                var d = t == "modules" ? ModulesPayload() : t == "history" ? _app.History.Snapshot() : _app.Scheduler.LastValue(t);
                if (d != null) s.OnData?.Invoke(t, d);
            }
        }

        // --------------------------------------------------------------- diffusion
        public async Task PublishAsync(string topic, JObj data)
        {
            List<LocalSubscriber> locals;
            lock (_gate) locals = _locals.Where(l => l.Topics.Contains(topic)).ToList();
            foreach (var l in locals)
            {
                try { l.OnData?.Invoke(topic, data); }
                catch (Exception ex) { Log.Debug("Abonné interne : " + ex.Message); }
            }
            List<Client> targets;
            lock (_gate) targets = _clients.Where(c => c.Topics.Contains(topic)).ToList();
            if (targets.Count == 0) return;
            // Trame construite une seule fois pour tous les clients
            string payload = Json.Serialize(new JObj { ["t"] = "data", ["topic"] = topic, ["d"] = data });
            byte[] frame = WsConnection.TextFrame(payload);
            var results = await Task.WhenAll(targets.Select(c => c.Ws.SendFrameAsync(frame))).ConfigureAwait(false);
            int ok = results.Count(r => r);
            Interlocked.Add(ref MessagesOut, ok);
            Interlocked.Add(ref BytesOut, (long)ok * frame.Length);
        }

        private Task<bool> Send(Client c, JObj obj) => c.Ws.SendTextAsync(Json.Serialize(obj));

        public JObj ModulesPayload() => new JObj { ["modules"] = _app.Scheduler.ModulesInfo() };

        public Task BroadcastModules() => PublishAsync("modules", ModulesPayload());

        // ------------------------------------------------------------------ handler
        public HttpResponse Handle(HttpRequest req)
        {
            if (!_app.IsAuthenticated(req)) throw new HttpError(401, "token requis");
            var origin = req.Header("Origin");
            if (origin != null)
            {
                int sep = origin.IndexOf("://", StringComparison.Ordinal);
                string originHost = sep >= 0 ? origin.Substring(sep + 3) : origin;
                if (!string.Equals(originHost, req.Host, StringComparison.OrdinalIgnoreCase) || !Security.IsLocalHostHeader(originHost))
                    throw new HttpError(403, "origine refusée");
            }
            string accept = WsConnection.ValidateHandshake(req);
            return WsConnection.UpgradeResponse(accept, (stream, ct) => RunClient(stream, req.Remote, ct));
        }

        private async Task RunClient(Stream stream, IPAddress ip, CancellationToken ct)
        {
            var client = new Client { Ws = new WsConnection(stream), Ip = ip };
            int count;
            lock (_gate) { _clients.Add(client); count = _clients.Count; }
            Log.Info($"Client connecté : {ip} ({count} au total)");
            ClientsChanged?.Invoke(count);
            try
            {
                await Send(client, new JObj
                {
                    ["t"] = "hello",
                    ["version"] = PulseApp.Version,
                    ["topics"] = KnownTopics().OrderBy(t => t, StringComparer.Ordinal).ToList(),
                }).ConfigureAwait(false);
                await client.Ws.RunAsync(text => OnMessage(client, text), ct).ConfigureAwait(false);
            }
            finally
            {
                lock (_gate) { _clients.Remove(client); count = _clients.Count; }
                SyncScheduler();
                Log.Info($"Client déconnecté : {ip} ({count} restant(s))");
                ClientsChanged?.Invoke(count);
            }
        }

        private async Task OnMessage(Client client, string raw)
        {
            JObj msg;
            try { msg = Json.ParseObject(raw); }
            catch (FormatException)
            {
                await Send(client, new JObj { ["t"] = "error", ["error"] = "json invalide" }).ConfigureAwait(false);
                return;
            }
            string op = msg.Str("op");
            switch (op)
            {
                case "ping":
                    await Send(client, new JObj { ["t"] = "pong", ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }).ConfigureAwait(false);
                    return;
                case "sub":
                case "unsub":
                {
                    if (!(msg.Get("topics") is List<object> requested))
                    {
                        await Send(client, new JObj { ["t"] = "error", ["error"] = "topics doit être une liste" }).ConfigureAwait(false);
                        return;
                    }
                    var known = KnownTopics();
                    var topics = requested.OfType<string>().Where(known.Contains).ToList();
                    List<string> added = new List<string>();
                    lock (_gate)
                    {
                        foreach (var t in topics)
                        {
                            if (op == "sub") { if (client.Topics.Add(t)) added.Add(t); }
                            else client.Topics.Remove(t);
                        }
                    }
                    SyncScheduler();
                    // Snapshot immédiat de la dernière valeur connue
                    foreach (var t in added)
                    {
                        var d = t == "modules" ? ModulesPayload()
                              : t == "history" ? _app.History.Snapshot()
                              : _app.Scheduler.LastValue(t);
                        if (d != null)
                            await Send(client, new JObj { ["t"] = "data", ["topic"] = t, ["d"] = d }).ConfigureAwait(false);
                    }
                    return;
                }
                default:
                    await Send(client, new JObj { ["t"] = "error", ["error"] = "op inconnue : " + op }).ConfigureAwait(false);
                    return;
            }
        }

        public void CloseAll()
        {
            List<Client> all;
            lock (_gate) all = _clients.ToList();
            foreach (var c in all) c.Ws.Abort();
        }
    }
}
