using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PulseDeck.Net
{
    /// <summary>WebSocket serveur RFC 6455 minimal (texte uniquement, messages ≤ 16 Ko).</summary>
    public sealed class WsConnection
    {
        public const int MaxMessageBytes = 16 * 1024;
        private const string Guid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
        private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan DeadAfter = TimeSpan.FromSeconds(50);

        private readonly Stream _stream;
        private readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);
        private volatile bool _closed;
        private long _lastSeenTicks = DateTime.UtcNow.Ticks;

        public bool IsOpen => !_closed;

        public WsConnection(Stream stream) { _stream = stream; }

        public static string AcceptKey(string clientKey)
        {
            using (var sha1 = SHA1.Create())
                return Convert.ToBase64String(sha1.ComputeHash(Encoding.ASCII.GetBytes(clientKey.Trim() + Guid)));
        }

        /// <summary>Vérifie la requête d'upgrade ; renvoie la clé Sec-WebSocket-Accept.</summary>
        public static string ValidateHandshake(HttpRequest req)
        {
            if (req.Method != "GET") throw new HttpError(405, "GET attendu");
            if (!string.Equals(req.Header("Upgrade"), "websocket", StringComparison.OrdinalIgnoreCase)) throw new HttpError(426, "upgrade websocket requis");
            if ((req.Header("Connection") ?? "").IndexOf("upgrade", StringComparison.OrdinalIgnoreCase) < 0) throw new HttpError(400, "Connection: Upgrade requis");
            if (req.Header("Sec-WebSocket-Version") != "13") throw new HttpError(426, "version 13 requise");
            var key = req.Header("Sec-WebSocket-Key");
            if (string.IsNullOrEmpty(key)) throw new HttpError(400, "Sec-WebSocket-Key manquant");
            return AcceptKey(key);
        }

        public static HttpResponse UpgradeResponse(string acceptKey, Func<Stream, CancellationToken, Task> run)
        {
            var r = new HttpResponse { Status = 101, Upgrade = run };
            r.Headers["Upgrade"] = "websocket";
            r.Headers["Connection"] = "Upgrade";
            r.Headers["Sec-WebSocket-Accept"] = acceptKey;
            return r;
        }

        // ------------------------------------------------------------- émission
        /// <summary>Construit une trame texte (réutilisable pour tous les clients d'un broadcast).</summary>
        public static byte[] BuildFrame(byte opcode, byte[] payload)
        {
            int len = payload.Length;
            int headerLen = len < 126 ? 2 : len <= ushort.MaxValue ? 4 : 10;
            var frame = new byte[headerLen + len];
            frame[0] = (byte)(0x80 | opcode); // FIN
            if (len < 126) frame[1] = (byte)len;
            else if (len <= ushort.MaxValue)
            {
                frame[1] = 126;
                frame[2] = (byte)(len >> 8);
                frame[3] = (byte)len;
            }
            else
            {
                frame[1] = 127;
                ulong l = (ulong)len;
                for (int i = 0; i < 8; i++) frame[2 + i] = (byte)(l >> (56 - 8 * i));
            }
            Buffer.BlockCopy(payload, 0, frame, headerLen, len);
            return frame;
        }

        public static byte[] TextFrame(string text) => BuildFrame(0x1, Encoding.UTF8.GetBytes(text));

        public Task<bool> SendTextAsync(string text) => SendFrameAsync(TextFrame(text));

        public async Task<bool> SendFrameAsync(byte[] frame)
        {
            if (_closed) return false;
            if (!await _sendLock.WaitAsync(SendTimeout).ConfigureAwait(false)) { Abort(); return false; }
            try
            {
                var write = _stream.WriteAsync(frame, 0, frame.Length);
                var done = await Task.WhenAny(write, Task.Delay(SendTimeout)).ConfigureAwait(false);
                if (done != write) { Abort(); return false; } // client trop lent : on coupe
                await write.ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException)
            {
                Abort();
                return false;
            }
            finally { _sendLock.Release(); }
        }

        public void Abort()
        {
            _closed = true;
            try { _stream.Dispose(); } catch (IOException) { }
        }

        public async Task CloseAsync()
        {
            if (_closed) return;
            await SendFrameAsync(BuildFrame(0x8, new byte[] { 0x03, 0xE8 })).ConfigureAwait(false); // 1000
            Abort();
        }

        // ------------------------------------------------------------ réception
        /// <summary>Boucle de lecture ; appelle onText pour chaque message texte complet.</summary>
        public async Task RunAsync(Func<string, Task> onText, CancellationToken ct)
        {
            using (var pinger = new Timer(_ => Heartbeat(), null, PingInterval, PingInterval))
            using (ct.Register(Abort))
            {
                var msg = new MemoryStream();
                byte msgOpcode = 0;
                var header = new byte[2];
                try
                {
                    while (!_closed)
                    {
                        if (!await ReadExact(header, 2).ConfigureAwait(false)) return;
                        Interlocked.Exchange(ref _lastSeenTicks, DateTime.UtcNow.Ticks);
                        bool fin = (header[0] & 0x80) != 0;
                        byte opcode = (byte)(header[0] & 0x0F);
                        bool masked = (header[1] & 0x80) != 0;
                        long len = header[1] & 0x7F;
                        if ((header[0] & 0x70) != 0 || !masked) { await CloseAsync().ConfigureAwait(false); return; } // RSV interdit, client doit masquer
                        if (opcode >= 0x8 && (!fin || len > 125)) { await CloseAsync().ConfigureAwait(false); return; } // trame de contrôle : non fragmentée, ≤ 125 octets
                        if (len == 126)
                        {
                            var ext = new byte[2];
                            if (!await ReadExact(ext, 2).ConfigureAwait(false)) return;
                            len = (ext[0] << 8) | ext[1];
                        }
                        else if (len == 127)
                        {
                            var ext = new byte[8];
                            if (!await ReadExact(ext, 8).ConfigureAwait(false)) return;
                            len = 0;
                            for (int i = 0; i < 8; i++) len = (len << 8) | ext[i];
                        }
                        if (len < 0 || len > MaxMessageBytes || msg.Length + len > MaxMessageBytes)
                        {
                            await CloseAsync().ConfigureAwait(false);
                            return;
                        }
                        var mask = new byte[4];
                        if (!await ReadExact(mask, 4).ConfigureAwait(false)) return;
                        var payload = new byte[len];
                        if (len > 0 && !await ReadExact(payload, (int)len).ConfigureAwait(false)) return;
                        for (int i = 0; i < payload.Length; i++) payload[i] ^= mask[i & 3];

                        switch (opcode)
                        {
                            case 0x8: // close
                                await CloseAsync().ConfigureAwait(false);
                                return;
                            case 0x9: // ping
                                await SendFrameAsync(BuildFrame(0xA, payload)).ConfigureAwait(false);
                                continue;
                            case 0xA: // pong
                                continue;
                            case 0x1:
                            case 0x2:
                                msgOpcode = opcode;
                                msg.SetLength(0);
                                break;
                            case 0x0:
                                if (msgOpcode == 0) { await CloseAsync().ConfigureAwait(false); return; }
                                break;
                            default:
                                await CloseAsync().ConfigureAwait(false);
                                return;
                        }
                        msg.Write(payload, 0, payload.Length);
                        if (!fin) continue;
                        if (msgOpcode == 0x1)
                        {
                            string text;
                            try { text = new UTF8Encoding(false, true).GetString(msg.GetBuffer(), 0, (int)msg.Length); }
                            catch (DecoderFallbackException) { await CloseAsync().ConfigureAwait(false); return; }
                            await onText(text).ConfigureAwait(false);
                        }
                        msgOpcode = 0;
                        msg.SetLength(0);
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException) { }
                finally { Abort(); }
            }
        }

        private void Heartbeat()
        {
            if (_closed) return;
            var last = new DateTime(Interlocked.Read(ref _lastSeenTicks), DateTimeKind.Utc);
            if (DateTime.UtcNow - last > DeadAfter) { Abort(); return; }
            _ = SendFrameAsync(BuildFrame(0x9, new byte[0]));
        }

        private async Task<bool> ReadExact(byte[] buf, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = await _stream.ReadAsync(buf, read, count - read).ConfigureAwait(false);
                if (n <= 0) return false;
                read += n;
            }
            return true;
        }
    }
}
