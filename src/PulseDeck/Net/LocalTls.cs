using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using PulseDeck.Core;

namespace PulseDeck.Net
{
    /// <summary>Certificat HTTPS local auto-signé (généré sur ce PC, jamais partagé).
    /// Sert uniquement à obtenir un « contexte sécurisé » dans le navigateur du téléphone
    /// (API Screen Wake Lock = anti-veille, installation PWA). Le téléphone affiche un
    /// avertissement la première fois : c'est normal pour un certificat auto-signé.</summary>
    public static class LocalTls
    {
        private static string PfxPath => Path.Combine(Paths.DataDir, "tls.pfx");

        /// <summary>Charge le certificat, ou le (re)génère si absent, expiré ou si les adresses IP du PC ont changé.</summary>
        public static X509Certificate2 LoadOrCreate(Config config, IEnumerable<string> ips)
        {
            var wanted = new HashSet<string>(ips.Where(ip => ip != "0.0.0.0")) { "127.0.0.1" };
            string password = config.GetString("security.tls_password", "");
            if (string.IsNullOrEmpty(password))
            {
                password = Config.NewToken();
                config.Set("security.tls_password", password);
            }
            try
            {
                if (File.Exists(PfxPath))
                {
                    var cert = new X509Certificate2(File.ReadAllBytes(PfxPath), password, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
                    var covered = SanIps(cert);
                    if (cert.NotAfter > DateTime.Now.AddDays(30) && wanted.All(covered.Contains)) return cert;
                    cert.Dispose();
                    Log.Info("Certificat HTTPS local renouvelé (adresses IP changées ou expiration proche)");
                }
            }
            catch (CryptographicException ex) { Log.Warn("Certificat HTTPS illisible, régénération : " + ex.Message); }

            byte[] pfx = Create(wanted, password);
            File.WriteAllBytes(PfxPath, pfx);
            // Réimport depuis le PFX : SChannel (SslStream) exige une clé dans un conteneur, pas une clé éphémère.
            return new X509Certificate2(pfx, password, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
        }

        private static byte[] Create(IEnumerable<string> ips, string password)
        {
            using (var rsa = RSA.Create(2048))
            {
                var req = new CertificateRequest($"CN=PulseDeck ({Environment.MachineName})", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var san = new SubjectAlternativeNameBuilder();
                san.AddDnsName("localhost");
                san.AddDnsName(Environment.MachineName);
                foreach (var ip in ips)
                    if (IPAddress.TryParse(ip, out var addr)) san.AddIpAddress(addr);
                req.CertificateExtensions.Add(san.Build());
                req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
                req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
                req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false)); // serveur TLS
                using (var cert = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(2)))
                    return cert.Export(X509ContentType.Pfx, password);
            }
        }

        /// <summary>Adresses IP listées dans l'extension Subject Alternative Name.</summary>
        private static HashSet<string> SanIps(X509Certificate2 cert)
        {
            var set = new HashSet<string>();
            foreach (var ext in cert.Extensions)
            {
                if (ext.Oid?.Value != "2.5.29.17") continue;
                // Format texte Windows : "Adresse IP=192.168.1.29, Nom DNS=localhost" (libellés localisés)
                foreach (var part in ext.Format(false).Split(','))
                {
                    int eq = part.IndexOf('=');
                    if (eq > 0 && IPAddress.TryParse(part.Substring(eq + 1).Trim(), out var ip)) set.Add(ip.ToString());
                }
            }
            return set;
        }

        public static string Fingerprint(X509Certificate2 cert)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(cert.RawData)).Replace("-", ":").Substring(0, 23);
        }
    }

    /// <summary>Rejoue l'octet déjà lu (détection HTTP / TLS sur le même port) puis lit le flux réel.</summary>
    internal sealed class ReplayStream : Stream
    {
        private readonly Stream _inner;
        private int _first;

        public ReplayStream(Stream inner, byte first) { _inner = inner; _first = first; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_first >= 0 && count > 0) { buffer[offset] = (byte)_first; _first = -1; return 1; }
            return _inner.Read(buffer, offset, count);
        }

        public override System.Threading.Tasks.Task<int> ReadAsync(byte[] buffer, int offset, int count, System.Threading.CancellationToken ct)
        {
            if (_first >= 0 && count > 0) { buffer[offset] = (byte)_first; _first = -1; return System.Threading.Tasks.Task.FromResult(1); }
            return _inner.ReadAsync(buffer, offset, count, ct);
        }

        // SslStream (.NET Framework) utilise Begin/End sur le flux sous-jacent. L'implémentation par défaut
        // de Stream sérialise lecture ET écriture sur un même verrou : une lecture en attente bloquerait
        // tout envoi (WebSocket coupé au bout de 2 s). On délègue donc directement au NetworkStream.
        public override IAsyncResult BeginRead(byte[] buffer, int offset, int count, AsyncCallback callback, object state)
        {
            if (_first < 0 || count <= 0) return _inner.BeginRead(buffer, offset, count, callback, state);
            buffer[offset] = (byte)_first;
            _first = -1;
            var tcs = new System.Threading.Tasks.TaskCompletionSource<int>(state);
            tcs.SetResult(1);
            callback?.Invoke(tcs.Task);
            return tcs.Task;
        }

        public override int EndRead(IAsyncResult asyncResult) =>
            asyncResult is System.Threading.Tasks.Task<int> t ? t.Result : _inner.EndRead(asyncResult);

        public override IAsyncResult BeginWrite(byte[] buffer, int offset, int count, AsyncCallback callback, object state) =>
            _inner.BeginWrite(buffer, offset, count, callback, state);

        public override void EndWrite(IAsyncResult asyncResult) => _inner.EndWrite(asyncResult);

        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
        public override System.Threading.Tasks.Task WriteAsync(byte[] buffer, int offset, int count, System.Threading.CancellationToken ct) => _inner.WriteAsync(buffer, offset, count, ct);
        public override void Flush() => _inner.Flush();
        public override System.Threading.Tasks.Task FlushAsync(System.Threading.CancellationToken ct) => _inner.FlushAsync(ct);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
    }
}
