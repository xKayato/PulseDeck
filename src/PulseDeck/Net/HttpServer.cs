using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PulseDeck.Core;

namespace PulseDeck.Net
{
    /// <summary>Serveur HTTP/1.1 minimal sur TcpListener.
    /// Pas de http.sys : aucune réservation d'URL admin n'est nécessaire, et Windows propose
    /// lui-même d'autoriser l'exe sur les réseaux privés au premier lancement.</summary>
    public sealed class HttpServer
    {
        public const int MaxHeaderBytes = 16 * 1024;
        public const int MaxBodyBytes = 2 * 1024 * 1024;
        public const int MaxConnections = 64;
        /// <summary>Par appareil : un seul appareil du réseau ne peut pas occuper toutes les connexions.</summary>
        public const int MaxConnectionsPerIp = 16;
        private readonly Dictionary<IPAddress, int> _perIp = new Dictionary<IPAddress, int>();
        public const int MaxRequestsPerConnection = 200;
        private static readonly TimeSpan FirstRequestTimeout = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);

        private readonly Func<HttpRequest, Task<HttpResponse>> _handler;
        private readonly Action<HttpResponse> _decorate;
        private readonly List<TcpListener> _listeners = new List<TcpListener>();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private int _connections;

        /// <summary>Certificat local : si défini, le même port accepte aussi HTTPS (détection du 1er octet).</summary>
        public X509Certificate2 Certificate;

        public int ActiveConnections => _connections;
        public long RequestsServed;

        public HttpServer(Func<HttpRequest, Task<HttpResponse>> handler, Action<HttpResponse> decorate = null)
        {
            _handler = handler;
            _decorate = decorate;
        }

        public List<string> Start(IEnumerable<string> hosts, int port)
        {
            var bound = new List<string>();
            foreach (var host in hosts)
            {
                try
                {
                    var listener = new TcpListener(IPAddress.Parse(host), port);
                    listener.Server.ExclusiveAddressUse = true;
                    listener.Start(64);
                    _listeners.Add(listener);
                    bound.Add(host);
                    _ = Task.Run(() => AcceptLoop(listener));
                }
                catch (Exception ex) when (ex is SocketException || ex is FormatException)
                {
                    Log.Warn($"Impossible d'écouter sur {host}:{port} ({ex.Message})");
                }
            }
            return bound;
        }

        public void Stop()
        {
            _cts.Cancel();
            foreach (var l in _listeners)
            {
                try { l.Stop(); } catch (SocketException) { }
            }
            _listeners.Clear();
        }

        private async Task AcceptLoop(TcpListener listener)
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { if (_cts.IsCancellationRequested) return; continue; }
                catch (InvalidOperationException) { return; }

                var remote = Security.Normalize((client.Client.RemoteEndPoint as IPEndPoint)?.Address);
                // Filtrage IP AVANT de lire le moindre octet
                if (!Security.IsPrivate(remote))
                {
                    Log.Warn($"Connexion refusée (IP non privée) : {remote}");
                    client.Close();
                    continue;
                }
                bool loopback = IPAddress.IsLoopback(remote);
                lock (_perIp)
                {
                    _perIp.TryGetValue(remote, out int n);
                    if (n >= (loopback ? MaxConnections / 2 : MaxConnectionsPerIp)) { client.Close(); continue; }
                    _perIp[remote] = n + 1;
                }
                if (Interlocked.Increment(ref _connections) > MaxConnections)
                {
                    Interlocked.Decrement(ref _connections);
                    ReleaseIp(remote);
                    client.Close();
                    continue;
                }
                _ = Task.Run(async () =>
                {
                    try { await HandleConnection(client, remote).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is SocketException || ex is OperationCanceledException
                        || ex is System.Security.Authentication.AuthenticationException) { } // certificat refusé par le navigateur : normal
                    catch (Exception ex) { Log.Error("Erreur connexion HTTP", ex); }
                    finally
                    {
                        Interlocked.Decrement(ref _connections);
                        ReleaseIp(remote);
                        client.Close();
                    }
                });
            }
        }

        private void ReleaseIp(IPAddress ip)
        {
            lock (_perIp)
            {
                if (!_perIp.TryGetValue(ip, out int n)) return;
                if (n <= 1) _perIp.Remove(ip); else _perIp[ip] = n - 1;
            }
        }

        private async Task HandleConnection(TcpClient client, IPAddress remote)
        {
            client.NoDelay = true;
            var net = client.GetStream();
            Stream stream;
            bool https = false;
            // Détection HTTP / TLS : un ClientHello TLS commence toujours par 0x16.
            var first = new byte[1];
            using (var timeout = new CancellationTokenSource(FirstRequestTimeout))
            using (timeout.Token.Register(() => client.Close()))
            {
                if (await net.ReadAsync(first, 0, 1).ConfigureAwait(false) != 1) return;
                if (first[0] == 0x16 && Certificate != null)
                {
                    var ssl = new SslStream(new ReplayStream(net, first[0]), false);
                    await ssl.AuthenticateAsServerAsync(Certificate, false, SslProtocols.Tls12, false).ConfigureAwait(false);
                    stream = ssl;
                    https = true;
                }
                else stream = new ReplayStream(net, first[0]);
            }
            var reader = new ConnReader(stream);
            for (int n = 0; n < MaxRequestsPerConnection; n++)
            {
                HttpRequest req;
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
                {
                    timeout.CancelAfter(n == 0 ? FirstRequestTimeout : IdleTimeout);
                    // NetworkStream (.NET Framework) ignore les jetons : on ferme le socket à l'expiration.
                    using (timeout.Token.Register(() => client.Close()))
                    {
                        try { req = await ReadRequest(reader, remote).ConfigureAwait(false); if (req != null) req.Https = https; }
                        catch (HttpError err)
                        {
                            await Write(stream, HttpResponse.Text(err.Status, err.Message), false).ConfigureAwait(false);
                            return;
                        }
                    }
                }
                if (req == null) return; // connexion fermée proprement

                HttpResponse resp;
                try { resp = await _handler(req).ConfigureAwait(false); }
                catch (HttpError err) { resp = HttpResponse.Text(err.Status, err.Message); }
                catch (Exception ex)
                {
                    Log.Error($"Erreur handler {req.Method} {req.Path}", ex);
                    resp = HttpResponse.Text(500, "erreur interne");
                }
                Interlocked.Increment(ref RequestsServed);

                if (resp.Upgrade != null)
                {
                    await Write(stream, resp, true, upgrade: true).ConfigureAwait(false);
                    await resp.Upgrade(stream, _cts.Token).ConfigureAwait(false);
                    return;
                }
                bool keepAlive = req.KeepAlive && n < MaxRequestsPerConnection - 1;
                await Write(stream, resp, keepAlive).ConfigureAwait(false);
                if (!keepAlive) return;
            }
        }

        // ---------------------------------------------------------------- lecture
        private static async Task<HttpRequest> ReadRequest(ConnReader reader, IPAddress remote)
        {
            string head = await reader.ReadHeaderBlock(MaxHeaderBytes).ConfigureAwait(false);
            if (head == null) return null;
            var lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
            var first = lines[0].Split(' ');
            if (first.Length != 3 || !first[2].StartsWith("HTTP/1.")) throw new HttpError(400, "ligne de requête invalide");

            var req = new HttpRequest { Method = first[0].ToUpperInvariant(), Target = first[1], Version = first[2], Remote = remote };
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].Length == 0) continue;
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) throw new HttpError(400, "en-tête invalide");
                string name = lines[i].Substring(0, colon).Trim();
                string value = lines[i].Substring(colon + 1).Trim();
                if ((name.Equals("Host", StringComparison.OrdinalIgnoreCase) || name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
                     || name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)) && req.Headers.ContainsKey(name))
                    throw new HttpError(400, name + " dupliqué");
                req.Headers[name] = value;
            }

            if (!req.Target.StartsWith("/")) throw new HttpError(400, "cible invalide");
            int q = req.Target.IndexOf('?');
            string rawPath = q >= 0 ? req.Target.Substring(0, q) : req.Target;
            try { req.Path = Uri.UnescapeDataString(rawPath); }
            catch (UriFormatException) { throw new HttpError(400, "chemin invalide"); }
            if (q >= 0) ParseQuery(req.Target.Substring(q + 1), req.Query);

            if (req.Header("Transfer-Encoding") != null) throw new HttpError(501, "Transfer-Encoding non supporté");
            var cl = req.Header("Content-Length");
            if (cl != null)
            {
                if (!int.TryParse(cl, NumberStyles.None, CultureInfo.InvariantCulture, out int len) || len < 0)
                    throw new HttpError(400, "Content-Length invalide");
                if (len > MaxBodyBytes) throw new HttpError(413, "corps trop volumineux");
                req.Body = await reader.ReadExact(len).ConfigureAwait(false);
            }
            return req;
        }

        private static void ParseQuery(string qs, Dictionary<string, string> into)
        {
            foreach (var pair in qs.Split('&'))
            {
                if (pair.Length == 0) continue;
                int eq = pair.IndexOf('=');
                string k = eq >= 0 ? pair.Substring(0, eq) : pair;
                string v = eq >= 0 ? pair.Substring(eq + 1) : "";
                try
                {
                    into[Uri.UnescapeDataString(k.Replace('+', ' '))] = Uri.UnescapeDataString(v.Replace('+', ' '));
                }
                catch (UriFormatException) { }
            }
        }

        // ---------------------------------------------------------------- écriture
        private async Task Write(Stream stream, HttpResponse resp, bool keepAlive, bool upgrade = false)
        {
            _decorate?.Invoke(resp);
            var sb = new StringBuilder(256);
            sb.Append("HTTP/1.1 ").Append(resp.Status).Append(' ').Append(HttpResponse.Reason(resp.Status)).Append("\r\n");
            if (!upgrade)
            {
                bool hasBody = resp.Status != 304 && resp.Status != 204;
                if (hasBody) sb.Append("Content-Type: ").Append(resp.ContentType).Append("\r\n");
                sb.Append("Content-Length: ").Append(hasBody ? resp.Body.Length : 0).Append("\r\n");
                sb.Append("Connection: ").Append(keepAlive ? "keep-alive" : "close").Append("\r\n");
            }
            foreach (var h in resp.Headers) sb.Append(h.Key).Append(": ").Append(h.Value).Append("\r\n");
            foreach (var c in resp.SetCookies) sb.Append("Set-Cookie: ").Append(c).Append("\r\n");
            sb.Append("\r\n");
            byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
            await stream.WriteAsync(head, 0, head.Length).ConfigureAwait(false);
            if (!upgrade && resp.Body.Length > 0 && resp.Status != 304 && resp.Status != 204)
                await stream.WriteAsync(resp.Body, 0, resp.Body.Length).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Lecteur tamponné : bloc d'en-têtes puis corps de longueur connue.</summary>
    internal sealed class ConnReader
    {
        private readonly Stream _s;
        private byte[] _buf = new byte[4096];
        private int _start, _end;

        public ConnReader(Stream s) { _s = s; }

        private async Task<bool> Fill()
        {
            if (_start > 0 && _start == _end) { _start = _end = 0; }
            if (_end == _buf.Length)
            {
                if (_start > 0)
                {
                    Buffer.BlockCopy(_buf, _start, _buf, 0, _end - _start);
                    _end -= _start;
                    _start = 0;
                }
                else Array.Resize(ref _buf, _buf.Length * 2);
            }
            int n = await _s.ReadAsync(_buf, _end, _buf.Length - _end).ConfigureAwait(false);
            if (n <= 0) return false;
            _end += n;
            return true;
        }

        public async Task<string> ReadHeaderBlock(int max)
        {
            int scanFrom = _start;
            while (true)
            {
                for (int i = Math.Max(_start, scanFrom - 3); i + 3 < _end; i++)
                {
                    if (_buf[i] == '\r' && _buf[i + 1] == '\n' && _buf[i + 2] == '\r' && _buf[i + 3] == '\n')
                    {
                        string head = Encoding.ASCII.GetString(_buf, _start, i - _start);
                        _start = i + 4;
                        return head;
                    }
                }
                if (_end - _start >= max) throw new HttpError(431, "en-têtes trop volumineux");
                scanFrom = _end;
                int before = _start;
                if (!await Fill().ConfigureAwait(false))
                {
                    if (_end - _start == 0) return null;
                    throw new IOException("connexion interrompue");
                }
                scanFrom -= before - _start; // ajusté si le tampon a été compacté
            }
        }

        public async Task<byte[]> ReadExact(int len)
        {
            var result = new byte[len];
            int copied = 0;
            while (copied < len)
            {
                if (_start == _end && !await Fill().ConfigureAwait(false)) throw new IOException("corps incomplet");
                int take = Math.Min(len - copied, _end - _start);
                Buffer.BlockCopy(_buf, _start, result, copied, take);
                _start += take;
                copied += take;
            }
            return result;
        }
    }
}
