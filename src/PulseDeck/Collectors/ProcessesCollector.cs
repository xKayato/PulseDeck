using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using PulseDeck.Core;
using PulseDeck.Native;

namespace PulseDeck.Collectors
{
    /// <summary>Top des applications façon htop (CPU %, RAM, disque), regroupées par exécutable.
    /// Un seul appel système (NtQuerySystemInformation) : aucun handle ouvert sur les processus.
    /// Ne tourne que si un client affiche ce widget, toutes les 2,5 s.</summary>
    public sealed class ProcessesCollector : Collector
    {
        public override string Name => "processes";
        public override string Label => "Top processus (htop)";
        public override string Topic => "htop";
        public override int IntervalMs => 2500;
        public const int TopPerKey = 30;

        private struct Prev { public long Create, Cpu, Io; }

        private IntPtr _buffer = IntPtr.Zero;
        private int _bufferSize;
        private Dictionary<long, Prev> _prev = new Dictionary<long, Prev>();
        private readonly Stopwatch _elapsed = new Stopwatch();
        private readonly int _cpuCount = Environment.ProcessorCount;

        private sealed class Group
        {
            public string Name;
            public int Count;
            public double Cpu;
            public long RamBytes;
            public double DiskBps;
        }

        public ProcessesCollector(PulseApp app) : base(app) { }

        public override void Start()
        {
            if (IntPtr.Size != 8) throw new PlatformNotSupportedException("Windows 64 bits requis pour ce module");
            _prev.Clear();
            _elapsed.Reset();
            Source = "NtQuerySystemInformation";
        }

        public override void Stop()
        {
            if (_buffer != IntPtr.Zero) { Marshal.FreeHGlobal(_buffer); _buffer = IntPtr.Zero; _bufferSize = 0; }
            _prev = new Dictionary<long, Prev>();
        }

        private void Query()
        {
            if (_buffer == IntPtr.Zero) { _bufferSize = 1 << 20; _buffer = Marshal.AllocHGlobal(_bufferSize); }
            for (int attempt = 0; attempt < 5; attempt++)
            {
                int rc = Win32.NtQuerySystemInformation(Win32.SystemProcessInformation, _buffer, _bufferSize, out int needed);
                if (rc == 0) return;
                if (rc != Win32.STATUS_INFO_LENGTH_MISMATCH) throw new InvalidOperationException($"NtQuerySystemInformation 0x{rc:X8}");
                Marshal.FreeHGlobal(_buffer);
                _bufferSize = Math.Max(needed, _bufferSize) + 65536;
                _buffer = Marshal.AllocHGlobal(_bufferSize);
            }
            throw new InvalidOperationException("tampon processus instable");
        }

        public override JObj Collect()
        {
            Query();
            double seconds = _elapsed.IsRunning ? _elapsed.Elapsed.TotalSeconds : 0;
            _elapsed.Restart();
            var next = new Dictionary<long, Prev>(_prev.Count + 16);
            var groups = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);
            int processCount = 0;

            // SYSTEM_PROCESS_INFORMATION (x64)
            int offset = 0;
            while (true)
            {
                IntPtr p = _buffer + offset;
                int nextOffset = Marshal.ReadInt32(p, 0);
                long pid = Marshal.ReadInt64(p, 80);
                if (pid != 0) // 0 = processus inactif du système
                {
                    processCount++;
                    long create = Marshal.ReadInt64(p, 32);
                    long cpu = Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48); // user + kernel (100 ns)
                    long privateWs = Marshal.ReadInt64(p, 8);
                    long io = Marshal.ReadInt64(p, 232) + Marshal.ReadInt64(p, 240); // lecture + écriture (octets)
                    int nameLen = Marshal.ReadInt16(p, 56);
                    IntPtr namePtr = Marshal.ReadIntPtr(p, 64);
                    string name = nameLen > 0 && namePtr != IntPtr.Zero ? Marshal.PtrToStringUni(namePtr, nameLen / 2) : (pid == 4 ? "System" : "?");

                    double cpuPct = 0, diskBps = 0;
                    if (seconds > 0 && _prev.TryGetValue(pid, out var prev) && prev.Create == create)
                    {
                        cpuPct = (cpu - prev.Cpu) / (seconds * 1e7 * _cpuCount) * 100.0;
                        diskBps = (io - prev.Io) / seconds;
                    }
                    next[pid] = new Prev { Create = create, Cpu = cpu, Io = io };

                    if (!groups.TryGetValue(name, out var g)) groups[name] = g = new Group { Name = name };
                    g.Count++;
                    g.Cpu += Math.Max(0, cpuPct);
                    g.RamBytes += privateWs;
                    g.DiskBps += Math.Max(0, diskBps);
                }
                if (nextOffset == 0) break;
                offset += nextOffset;
                if (offset >= _bufferSize) break;
            }
            _prev = next;

            // Union des tops par CPU, RAM et disque : le client trie/tronque selon son widget.
            var all = groups.Values.ToList();
            var top = new HashSet<Group>();
            foreach (var g in all.OrderByDescending(x => x.Cpu).Take(TopPerKey)) top.Add(g);
            foreach (var g in all.OrderByDescending(x => x.RamBytes).Take(TopPerKey)) top.Add(g);
            foreach (var g in all.OrderByDescending(x => x.DiskBps).Take(TopPerKey)) top.Add(g);

            return new JObj
            {
                ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ["ready"] = seconds > 0,
                ["process_count"] = (long)processCount,
                ["items"] = top.OrderByDescending(x => x.Cpu).Select(g => (object)new JObj
                {
                    ["name"] = g.Name,
                    ["count"] = (long)g.Count,
                    ["cpu"] = Math.Round(Math.Min(100, g.Cpu), 1),
                    ["ram_mb"] = Math.Round(g.RamBytes / 1048576.0, 1),
                    ["disk_kbps"] = Math.Round(g.DiskBps / 1024.0, 1),
                }).ToList(),
            };
        }
    }
}
