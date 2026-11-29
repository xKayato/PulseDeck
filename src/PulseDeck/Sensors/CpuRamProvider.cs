using System;
using PulseDeck.Native;

namespace PulseDeck.Sensors
{
    /// <summary>CPU (charge, fréquence réelle) et RAM via les API natives Windows.
    /// Fréquence = fréquence nominale × "% Processor Performance" (méthode du Gestionnaire des tâches).</summary>
    public sealed class CpuRamProvider : SensorProvider
    {
        public override string Name => "cpu_ram";
        public override string Label => "CPU / RAM (Windows)";
        private const string Src = "Windows";

        private ulong _lastIdle, _lastTotal;
        private PdhQuery _pdh;
        private IntPtr _perf, _freq;
        private SensorContext _ctx;

        public override void Open(SensorContext ctx)
        {
            _ctx = ctx;
            _lastIdle = _lastTotal = 0;
            try
            {
                _pdh = new PdhQuery();
                _perf = _pdh.Add(@"\Processor Information(_Total)\% Processor Performance");
                _freq = _pdh.Add(@"\Processor Information(_Total)\Processor Frequency");
                _pdh.Collect();
            }
            catch (InvalidOperationException)
            {
                _pdh?.Dispose();
                _pdh = null; // fréquence indisponible, charge/RAM restent fournies
            }
        }

        public override void Close()
        {
            _pdh?.Dispose();
            _pdh = null;
        }

        public override void Poll(SensorFrame f)
        {
            var cpu = f.CpuData;
            cpu.Name = _ctx.Static.CpuName;
            cpu.Cores = _ctx.Static.CpuCores;
            cpu.Threads = _ctx.Static.CpuThreads;

            if (Win32.GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
            {
                ulong idle = idleFt.Value, total = kernelFt.Value + userFt.Value; // kernel inclut idle
                if (_lastTotal != 0 && total > _lastTotal)
                {
                    double load = 100.0 * (1.0 - (double)(idle - _lastIdle) / (total - _lastTotal));
                    SensorFrame.Fill(ref cpu.Load, Math.Max(0, Math.Min(100, load)), cpu.Src, "load", Src);
                }
                _lastIdle = idle;
                _lastTotal = total;
            }

            if (_pdh != null && _pdh.Collect())
            {
                double? perf = _pdh.Value(_perf);
                double? baseMhz = _pdh.Value(_freq) ?? _ctx.Static.CpuBaseMhz;
                if (perf.HasValue && baseMhz.HasValue)
                    SensorFrame.Fill(ref cpu.ClockMhz, baseMhz * perf / 100.0, cpu.Src, "clock", Src);
            }

            var mem = new Win32.MEMORYSTATUSEX { Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(Win32.MEMORYSTATUSEX)) };
            if (Win32.GlobalMemoryStatusEx(ref mem) && mem.TotalPhys > 0)
            {
                var ram = f.RamData;
                double total = mem.TotalPhys / 1073741824.0;
                double used = (mem.TotalPhys - mem.AvailPhys) / 1073741824.0;
                SensorFrame.Fill(ref ram.TotalGb, total, ram.Src, "total", Src);
                SensorFrame.Fill(ref ram.UsedGb, used, ram.Src, "used", Src);
                SensorFrame.Fill(ref ram.Pct, used / total * 100.0, ram.Src, "pct", Src);
            }
            SensorFrame.Fill(ref f.RamData.SpeedMts, _ctx.Static.RamSpeedMts, f.RamData.Src, "speed", "SMBIOS");
        }
    }
}
