using System;
using System.Diagnostics;
using System.Threading;
using PulseDeck.Core;
using PulseDeck.Native;

namespace PulseDeck.Collectors
{
    /// <summary>Auto-monitoring : consommation réelle de PulseDeck lui-même et coût de chaque module.</summary>
    public sealed class SelfMonCollector : Collector
    {
        public override string Name => "selfmon";
        public override string Label => "Auto-monitoring";
        public override string Topic => "selfmon";

        private readonly Stopwatch _wall = new Stopwatch();
        private ulong _lastCpu;
        private long _lastMessages, _lastBytes, _lastRequests;
        private readonly int _cpuCount = Environment.ProcessorCount;

        public SelfMonCollector(PulseApp app) : base(app) { }

        public override void Start()
        {
            _wall.Restart();
            _lastCpu = ProcessCpu();
            _lastMessages = Interlocked.Read(ref App.Hub.MessagesOut);
            _lastBytes = Interlocked.Read(ref App.Hub.BytesOut);
            _lastRequests = App.Server != null ? Interlocked.Read(ref App.Server.RequestsServed) : 0;
            Source = "GetProcessTimes";
        }

        private static ulong ProcessCpu()
        {
            Win32.GetProcessTimes(Win32.GetCurrentProcess(), out _, out _, out var kernel, out var user);
            return kernel.Value + user.Value;
        }

        public override JObj Collect()
        {
            double seconds = Math.Max(0.001, _wall.Elapsed.TotalSeconds);
            _wall.Restart();
            ulong cpu = ProcessCpu();
            double cpuPct = (cpu - _lastCpu) / (seconds * 1e7 * _cpuCount) * 100.0;
            _lastCpu = cpu;

            long msgs = Interlocked.Read(ref App.Hub.MessagesOut);
            long bytes = Interlocked.Read(ref App.Hub.BytesOut);
            long reqs = App.Server != null ? Interlocked.Read(ref App.Server.RequestsServed) : 0;
            double msgRate = (msgs - _lastMessages) / seconds, byteRate = (bytes - _lastBytes) / seconds, reqRate = (reqs - _lastRequests) / seconds;
            _lastMessages = msgs;
            _lastBytes = bytes;
            _lastRequests = reqs;

            using (var proc = Process.GetCurrentProcess())
            {
                Win32.GetProcessHandleCount(proc.Handle, out uint handles);
                return new JObj
                {
                    ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ["version"] = PulseApp.Version,
                    ["uptime_s"] = Math.Round(App.Uptime.TotalSeconds),
                    ["cpu_pct"] = Math.Round(cpuPct, 2),
                    ["private_mb"] = Math.Round(proc.PrivateMemorySize64 / 1048576.0, 1),
                    ["working_set_mb"] = Math.Round(proc.WorkingSet64 / 1048576.0, 1),
                    ["gc_heap_mb"] = Math.Round(GC.GetTotalMemory(false) / 1048576.0, 1),
                    ["threads"] = (long)proc.Threads.Count,
                    ["handles"] = (long)handles,
                    ["paused"] = App.Scheduler.Paused,
                    ["websocket"] = new JObj
                    {
                        ["clients"] = (long)App.Hub.ClientCount,
                        ["msg_per_s"] = Math.Round(msgRate, 1),
                        ["kb_per_s"] = Math.Round(byteRate / 1024.0, 2),
                        ["http_req_per_s"] = Math.Round(reqRate, 2),
                    },
                    ["modules"] = App.Scheduler.ModulesInfo(),
                };
            }
        }
    }
}
