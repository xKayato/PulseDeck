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

        public override bool IsNeeded(SensorFrame f) => f.Wanted.Contains("net") || f.Wanted.Contains("disk");

        public override void Open(SensorContext ctx)
        {
            _lastRx = _lastTx = -1;
            _nicsAt = _drivesAt = _pingAt = -1;
            try
            {
                _pdh = new PdhQuery();
                _read = _pdh.Add(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
                _write = _pdh.Add(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
                _idle = _pdh.Add(@"\PhysicalDisk(_Total)\% Idle Time");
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
                f.DiskData.ReadBps = _pdh.Value(_read);
                f.DiskData.WriteBps = _pdh.Value(_write);
                double? idle = _pdh.Value(_idle);
                if (idle.HasValue) f.DiskData.ActivePct = Math.Max(0, Math.Min(100, 100 - idle.Value));
            }
            if (_drives == null || now - _drivesAt > 10000)
            {
                _drivesAt = now;
                _drives = new List<SensorFrame.Drive>();
                foreach (var d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (d.DriveType != DriveType.Fixed || !d.IsReady || d.TotalSize < 1L << 30) continue; // partitions système (EFI, réservées) ignorées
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
