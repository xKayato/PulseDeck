using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PulseDeck.Core;

namespace PulseDeck.Discord
{
    /// <summary>Client de l'API locale de Discord (RPC via canal nommé \\.\pipe\discord-ipc-N).
    /// Nécessite une « application » Discord créée par l'utilisateur (client ID + secret) et son
    /// autorisation unique dans Discord. Rien n'est injecté dans Discord.</summary>
    public sealed class DiscordRpc : IDisposable
    {
        public static readonly string[] Scopes = { "rpc", "rpc.voice.read", "rpc.voice.write" };
        public const string RedirectUri = "http://localhost";

        private readonly Config _config;
        private readonly object _gate = new object();
        private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);
        private readonly Dictionary<string, TaskCompletionSource<JObj>> _pending = new Dictionary<string, TaskCompletionSource<JObj>>();
        private NamedPipeClientStream _pipe;
        private Thread _reader;
        private volatile bool _authenticated;
        private string _subscribedChannel;

        // ----------------------------------------------------------- état publié
        public sealed class Member
        {
            public string Id, Name;
            public bool Speaking, Muted, Deafened;
        }

        public string UserId { get; private set; }
        public string UserName { get; private set; }
        public string ChannelId { get; private set; }
        public string ChannelName { get; private set; }
        public string GuildName { get; private set; }
        public bool SelfMute { get; private set; }
        public bool SelfDeaf { get; private set; }
        public readonly Dictionary<string, Member> Members = new Dictionary<string, Member>();
        public string LastError { get; private set; }
        public bool Connected => _pipe != null && _pipe.IsConnected && _authenticated;
        public int Version; // incrémenté à chaque changement d'état
        public event Action Changed;

        public DiscordRpc(Config config) { _config = config; }

        public string ClientId => _config.GetString("discord.client_id", "");
        public bool Configured => !string.IsNullOrEmpty(ClientId) && !string.IsNullOrEmpty(_config.GetString("discord.client_secret", ""));
        public bool Authorized => !string.IsNullOrEmpty(_config.GetString("discord.refresh_token", ""));

        // ---------------------------------------------------------- connexion
        private readonly SemaphoreSlim _connectLock = new SemaphoreSlim(1, 1);
        private int _disconnectGeneration;

        /// <summary>Connexion + authentification avec le jeton enregistré (sans fenêtre Discord).
        /// Une seule tentative à la fois ; une tentative ratée referme proprement le canal.</summary>
        public async Task EnsureConnectedAsync()
        {
            CancelScheduledDisconnect();
            if (Connected) return;
            if (!Configured) throw new InvalidOperationException("Discord non configuré (éditeur → Discord)");
            if (!Authorized) throw new InvalidOperationException("Discord non autorisé (éditeur → Discord → Connecter)");
            await _connectLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (Connected) return;
                try
                {
                    await ConnectPipeAsync().ConfigureAwait(false);
                    await AuthenticateAsync(await ValidTokenAsync().ConfigureAwait(false)).ConfigureAwait(false);
                    await AfterAuthAsync().ConfigureAwait(false);
                    LastError = null;
                }
                catch (Exception ex)
                {
                    LastError = ex.GetBaseException().Message;
                    Log.Info("Discord : " + LastError);
                    Disconnect(); // pas de connexion à moitié ouverte qui occuperait un canal de Discord
                    throw;
                }
            }
            finally { _connectLock.Release(); }
        }

        /// <summary>Déconnexion différée : un changement de profil (désabonnement puis réabonnement
        /// immédiat) ne provoque plus de reconnexion à Discord.</summary>
        public void ScheduleDisconnect(TimeSpan delay)
        {
            int gen = Interlocked.Increment(ref _disconnectGeneration);
            Task.Delay(delay).ContinueWith(_ =>
            {
                if (gen == Volatile.Read(ref _disconnectGeneration)) Disconnect();
            });
        }

        public void CancelScheduledDisconnect() => Interlocked.Increment(ref _disconnectGeneration);

        /// <summary>Première autorisation : Discord affiche une fenêtre « Autoriser PulseDeck ».</summary>
        public async Task AuthorizeInteractiveAsync()
        {
            if (!Configured) throw new InvalidOperationException("renseignez d'abord le client ID et le secret");
            CancelScheduledDisconnect();
            Disconnect();
            await ConnectPipeAsync().ConfigureAwait(false);
            var res = await CommandAsync("AUTHORIZE", new JObj
            {
                ["client_id"] = ClientId,
                ["scopes"] = Scopes.Cast<object>().ToList(),
            }, TimeSpan.FromMinutes(2)).ConfigureAwait(false);
            string code = res.Obj("data")?.Str("code") ?? throw new InvalidOperationException("autorisation refusée dans Discord");
            var token = await ExchangeAsync(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = RedirectUri,
            }).ConfigureAwait(false);
            await AuthenticateAsync(token).ConfigureAwait(false);
            await AfterAuthAsync().ConfigureAwait(false);
        }

        public void Forget()
        {
            Disconnect();
            foreach (var k in new[] { "access_token", "refresh_token", "expires_at" }) _config.Set("discord." + k, "", persist: false);
            _config.Save();
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);

        /// <summary>Le processus serveur du tube est-il Discord (stable, PTB, Canary, Development) ?</summary>
        private static bool IsDiscordServer(NamedPipeClientStream pipe)
        {
            try
            {
                if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid) || pid == 0) return false;
                using (var p = System.Diagnostics.Process.GetProcessById((int)pid))
                    return p.ProcessName.StartsWith("Discord", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException) { return false; }
        }

        private async Task ConnectPipeAsync()
        {
            if (_pipe != null) Disconnect();
            Exception last = null;
            for (int i = 0; i < 10; i++)
            {
                // Identification seulement : le serveur du tube ne peut pas agir avec l'identité Windows de l'utilisateur
                var pipe = new NamedPipeClientStream(".", "discord-ipc-" + i, PipeDirection.InOut, PipeOptions.Asynchronous,
                    System.Security.Principal.TokenImpersonationLevel.Identification);
                try
                {
                    pipe.Connect(300);
                    // Le tube doit appartenir à Discord (un autre programme pourrait créer ce nom quand Discord est fermé)
                    if (!IsDiscordServer(pipe))
                    {
                        pipe.Dispose();
                        last = new InvalidOperationException("le canal discord-ipc-" + i + " n'appartient pas à Discord");
                        Log.Warn("Discord : " + last.Message + " — ignoré");
                        continue;
                    }
                    lock (_gate) { _pipe = pipe; _authenticated = false; }
                    break;
                }
                catch (Exception ex) when (ex is TimeoutException || ex is IOException || ex is UnauthorizedAccessException)
                {
                    pipe.Dispose();
                    last = ex;
                }
            }
            if (_pipe == null || !_pipe.IsConnected) throw new InvalidOperationException("Discord n'est pas lancé");

            var ready = new TaskCompletionSource<JObj>();
            lock (_gate) _pending["__ready"] = ready;
            _reader = new Thread(ReadLoop) { IsBackground = true, Name = "discord-ipc" };
            _reader.Start(_pipe);
            await WriteAsync(0, new JObj { ["v"] = 1L, ["client_id"] = ClientId }).ConfigureAwait(false);
            var r = await WithTimeout(ready.Task, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            var user = r.Obj("data")?.Obj("user");
            UserId = user?.Str("id");
            UserName = user?.Str("global_name") ?? user?.Str("username");
        }

        public void Disconnect()
        {
            NamedPipeClientStream pipe;
            lock (_gate)
            {
                pipe = _pipe;
                _pipe = null;
                _authenticated = false;
                _subscribedChannel = null;
                foreach (var p in _pending.Values) p.TrySetException(new IOException("connexion Discord fermée"));
                _pending.Clear();
            }
            try { pipe?.Dispose(); } catch (IOException) { }
            ClearChannel();
        }

        public void Dispose() => Disconnect();

        // -------------------------------------------------------------- OAuth
        private async Task<string> ValidTokenAsync()
        {
            string access = _config.GetString("discord.access_token", "");
            double expires = Json.ToDouble(_config.Get("discord.expires_at"), 0);
            if (!string.IsNullOrEmpty(access) && expires > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 60) return access;
            return await ExchangeAsync(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = _config.GetString("discord.refresh_token", ""),
            }).ConfigureAwait(false);
        }

        /// <summary>Seule connexion Internet de PulseDeck : échange du code/jeton OAuth avec discord.com,
        /// uniquement si l'utilisateur a configuré le module Discord.</summary>
        private async Task<string> ExchangeAsync(Dictionary<string, string> form)
        {
            form["client_id"] = ClientId;
            form["client_secret"] = _config.GetString("discord.client_secret", "");
            string body = string.Join("&", form.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create("https://discord.com/api/oauth2/token");
            req.Method = "POST";
            req.ContentType = "application/x-www-form-urlencoded";
            req.UserAgent = "PulseDeck (local RPC client)";
            req.Timeout = 15000;
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            using (var s = await req.GetRequestStreamAsync().ConfigureAwait(false)) await s.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            string text;
            try
            {
                using (var resp = (HttpWebResponse)await req.GetResponseAsync().ConfigureAwait(false))
                using (var r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) text = await r.ReadToEndAsync().ConfigureAwait(false);
            }
            catch (WebException ex) when (ex.Response != null)
            {
                using (var r = new StreamReader(ex.Response.GetResponseStream(), Encoding.UTF8)) text = r.ReadToEnd();
                throw new InvalidOperationException("Discord a refusé le jeton : " + Truncate(text, 160));
            }
            var o = Json.ParseObject(text);
            string access = o.Str("access_token") ?? throw new InvalidOperationException("réponse OAuth inattendue");
            _config.Set("discord.access_token", access, persist: false);
            if (o.Str("refresh_token") != null) _config.Set("discord.refresh_token", o.Str("refresh_token"), persist: false);
            _config.Set("discord.expires_at", (long)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + o.Num("expires_in", 3600)), persist: false);
            _config.Save();
            return access;
        }

        private async Task AuthenticateAsync(string accessToken)
        {
            var res = await CommandAsync("AUTHENTICATE", new JObj { ["access_token"] = accessToken }, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            var user = res.Obj("data")?.Obj("user");
            if (user != null)
            {
                UserId = user.Str("id");
                UserName = user.Str("global_name") ?? user.Str("username");
            }
            _authenticated = true;
            LastError = null;
        }

        private async Task AfterAuthAsync()
        {
            await CommandAsync("SUBSCRIBE", new JObj(), TimeSpan.FromSeconds(5), "VOICE_SETTINGS_UPDATE").ConfigureAwait(false);
            await CommandAsync("SUBSCRIBE", new JObj(), TimeSpan.FromSeconds(5), "VOICE_CHANNEL_SELECT").ConfigureAwait(false);
            var vs = await CommandAsync("GET_VOICE_SETTINGS", new JObj(), TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            ApplyVoiceSettings(vs.Obj("data"));
            await RefreshChannelAsync().ConfigureAwait(false);
        }

        // ------------------------------------------------------------ salon vocal
        private async Task RefreshChannelAsync()
        {
            var res = await CommandAsync("GET_SELECTED_VOICE_CHANNEL", new JObj(), TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            var ch = res.Obj("data");
            string newId = ch?.Str("id");
            if (_subscribedChannel != null && _subscribedChannel != newId)
            {
                foreach (var evt in new[] { "VOICE_STATE_CREATE", "VOICE_STATE_UPDATE", "VOICE_STATE_DELETE", "SPEAKING_START", "SPEAKING_STOP" })
                    _ = CommandAsync("UNSUBSCRIBE", new JObj { ["channel_id"] = _subscribedChannel }, TimeSpan.FromSeconds(5), evt);
                _subscribedChannel = null;
            }
            lock (_gate)
            {
                Members.Clear();
                ChannelId = newId;
                ChannelName = ch?.Str("name");
                GuildName = null;
                if (ch?.Get("voice_states") is List<object> states)
                    foreach (var s in states.OfType<JObj>()) ApplyVoiceState(s);
            }
            if (newId != null && _subscribedChannel != newId)
            {
                foreach (var evt in new[] { "VOICE_STATE_CREATE", "VOICE_STATE_UPDATE", "VOICE_STATE_DELETE", "SPEAKING_START", "SPEAKING_STOP" })
                    await CommandAsync("SUBSCRIBE", new JObj { ["channel_id"] = newId }, TimeSpan.FromSeconds(5), evt).ConfigureAwait(false);
                _subscribedChannel = newId;
            }
            Bump();
        }

        private void ClearChannel()
        {
            lock (_gate)
            {
                Members.Clear();
                ChannelId = ChannelName = GuildName = null;
            }
            Bump();
        }

        private void ApplyVoiceState(JObj s)
        {
            if (s == null) return;
            var user = s.Obj("user");
            string id = user?.Str("id");
            if (id == null) return;
            var vs = s.Obj("voice_state") ?? new JObj();
            if (!Members.TryGetValue(id, out var m)) Members[id] = m = new Member { Id = id };
            m.Name = s.Str("nick") ?? user.Str("global_name") ?? user.Str("username") ?? "?";
            m.Muted = vs.Bool("mute") || vs.Bool("self_mute") || s.Bool("mute");
            m.Deafened = vs.Bool("deaf") || vs.Bool("self_deaf");
        }

        private void ApplyVoiceSettings(JObj d)
        {
            if (d == null) return;
            if (d.Get("mute") is bool mute) SelfMute = mute;
            if (d.Get("deaf") is bool deaf) SelfDeaf = deaf;
            Bump();
        }

        // ------------------------------------------------------------- commandes
        public async Task SetVoiceAsync(bool? mute, bool? deaf)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var args = new JObj();
            if (mute.HasValue) args["mute"] = mute.Value;
            if (deaf.HasValue) args["deaf"] = deaf.Value;
            var res = await CommandAsync("SET_VOICE_SETTINGS", args, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            ApplyVoiceSettings(res.Obj("data"));
        }

        private async Task<JObj> CommandAsync(string cmd, JObj args, TimeSpan timeout, string evt = null)
        {
            string nonce = Guid.NewGuid().ToString("N");
            var tcs = new TaskCompletionSource<JObj>();
            lock (_gate) _pending[nonce] = tcs;
            var frame = new JObj { ["cmd"] = cmd, ["args"] = args, ["nonce"] = nonce };
            if (evt != null) frame["evt"] = evt;
            await WriteAsync(1, frame).ConfigureAwait(false);
            try { return await WithTimeout(tcs.Task, timeout).ConfigureAwait(false); }
            finally { lock (_gate) _pending.Remove(nonce); }
        }

        private static async Task<T> WithTimeout<T>(Task<T> task, TimeSpan timeout)
        {
            if (await Task.WhenAny(task, Task.Delay(timeout)).ConfigureAwait(false) != task)
                throw new TimeoutException("Discord ne répond pas");
            return await task.ConfigureAwait(false);
        }

        private async Task WriteAsync(int op, JObj payload)
        {
            var pipe = _pipe ?? throw new IOException("Discord déconnecté");
            byte[] json = Encoding.UTF8.GetBytes(Json.Serialize(payload));
            var buf = new byte[8 + json.Length];
            BitConverter.GetBytes(op).CopyTo(buf, 0);
            BitConverter.GetBytes(json.Length).CopyTo(buf, 4);
            Buffer.BlockCopy(json, 0, buf, 8, json.Length);
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await pipe.WriteAsync(buf, 0, buf.Length).ConfigureAwait(false);
                await pipe.FlushAsync().ConfigureAwait(false);
            }
            finally { _writeLock.Release(); }
        }

        // ---------------------------------------------------------------- lecture
        private void ReadLoop(object state)
        {
            var pipe = (NamedPipeClientStream)state;
            var header = new byte[8];
            try
            {
                while (pipe.IsConnected)
                {
                    if (!ReadExact(pipe, header, 8)) break;
                    int op = BitConverter.ToInt32(header, 0);
                    int len = BitConverter.ToInt32(header, 4);
                    if (len < 0 || len > 4 * 1024 * 1024) break; // trame anormale : on coupe
                    var body = new byte[len];
                    if (!ReadExact(pipe, body, len)) break;
                    if (op == 2) { LastError = "Discord a fermé la connexion : " + Truncate(Encoding.UTF8.GetString(body), 120); break; }
                    if (op != 1 && op != 3) continue;
                    JObj msg;
                    try { msg = Json.ParseObject(Encoding.UTF8.GetString(body)); }
                    catch (FormatException) { continue; }
                    if (op == 3) { _ = WriteAsync(4, msg); continue; }
                    // Données inattendues : jamais d'exception qui arrête PulseDeck
                    try { Handle(msg); }
                    catch (Exception ex) when (ex is NullReferenceException || ex is InvalidCastException || ex is ArgumentException || ex is KeyNotFoundException || ex is FormatException)
                    { Log.Debug("Discord : message ignoré (" + ex.GetType().Name + ")"); }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException) { }
            finally
            {
                if (ReferenceEquals(_pipe, pipe)) Disconnect();
            }
        }

        private static bool ReadExact(Stream s, byte[] buf, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = s.Read(buf, read, count - read);
                if (n <= 0) return false;
                read += n;
            }
            return true;
        }

        private void Handle(JObj msg)
        {
            string cmd = msg.Str("cmd"), evt = msg.Str("evt"), nonce = msg.Str("nonce");
            if (cmd == "DISPATCH" && evt == "READY")
            {
                TaskCompletionSource<JObj> ready;
                lock (_gate) _pending.TryGetValue("__ready", out ready);
                ready?.TrySetResult(msg);
                return;
            }
            if (nonce != null)
            {
                TaskCompletionSource<JObj> tcs;
                lock (_gate) _pending.TryGetValue(nonce, out tcs);
                if (tcs != null)
                {
                    if (evt == "ERROR") tcs.TrySetException(new InvalidOperationException("Discord : " + (msg.Obj("data")?.Str("message") ?? "erreur")));
                    else tcs.TrySetResult(msg);
                    return;
                }
            }
            if (cmd != "DISPATCH") return;
            var data = msg.Obj("data");
            switch (evt)
            {
                case "VOICE_SETTINGS_UPDATE": ApplyVoiceSettings(data); break;
                case "VOICE_CHANNEL_SELECT": _ = RefreshChannelAsync().ContinueWith(t => { if (t.Exception != null) LastError = t.Exception.GetBaseException().Message; }); break;
                case "VOICE_STATE_CREATE":
                case "VOICE_STATE_UPDATE":
                    lock (_gate) ApplyVoiceState(data);
                    Bump();
                    break;
                case "VOICE_STATE_DELETE":
                    lock (_gate) { var id = data?.Obj("user")?.Str("id"); if (id != null) Members.Remove(id); }
                    Bump();
                    break;
                case "SPEAKING_START":
                case "SPEAKING_STOP":
                    lock (_gate)
                    {
                        var id = data?.Str("user_id");
                        if (id != null && Members.TryGetValue(id, out var m)) m.Speaking = evt == "SPEAKING_START";
                    }
                    Bump();
                    break;
            }
        }

        private void Bump()
        {
            Interlocked.Increment(ref Version);
            Changed?.Invoke();
        }

        public JObj ToJson()
        {
            lock (_gate)
            {
                return new JObj
                {
                    ["configured"] = Configured,
                    ["authorized"] = Authorized,
                    ["connected"] = Connected,
                    ["user"] = UserName,
                    ["self_mute"] = SelfMute,
                    ["self_deaf"] = SelfDeaf,
                    ["channel"] = ChannelId == null ? null : new JObj { ["id"] = ChannelId, ["name"] = ChannelName },
                    ["members"] = Members.Values
                        .OrderByDescending(m => m.Id == UserId)
                        .ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
                        .Take(25)
                        .Select(m => (object)new JObj
                        {
                            ["name"] = m.Name,
                            ["me"] = m.Id == UserId,
                            ["speaking"] = m.Speaking,
                            ["muted"] = m.Muted,
                            ["deafened"] = m.Deafened,
                        }).ToList(),
                    ["error"] = LastError,
                };
            }
        }

        private static string Truncate(string s, int max) => s == null ? "" : s.Length <= max ? s : s.Substring(0, max) + "…";
    }
}
