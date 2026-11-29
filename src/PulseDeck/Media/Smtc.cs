using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using PulseDeck.Core;
using Windows.Media.Control;

namespace PulseDeck.Media
{
    /// <summary>Contrôle média Windows (SMTC : GlobalSystemMediaTransportControlsSessionManager).
    /// Fonctionne avec tous les navigateurs et lecteurs qui publient leur lecture à Windows
    /// (Chrome, Edge, Firefox, Spotify, VLC…), sans extension ni injection.</summary>
    public sealed class Smtc
    {
        public const int MaxThumbBytes = 2 * 1024 * 1024;
        private readonly object _gate = new object();
        private GlobalSystemMediaTransportControlsSessionManager _manager;

        public byte[] Thumb { get; private set; }
        public string ThumbType { get; private set; } = "image/jpeg";
        public string ThumbHash { get; private set; }

        public GlobalSystemMediaTransportControlsSessionManager Manager()
        {
            lock (_gate)
            {
                if (_manager == null)
                    _manager = GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().GetAwaiter().GetResult();
                return _manager;
            }
        }

        public GlobalSystemMediaTransportControlsSession Current() => Manager().GetCurrentSession();

        // ------------------------------------------------------------- lecture
        public sealed class Snapshot
        {
            public string App, AppId, Title, Artist, Album, Status;
            public double PositionS, DurationS;
            public bool CanPlayPause, CanNext, CanPrev, CanSeek;
            public long UpdatedMs;
        }

        public async Task<(string title, string artist, string album)> ReadPropertiesAsync(GlobalSystemMediaTransportControlsSession s)
        {
            var p = await s.TryGetMediaPropertiesAsync().AsTask().ConfigureAwait(false);
            if (p == null) return (null, null, null);
            var result = (Clean(p.Title), Clean(string.IsNullOrEmpty(p.Artist) ? p.AlbumArtist : p.Artist), Clean(p.AlbumTitle));
            // La pochette (lecture de flux coûteuse) n'est relue que si le morceau change
            string key = s.SourceAppUserModelId + "|" + result.Item1 + "|" + result.Item2 + "|" + result.Item3;
            if (key != _thumbKey)
            {
                _thumbKey = key;
                await ReadThumbAsync(p).ConfigureAwait(false);
            }
            return result;
        }

        private string _thumbKey;

        private async Task ReadThumbAsync(GlobalSystemMediaTransportControlsSessionMediaProperties p)
        {
            byte[] bytes = null;
            string type = "image/jpeg";
            try
            {
                if (p.Thumbnail != null)
                {
                    using (var stream = await p.Thumbnail.OpenReadAsync().AsTask().ConfigureAwait(false))
                    {
                        if (stream.Size > 0 && stream.Size <= MaxThumbBytes)
                        {
                            string ct = (stream.ContentType ?? "").ToLowerInvariant();
                            if (ct == "image/png" || ct == "image/jpeg" || ct == "image/gif" || ct == "image/webp" || ct == "image/bmp") type = ct;
                            using (var s = stream.AsStreamForRead())
                            using (var ms = new MemoryStream((int)stream.Size))
                            {
                                await s.CopyToAsync(ms).ConfigureAwait(false);
                                bytes = ms.ToArray();
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { Log.Debug("Miniature média : " + ex.Message); }
            lock (_gate)
            {
                Thumb = bytes;
                ThumbType = type;
                ThumbHash = bytes == null ? null : Hash(bytes);
            }
        }

        private static string Hash(byte[] b)
        {
            using (var sha = SHA1.Create()) return BitConverter.ToString(sha.ComputeHash(b), 0, 8).Replace("-", "").ToLowerInvariant();
        }

        private static string Clean(string s) => string.IsNullOrWhiteSpace(s) ? null : (s.Length > 300 ? s.Substring(0, 300) : s.Trim());

        public Snapshot Read(GlobalSystemMediaTransportControlsSession s)
        {
            var snap = new Snapshot { AppId = s.SourceAppUserModelId, App = AppName(s.SourceAppUserModelId) };
            var pb = s.GetPlaybackInfo();
            if (pb != null)
            {
                snap.Status = pb.PlaybackStatus.ToString().ToLowerInvariant(); // playing | paused | stopped | changing | closed | opened
                var c = pb.Controls;
                snap.CanPlayPause = c.IsPlayPauseToggleEnabled || c.IsPlayEnabled || c.IsPauseEnabled;
                snap.CanNext = c.IsNextEnabled;
                snap.CanPrev = c.IsPreviousEnabled;
                snap.CanSeek = c.IsPlaybackPositionEnabled;
            }
            var tl = s.GetTimelineProperties();
            if (tl != null)
            {
                double duration = (tl.EndTime - tl.StartTime).TotalSeconds;
                // Firefox et dérivés (Zen…) laissent EndTime à 0 mais renseignent la plage de recherche.
                if (duration <= 0) duration = (tl.MaxSeekTime - tl.MinSeekTime).TotalSeconds;
                double pos = (tl.Position - tl.StartTime).TotalSeconds;
                // Certaines applis ne rafraîchissent la position qu'à chaque changement : extrapolation.
                if (snap.Status == "playing" && tl.LastUpdatedTime.Year > 2000)
                {
                    double since = (DateTimeOffset.Now - tl.LastUpdatedTime).TotalSeconds;
                    if (since > 0 && since < 24 * 3600) pos += since;
                }
                snap.DurationS = Math.Max(0, duration);
                snap.PositionS = Math.Max(0, duration > 0 ? Math.Min(pos, duration) : pos);
            }
            snap.UpdatedMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return snap;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> NameCache =
            new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Nom lisible de l'application source (Spotify, Chrome, Firefox…).</summary>
        public static string AppName(string aumid)
        {
            if (string.IsNullOrEmpty(aumid)) return null;
            return NameCache.GetOrAdd(aumid, ResolveAppName);
        }

        /// <summary>Firefox et ses dérivés (Zen, LibreWolf, Floorp…) utilisent un AUMID haché,
        /// déclaré dans HKCU/HKLM\Software\Mozilla\*\TaskBarIDs (valeur = dossier d'installation).</summary>
        private static string MozillaAppName(string aumid)
        {
            foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            {
                try
                {
                    using (var mozilla = hive.OpenSubKey(@"Software\Mozilla"))
                    {
                        if (mozilla == null) continue;
                        foreach (var product in mozilla.GetSubKeyNames())
                        {
                            using (var ids = mozilla.OpenSubKey(product + @"\TaskBarIDs"))
                            {
                                if (ids == null) continue;
                                foreach (var installDir in ids.GetValueNames())
                                {
                                    if (string.Equals(ids.GetValue(installDir) as string, aumid, StringComparison.OrdinalIgnoreCase))
                                        return Path.GetFileName(installDir.TrimEnd('\\'));
                                }
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is IOException) { }
            }
            return null;
        }

        private static string ResolveAppName(string aumid)
        {
            if (aumid.Length == 16 && System.Text.RegularExpressions.Regex.IsMatch(aumid, "^[0-9A-Fa-f]{16}$"))
                return MozillaAppName(aumid) ?? "Firefox";
            try
            {
                var info = Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(aumid);
                var name = info?.DisplayInfo?.DisplayName;
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
            catch (Exception) { /* Windows 10 < 2004 ou AUMID non enregistré */ }
            string id = aumid.ToLowerInvariant();
            if (id.Contains("spotify")) return "Spotify";
            if (id.Contains("chrome")) return "Chrome";
            if (id.Contains("msedge")) return "Edge";
            if (id.Contains("firefox")) return "Firefox";
            if (id.Contains("brave")) return "Brave";
            if (id.Contains("opera")) return "Opera";
            if (id.Contains("vlc")) return "VLC";
            if (id.Contains("zen")) return "Zen";
            string name2 = aumid;
            int bang = name2.LastIndexOf('!');
            if (bang >= 0) name2 = name2.Substring(bang + 1);
            int slash = name2.LastIndexOfAny(new[] { '\\', '/' });
            if (slash >= 0) name2 = name2.Substring(slash + 1);
            if (name2.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name2 = name2.Substring(0, name2.Length - 4);
            return name2;
        }

        // ------------------------------------------------------------ commandes
        public async Task<bool> CommandAsync(string cmd, double deltaS = 0)
        {
            var s = Current();
            if (s == null) return false;
            switch (cmd)
            {
                case "play_pause": return await s.TryTogglePlayPauseAsync().AsTask().ConfigureAwait(false);
                case "next": return await s.TrySkipNextAsync().AsTask().ConfigureAwait(false);
                case "prev": return await s.TrySkipPreviousAsync().AsTask().ConfigureAwait(false);
                case "seek":
                {
                    var tl = s.GetTimelineProperties();
                    var snap = Read(s);
                    double target = Math.Max(0, snap.PositionS + deltaS);
                    if (snap.DurationS > 0) target = Math.Min(target, Math.Max(0, snap.DurationS - 1));
                    long ticks = (tl.StartTime + TimeSpan.FromSeconds(target)).Ticks;
                    return await s.TryChangePlaybackPositionAsync(ticks).AsTask().ConfigureAwait(false);
                }
                default: throw new ArgumentException("commande média inconnue : " + cmd);
            }
        }
    }
}
