using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using PulseDeck.Core;
using PulseDeck.Native;

namespace PulseDeck.Sensors
{
    /// <summary>Débit réseau, ping, activité et espace des disques. API Windows natives uniquement.
    /// Lu seulement si un écran affiche une de ces valeurs (topics « net » / « disk »).</summary>
    public sealed class NetDiskProvider : SensorProvider
    {
        public override string Name => "netdisk";
        public override string Label => "Réseau et disques";

        private readonly Config _config;
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        // Réseau : interfaces actives ayant une passerelle (évite de compter deux fois un pont Hyper-V)
        private List<NetworkInterface> _nics = new List<NetworkInterface>();
        private long _nicsAt = -1;
        private long _lastRx = -1, _lastTx = -1, _lastNetAt;
        private string _gateway;

        // Ping (asynchrone, toutes les 5 s : ne bloque jamais la collecte)
        private Ping _ping;
        private Task<PingReply> _pending;
        private long _pingAt = -1;
        private double? _lastPing;

        // Disques
        private PdhQuery _pdh;
        private IntPtr _read, _write, _idle;
        private List<SensorFrame.Drive> _drives;
        private long _drivesAt = -1;

        public NetDiskProvider(Config config) { _config = config; }

        /// <summary>Lecteurs à surveiller (réglage « sensors.drives ») ; null = tous.</summary>
        public static HashSet<string> SelectedDrives(Config config)
        {
            if (!(config.Get("sensors.drives") is List<object> list)) return null;
            return new HashSet<string>(list.OfType<string>().Where(x => x.Length == 1 && char.IsLetter(x[0])).Select(x => x.ToUpperInvariant()));
        }

        /// <summary>Instance PDH « 1 D: » ou « 0 C: E: » : gardée si elle porte un lecteur choisi ; « _Total » jamais
        /// (on additionne les disques nous-mêmes) ; sans sélection, tous les disques.</summary>
        internal static bool Keep(string instance, HashSet<string> chosen)
        {
            if (instance == null || instance == "_Total") return false;
            if (chosen == null) return true;
            foreach (var part in instance.Split(' '))
                if (part.Length == 2 && part[1] == ':' && chosen.Contains(part.Substring(0, 1).ToUpperInvariant())) return true;
            return false;
        }

        /// <summary>Force la relecture de la liste des lecteurs (après un changement de réglage).</summary>
        public void InvalidateDrives() => _drivesAt = -1;

        public override bool IsNeeded(SensorFrame f) => f.Wanted.Contains("net") || f.Wanted.Contains("disk");

        public override void Open(SensorContext ctx)
        {
            _lastRx = _lastTx = -1;
            _nicsAt = _drivesAt = _pingAt = -1;
            try
            {
                _pdh = new PdhQuery();
                // Par disque physique (instances « 1 D: », « 0 C: E: »…) : on ne garde que les disques choisis.
                // Ces compteurs viennent des statistiques de Windows : ils ne réveillent jamais un disque.
                _read = _pdh.Add(@"\PhysicalDisk(*)\Disk Read Bytes/sec");
                _write = _pdh.Add(@"\PhysicalDisk(*)\Disk Write Bytes/sec");
                _idle = _pdh.Add(@"\PhysicalDisk(*)\% Idle Time");
                _pdh.Collect();
            }
            catch (InvalidOperationException)
            {
                _pdh?.Dispose();
                _pdh = null; // compteurs disque désactivés (diskperf -n) : le réseau reste disponible
            }
        }

        public override void Close()
        {
            _pdh?.Dispose();
            _pdh = null;
            _ping?.Dispose();
            _ping = null;
            _pending = null;
            _nics.Clear();
        }

        public override void Poll(SensorFrame f)
        {
            long now = _clock.ElapsedMilliseconds;
            if (f.Wanted.Contains("net")) PollNet(f, now);
            if (f.Wanted.Contains("disk")) PollDisk(f, now);
        }

        private void PollNet(SensorFrame f, long now)
        {
            if (_nicsAt < 0 || now - _nicsAt > 30000) RefreshNics(now);
            long rx = 0, tx = 0;
            foreach (var nic in _nics)
            {
                try
                {
                    var st = nic.GetIPStatistics();
                    rx += st.BytesReceived;
                    tx += st.BytesSent;
                }
                catch (NetworkInformationException) { _nicsAt = -1; }
            }
            if (_lastRx >= 0 && now > _lastNetAt && rx >= _lastRx && tx >= _lastTx)
            {
                double dt = (now - _lastNetAt) / 1000.0;
                f.NetData.DownBps = (rx - _lastRx) / dt;
                f.NetData.UpBps = (tx - _lastTx) / dt;
            }
            _lastRx = rx;
            _lastTx = tx;
            _lastNetAt = now;

            // Cible du ping : réglage « sensors.ping_host », sinon la box (passerelle) : aucun trafic vers Internet sans accord
            string host = _config.GetString("sensors.ping_host", "");
            if (string.IsNullOrWhiteSpace(host)) host = _gateway;
            f.NetData.PingHost = host;
            if (_pending != null && _pending.IsCompleted)
            {
                _lastPing = _pending.Status == TaskStatus.RanToCompletion && _pending.Result.Status == IPStatus.Success
                    ? _pending.Result.RoundtripTime : (double?)null;
                _pending = null;
            }
            if (host != null && _pending == null && (_pingAt < 0 || now - _pingAt >= 5000))
            {
                _pingAt = now;
                _ping = _ping ?? new Ping();
                try { _pending = _ping.SendPingAsync(host, 1000); }
                catch (Exception ex) when (ex is PingException || ex is ArgumentException || ex is InvalidOperationException) { _lastPing = null; }
            }
            f.NetData.PingMs = _lastPing;
        }

        private void RefreshNics(long now)
        {
            _nicsAt = now;
            _nics = new List<NetworkInterface>();
            _gateway = null;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback || nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                IPInterfaceProperties props;
                try { props = nic.GetIPProperties(); }
                catch (NetworkInformationException) { continue; }
                var gw = props.GatewayAddresses.Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
                if (gw == null) continue;
                _nics.Add(nic);
                if (_gateway == null) _gateway = gw.ToString();
            }
            _lastRx = _lastTx = -1; // liste changée : pas de débit aberrant
        }

        private void PollDisk(SensorFrame f, long now)
        {
            if (_pdh != null && _pdh.Collect())
            {
                var chosen = SelectedDrives(_config);
                double read = 0, write = 0, idleSum = 0;
                int disks = 0;
                _pdh.ForEach(_read, (name, v) => { if (Keep(name, chosen)) read += v; });
                _pdh.ForEach(_write, (name, v) => { if (Keep(name, chosen)) write += v; });
                _pdh.ForEach(_idle, (name, v) => { if (Keep(name, chosen)) { idleSum += Math.Max(0, Math.Min(100, v)); disks++; } });
                f.DiskData.ReadBps = read;
                f.DiskData.WriteBps = write;
                if (disks > 0) f.DiskData.ActivePct = 100 - idleSum / disks; // moyenne des disques choisis, comme _Total
            }
            // Espace libre : relu toutes les 30 s, UNIQUEMENT pour les lecteurs choisis (un lecteur exclu n'est jamais interrogé)
            if (_drives == null || now - _drivesAt > 30000)
            {
                _drivesAt = now;
                _drives = new List<SensorFrame.Drive>();
                var chosen = SelectedDrives(_config);
                foreach (var d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (d.DriveType != DriveType.Fixed) continue;
                        string letter = d.Name.Substring(0, 1).ToUpperInvariant();
                        if (chosen != null && !chosen.Contains(letter)) continue; // exclu : aucun accès au disque
                        if (!d.IsReady || d.TotalSize < 1L << 30) continue; // partitions système (EFI, réservées) ignorées
                        _drives.Add(new SensorFrame.Drive
                        {
                            Letter = d.Name.Substring(0, 1).ToUpperInvariant(),
                            Label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? null : d.VolumeLabel,
                            TotalGb = d.TotalSize / 1073741824.0,
                            FreeGb = d.AvailableFreeSpace / 1073741824.0,
                        });
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            f.DiskData.Drives = _drives;
        }
    }
}
