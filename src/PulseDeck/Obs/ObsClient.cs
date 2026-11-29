using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PulseDeck.Core;

namespace PulseDeck.Obs
{
    /// <summary>Client obs-websocket v5 (intégré à OBS 28+), UNIQUEMENT sur 127.0.0.1.
    /// Mot de passe facultatif (réglages OBS → Outils → Paramètres du serveur WebSocket),
    /// gardé dans la config du PC et jamais envoyé aux téléphones.</summary>
    public sealed class ObsClient
    {
        private const int EventGeneral = 1, EventScenes = 4, EventInputs = 8, EventOutputs = 64;
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

        private readonly Config _config;
        private readonly SemaphoreSlim _connectLock = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);
        private readonly ConcurrentDictionary<string, TaskCompletionSource<JObj>> _pending = new ConcurrentDictionary<string, TaskCompletionSource<JObj>>();
        private readonly object _gate = new object();
        private ClientWebSocket _ws;
        private CancellationTokenSource _cts;
        private int _disconnectGeneration;
        private long _requestId;

        // État publié
        public string Scene { get; private set; }
        public List<string> Scenes { get; private set; } = new List<string>();
        public bool Streaming { get; private set; }
        public bool Recording { get; private set; }
        public bool RecordPaused { get; private set; }
        public bool? ReplayActive { get; private set; }
        public readonly Dictionary<string, bool> InputMuted = new Dictionary<string, bool>(StringComparer.Ordinal);
        public string ObsVersion { get; private set; }
        public string LastError { get; private set; }
        public int Version;

        public ObsClient(Config config) { _config = config; }

        public bool Connected => _ws != null && _ws.State == WebSocketState.Open;
        public int Port => (int)Math.Max(1, Math.Min(65535, _config.GetInt("obs.port", 4455)));
        public bool Enabled => _config.GetBool("obs.enabled", false);

        private void Bump() => Interlocked.Increment(ref Version);

        public async Task EnsureConnectedAsync()
        {
            CancelScheduledDisconnect();
            if (Connected) return;
            if (!Enabled) throw new InvalidOperationException("OBS n'est pas configuré (éditeur → OBS)");
            await _connectLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (Connected) return;
                try { await ConnectAsync().ConfigureAwait(false); LastError = null; }
                catch (Exception ex)
                {
                    LastError = ex is WebSocketException || ex.GetBaseException() is System.Net.Sockets.SocketException
                        ? "OBS ne répond pas (OBS fermé ou serveur WebSocket désactivé)" : ex.GetBaseException().Message;
                    Disconnect();
                    Bump();
                    throw new InvalidOperationException(LastError);
                }
            }
            finally { _connectLock.Release(); }
        }

        private async Task ConnectAsync()
        {
            Disconnect();
            var ws = new ClientWebSocket();
            ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            _cts = new CancellationTokenSource();
            using (var t = new CancellationTokenSource(TimeSpan.FromSeconds(4)))
                await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{Port}"), t.Token).ConfigureAwait(false);
            _ws = ws;

            var hello = await ReceiveAsync(ws, _cts.Token).ConfigureAwait(false) ?? throw new IOException("OBS : pas de message Hello");
            if (hello.Num("op", -1) != 0) throw new IOException("OBS : protocole inattendu");
            var helloData = hello.Obj("d");
            ObsVersion = helloData?.Str("obsWebSocketVersion");
            var identify = new JObj { ["rpcVersion"] = 1L, ["eventSubscriptions"] = (long)(EventGeneral | EventScenes | EventInputs | EventOutputs) };
            if (helloData?.Obj("authentication") is JObj auth)
            {
                string password = _config.GetString("obs.password", "");
                if (string.IsNullOrEmpty(password)) throw new InvalidOperationException("OBS demande un mot de passe (éditeur → OBS)");
                identify["authentication"] = AuthString(password, auth.Str("salt"), auth.Str("challenge"));
            }
            await SendAsync(new JObj { ["op"] = 1L, ["d"] = identify }).ConfigureAwait(false);
            var identified = await ReceiveAsync(ws, _cts.Token).ConfigureAwait(false);
            if (identified == null || identified.Num("op", -1) != 2) throw new InvalidOperationException("OBS a refusé la connexion (mot de passe incorrect ?)");
            Log.Info($"OBS connecté (obs-websocket {ObsVersion})");
            _ = Task.Run(() => ReadLoop(ws, _cts.Token));
            await RefreshAsync().ConfigureAwait(false);
        }

        /// <summary>Authentification obs-websocket : base64(sha256(base64(sha256(mdp + sel)) + défi)).</summary>
        public static string AuthString(string password, string salt, string challenge)
        {
            using (var sha = SHA256.Create())
            {
                string secret = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(password + salt)));
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(secret + challenge)));
            }
        }

        /// <summary>État complet après connexion (puis tenu à jour par les événements).</summary>
        public async Task RefreshAsync()
        {
            var scenes = await RequestAsync("GetSceneList").ConfigureAwait(false);
            var list = (scenes?.Get("scenes") as List<object>)?.OfType<JObj>().OrderByDescending(s => s.Num("sceneIndex")).Select(s => s.Str("sceneName")).Where(n => n != null).ToList() ?? new List<string>();
            var stream = await RequestAsync("GetStreamStatus").ConfigureAwait(false);
            var record = await RequestAsync("GetRecordStatus").ConfigureAwait(false);
            bool? replay = null;
            try { replay = (await RequestAsync("GetReplayBufferStatus").ConfigureAwait(false))?.Bool("outputActive"); }
            catch (InvalidOperationException) { } // tampon de relecture non configuré dans OBS
            lock (_gate)
            {
                Scenes = list;
                Scene = scenes?.Str("currentProgramSceneName");
                Streaming = stream?.Bool("outputActive") ?? false;
                Recording = record?.Bool("outputActive") ?? false;
                RecordPaused = record?.Bool("outputPaused") ?? false;
                ReplayActive = replay;
            }
            Bump();
        }

        public async Task<JObj> RequestAsync(string type, JObj data = null)
        {
            if (!Connected) throw new InvalidOperationException("OBS non connecté");
            string id = Interlocked.Increment(ref _requestId).ToString();
            var tcs = new TaskCompletionSource<JObj>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = tcs;
            try
            {
                var d = new JObj { ["requestType"] = type, ["requestId"] = id };
                if (data != null) d["requestData"] = data;
                await SendAsync(new JObj { ["op"] = 6L, ["d"] = d }).ConfigureAwait(false);
                var done = await Task.WhenAny(tcs.Task, Task.Delay(RequestTimeout)).ConfigureAwait(false);
                if (done != tcs.Task) throw new InvalidOperationException("OBS ne répond pas");
                var resp = await tcs.Task.ConfigureAwait(false);
                var status = resp.Obj("requestStatus");
                if (status == null || !status.Bool("result"))
                    throw new InvalidOperationException("OBS : " + (status?.Str("comment") ?? $"échec ({status?.Num("code")})"));
                return resp.Obj("responseData") ?? new JObj();
            }
            finally { _pending.TryRemove(id, out _); }
        }

        private async Task SendAsync(JObj msg)
        {
            var ws = _ws ?? throw new InvalidOperationException("OBS non connecté");
            byte[] bytes = Encoding.UTF8.GetBytes(Json.Serialize(msg));
            await _sendLock.WaitAsync().ConfigureAwait(false);
            try { await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None).ConfigureAwait(false); }
            finally { _sendLock.Release(); }
        }

        private static async Task<JObj> ReceiveAsync(ClientWebSocket ws, CancellationToken ct)
        {
            var buf = new byte[16384];
            using (var ms = new MemoryStream())
            {
                while (true)
                {
                    var r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), ct).ConfigureAwait(false);
                    if (r.MessageType == WebSocketMessageType.Close) return null;
                    ms.Write(buf, 0, r.Count);
                    if (ms.Length > 4 * 1024 * 1024) throw new IOException("message OBS trop volumineux");
                    if (r.EndOfMessage) break;
                }
                try { return Json.ParseObject(Encoding.UTF8.GetString(ms.ToArray())); }
                catch (FormatException) { return null; }
            }
        }

        private async Task ReadLoop(ClientWebSocket ws, CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
                {
                    var msg = await ReceiveAsync(ws, ct).ConfigureAwait(false);
                    if (msg == null) break;
                    var d = msg.Obj("d");
                    switch ((int)msg.Num("op", -1))
                    {
                        case 7: // réponse
                            if (d?.Str("requestId") is string id && _pending.TryGetValue(id, out var tcs)) tcs.TrySetResult(d);
                            break;
                        case 5: // événement
                            OnEvent(d?.Str("eventType"), d?.Obj("eventData") ?? new JObj());
                            break;
                    }
                }
            }
            catch (Exception ex) when (ex is WebSocketException || ex is IOException || ex is OperationCanceledException || ex is ObjectDisposedException) { }
            if (ReferenceEquals(ws, _ws))
            {
                Log.Info("OBS déconnecté");
                Disconnect();
                Bump();
            }
        }

        private void OnEvent(string type, JObj e)
        {
            lock (_gate)
            {
                switch (type)
                {
                    case "CurrentProgramSceneChanged": Scene = e.Str("sceneName"); break;
                    case "StreamStateChanged": Streaming = e.Bool("outputActive"); break;
                    case "RecordStateChanged":
                        Recording = e.Bool("outputActive");
                        if (!Recording) RecordPaused = false;
                        if (e.Str("outputState") == "OBS_WEBSOCKET_OUTPUT_PAUSED") RecordPaused = true;
                        if (e.Str("outputState") == "OBS_WEBSOCKET_OUTPUT_RESUMED") RecordPaused = false;
                        break;
                    case "ReplayBufferStateChanged": ReplayActive = e.Bool("outputActive"); break;
                    case "InputMuteStateChanged":
                        if (e.Str("inputName") is string input && input.Length <= 200 && (InputMuted.Count < 256 || InputMuted.ContainsKey(input)))
                            InputMuted[input] = e.Bool("inputMuted");
                        break;
                    case "SceneListChanged":
                        Scenes = (e.Get("scenes") as List<object>)?.OfType<JObj>().OrderByDescending(s => s.Num("sceneIndex")).Select(s => s.Str("sceneName")).Where(n => n != null).ToList() ?? Scenes;
                        break;
                    case "SceneNameChanged":
                        string oldName = e.Str("oldSceneName"), newName = e.Str("sceneName");
                        Scenes = Scenes.Select(s => s == oldName ? newName : s).ToList();
                        if (Scene == oldName) Scene = newName;
                        break;
                    case "ExitStarted": _ = Task.Run(() => Disconnect()); break;
                    default: return;
                }
            }
            Bump();
        }

        // ------------------------------------------------------------- actions
        public async Task<JObj> CommandAsync(string kind, JObj action)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            switch (kind)
            {
                case "obs.scene":
                    string scene = action.Str("scene");
                    if (string.IsNullOrEmpty(scene)) throw new ArgumentException("scène manquante");
                    await RequestAsync("SetCurrentProgramScene", new JObj { ["sceneName"] = scene }).ConfigureAwait(false);
                    break;
                case "obs.stream_toggle": await RequestAsync("ToggleStream").ConfigureAwait(false); break;
                case "obs.record_toggle": await RequestAsync("ToggleRecord").ConfigureAwait(false); break;
                case "obs.record_pause": await RequestAsync("ToggleRecordPause").ConfigureAwait(false); break;
                case "obs.replay_toggle": await RequestAsync("ToggleReplayBuffer").ConfigureAwait(false); break;
                case "obs.replay_save": await RequestAsync("SaveReplayBuffer").ConfigureAwait(false); break;
                case "obs.mute_toggle":
                    string input = action.Str("input");
                    if (string.IsNullOrEmpty(input)) throw new ArgumentException("source audio manquante");
                    var r = await RequestAsync("ToggleInputMute", new JObj { ["inputName"] = input }).ConfigureAwait(false);
                    lock (_gate) InputMuted[input] = r.Bool("inputMuted");
                    Bump();
                    break;
                default: throw new ArgumentException("commande OBS inconnue");
            }
            return ToJson();
        }

        /// <summary>Sources audio (pour l'éditeur : boutons « couper le micro OBS »).</summary>
        public async Task<List<string>> AudioInputsAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var names = new List<string>();
            foreach (var kind in new[] { "GetSpecialInputs" })
            {
                var sp = await RequestAsync(kind).ConfigureAwait(false);
                foreach (var kv in sp) if (kv.Value is string n && n.Length > 0) names.Add(n);
            }
            var all = await RequestAsync("GetInputList").ConfigureAwait(false);
            foreach (var i in (all.Get("inputs") as List<object>)?.OfType<JObj>() ?? Enumerable.Empty<JObj>())
            {
                string k = i.Str("inputKind") ?? "";
                if (k.Contains("audio") || k.Contains("wasapi") || k.Contains("coreaudio") || k.Contains("pulse"))
                    if (i.Str("inputName") is string n && !names.Contains(n)) names.Add(n);
            }
            return names;
        }

        public JObj ToJson()
        {
            lock (_gate)
            {
                var muted = new JObj();
                foreach (var kv in InputMuted) muted[kv.Key] = kv.Value;
                return new JObj
                {
                    ["enabled"] = Enabled,
                    ["connected"] = Connected,
                    ["error"] = LastError,
                    ["scene"] = Scene,
                    ["scenes"] = Scenes.Cast<object>().ToList(),
                    ["streaming"] = Streaming,
                    ["recording"] = Recording,
                    ["record_paused"] = RecordPaused,
                    ["replay"] = ReplayActive,
                    ["inputs_muted"] = muted,
                };
            }
        }

        // ------------------------------------------------------- cycle de vie
        public void ScheduleDisconnect(TimeSpan delay)
        {
            int gen = Interlocked.Increment(ref _disconnectGeneration);
            Task.Delay(delay).ContinueWith(_ => { if (gen == Volatile.Read(ref _disconnectGeneration)) Disconnect(); });
        }

        public void CancelScheduledDisconnect() => Interlocked.Increment(ref _disconnectGeneration);

        public void Disconnect()
        {
            var ws = _ws;
            _ws = null;
            try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
            foreach (var p in _pending.Values) p.TrySetException(new InvalidOperationException("OBS déconnecté"));
            _pending.Clear();
            if (ws != null)
            {
                try { ws.Abort(); } catch (Exception) { }
                ws.Dispose();
            }
        }
    }
}
