using System;
using System.Runtime.InteropServices;
using PulseDeck.Native;

namespace PulseDeck.Sensors
{
    /// <summary>Système (uptime, batterie, processus/threads/handles) et charge par cœur.
    /// Appels natifs très légers, faits uniquement si un écran les affiche (topics « sys » / « cores »).</summary>
    public sealed class SystemProvider : SensorProvider
    {
        public override string Name => "system";
        public override string Label => "Système et cœurs CPU";

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
            public int BatteryLifeTime, BatteryFullLifeTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PERFORMANCE_INFORMATION
        {
            public uint cb;
            public UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
            public uint HandleCount, ProcessCount, ThreadCount;
        }

        // SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION : IdleTime, KernelTime (inclut idle), UserTime, DpcTime, InterruptTime, InterruptCount
        private const int SystemProcessorPerformanceInformation = 8;
        private const int ProcEntrySize = 48;

        [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);
        [DllImport("kernel32.dll")] private static extern ulong GetTickCount64();
        [DllImport("psapi.dll")] private static extern bool GetPerformanceInfo(ref PERFORMANCE_INFORMATION info, uint size);

        private IntPtr _buf = IntPtr.Zero;
        private int _bufSize;
        private long[] _lastIdle, _lastTotal;

        public override bool IsNeeded(SensorFrame f) => f.Wanted.Contains("sys") || f.Wanted.Contains("cores");

        public override void Open(SensorContext ctx)
        {
            _bufSize = Environment.ProcessorCount * ProcEntrySize;
            _buf = Marshal.AllocHGlobal(_bufSize);
            _lastIdle = _lastTotal = null;
        }

        public override void Close()
        {
            if (_buf != IntPtr.Zero) Marshal.FreeHGlobal(_buf);
            _buf = IntPtr.Zero;
        }

        public override void Poll(SensorFrame f)
        {
            if (f.Wanted.Contains("sys")) PollSys(f);
            if (f.Wanted.Contains("cores")) PollCores(f);
        }

        private static void PollSys(SensorFrame f)
        {
            f.SysData.UptimeS = GetTickCount64() / 1000.0;
            if (GetSystemPowerStatus(out var ps) && ps.BatteryFlag != 128 && ps.BatteryFlag != 255 && ps.BatteryLifePercent <= 100)
            {
                f.SysData.BatteryPct = ps.BatteryLifePercent;
                f.SysData.Charging = ps.ACLineStatus == 1;
            }
            var pi = new PERFORMANCE_INFORMATION { cb = (uint)Marshal.SizeOf(typeof(PERFORMANCE_INFORMATION)) };
            if (GetPerformanceInfo(ref pi, pi.cb))
            {
                f.SysData.Processes = pi.ProcessCount;
                f.SysData.Threads = pi.ThreadCount;
                f.SysData.Handles = pi.HandleCount;
            }
        }

        private void PollCores(SensorFrame f)
        {
            if (Win32.NtQuerySystemInformation(SystemProcessorPerformanceInformation, _buf, _bufSize, out int len) != 0) return;
            int n = len / ProcEntrySize;
            if (n <= 0) return;
            var idle = new long[n];
            var total = new long[n];
            for (int i = 0; i < n; i++)
            {
                IntPtr p = _buf + i * ProcEntrySize;
                idle[i] = Marshal.ReadInt64(p, 0);
                total[i] = Marshal.ReadInt64(p, 8) + Marshal.ReadInt64(p, 16);
            }
            if (_lastIdle != null && _lastIdle.Length == n)
            {
                var loads = new double[n];
                for (int i = 0; i < n; i++)
                {
                    long dt = total[i] - _lastTotal[i];
                    loads[i] = dt > 0 ? Math.Max(0, Math.Min(100, 100.0 * (1 - (double)(idle[i] - _lastIdle[i]) / dt))) : 0;
                }
                f.CoreLoads = loads;
            }
            _lastIdle = idle;
            _lastTotal = total;
        }
    }
}
