using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PulseDeck.Net
{
    /// <summary>Sécurité LAN : IP privées uniquement, anti DNS-rebinding, token, PIN anti-bruteforce.
    /// Aucune route n'exécute de commande shell.</summary>
    public static class Security
    {
        public const string CookieName = "pd_token";
        public const int CookieMaxAge = 365 * 24 * 3600;


        // ------------------------------------------------------------------- IP
        public static IPAddress Normalize(IPAddress ip)
        {
            if (ip == null) return null;
            if (ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.IsIPv4MappedToIPv6) return ip.MapToIPv4();
            return ip;
        }

        public static bool IsPrivate(IPAddress ip)
        {
            ip = Normalize(ip);
            if (ip == null) return false;
            if (IPAddress.IsLoopback(ip)) return true;
            if (ip.AddressFamily != AddressFamily.InterNetwork) return false; // IPv6 : seul ::1 est accepté
            byte[] b = ip.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168);
        }

        public static bool IsPrivate(string raw) => IPAddress.TryParse(StripZone(raw), out var ip) && IsPrivate(ip);

        public static bool IsLoopback(IPAddress ip)
        {
            ip = Normalize(ip);
            return ip != null && IPAddress.IsLoopback(ip);
        }

        private static string StripZone(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            int pct = raw.IndexOf('%');
            return pct >= 0 ? raw.Substring(0, pct) : raw;
        }

        /// <summary>Protection DNS-rebinding : refuse les Host du type evil.example.com.</summary>
        public static bool IsLocalHostHeader(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            string name = host.Trim().ToLowerInvariant();
            if (name.StartsWith("["))
            {
                int end = name.IndexOf(']');
                if (end < 0) return false;
                name = name.Substring(1, end - 1);
            }
            else
            {
                int colons = 0;
                foreach (char c in name) if (c == ':') colons++;
                if (colons == 1) name = name.Substring(0, name.IndexOf(':'));
            }
            if (name.Length == 0) return false;
            if (IPAddress.TryParse(name, out _)) return true;
            if (name == "localhost") return true;
            // Seul le nom de CE PC est accepté (NetBIOS ou mDNS), jamais un nom quelconque (DNS rebinding)
            string machine = Environment.MachineName.ToLowerInvariant();
            if (name == machine || name == machine + ".local") return true;
            return false;
        }

        /// <summary>Éditeur : connexion ET en-tête Host doivent désigner ce PC en boucle locale
        /// (un nom résolu vers 127.0.0.1 par DNS rebinding est refusé).</summary>
        public static bool IsLoopbackHostHeader(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            string name = host.Trim().ToLowerInvariant();
            if (name.StartsWith("[::1]")) name = name.Substring(5);
            else if (name.StartsWith("127.0.0.1")) name = name.Substring(9);
            else if (name.StartsWith("localhost")) name = name.Substring(9);
            else return false;
            if (name.Length == 0) return true;
            if (name[0] != ':' || name.Length > 6) return false;
            for (int i = 1; i < name.Length; i++) if (name[i] < '0' || name[i] > '9') return false;
            return name.Length > 1;
        }

        private static bool IsHostLabel(string s)
        {
            foreach (char c in s)
                if (!(char.IsLetterOrDigit(c) || c == '-' || c == '_')) return false;
            return true;
        }

        // ---------------------------------------------------------------- token
        /// <summary>Comparaison en temps constant.</summary>
        public static bool TokenMatches(string candidate, string expected)
        {
            if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(expected)) return false;
            byte[] a = Encoding.UTF8.GetBytes(candidate);
            byte[] b = Encoding.UTF8.GetBytes(expected);
            int diff = a.Length ^ b.Length;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i % b.Length];
            return diff == 0;
        }
    }

    /// <summary>Limite les essais de PIN par IP et globalement.</summary>
    public sealed class PinGuard
    {
        public const int GlobalLimitFactor = 4;
        private readonly int _maxAttempts;
        private readonly double _windowS;
        private readonly Dictionary<string, Queue<double>> _perIp = new Dictionary<string, Queue<double>>();
        private readonly Queue<double> _global = new Queue<double>();
        private readonly object _gate = new object();
        private readonly Func<double> _clock;

        public PinGuard(int maxAttempts = 5, int windowS = 300, Func<double> clock = null)
        {
            _maxAttempts = Math.Max(1, maxAttempts);
            _windowS = Math.Max(1, windowS);
            _clock = clock ?? (() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
        }

        private void Prune(Queue<double> q, double now)
        {
            while (q.Count > 0 && now - q.Peek() > _windowS) q.Dequeue();
        }

        /// <summary>Secondes à attendre (0 = essai autorisé).</summary>
        public int RetryAfter(string ip)
        {
            lock (_gate)
            {
                double now = _clock();
                if (!_perIp.TryGetValue(ip, out var q)) q = new Queue<double>();
                Prune(q, now);
                Prune(_global, now);
                if (q.Count >= _maxAttempts) return (int)(_windowS - (now - q.Peek())) + 1;
                if (_global.Count >= _maxAttempts * GlobalLimitFactor) return (int)(_windowS - (now - _global.Peek())) + 1;
                return 0;
            }
        }

        public void RecordFailure(string ip)
        {
            lock (_gate)
            {
                double now = _clock();
                if (!_perIp.TryGetValue(ip, out var q)) _perIp[ip] = q = new Queue<double>();
                q.Enqueue(now);
                _global.Enqueue(now);
                if (_perIp.Count > 1024) _perIp.Clear(); // borne mémoire
            }
        }

        public void Reset(string ip)
        {
            lock (_gate) _perIp.Remove(ip);
        }
    }
}
