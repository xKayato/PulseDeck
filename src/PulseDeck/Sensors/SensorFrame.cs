using System;
using System.Collections.Generic;
using System.Linq;
using PulseDeck.Core;

namespace PulseDeck.Sensors
{
    /// <summary>Valeurs d'un instant. Chaque champ n'est rempli que par la PREMIÈRE source qui le fournit
    /// (ordre de priorité des fournisseurs) ; null = inconnu, affiché "--".</summary>
    public sealed class SensorFrame
    {
        public sealed class Cpu
        {
            public string Name;
            public int Cores, Threads;
            public double? Load, Temp, ClockMhz, PowerW;
            public readonly Dictionary<string, string> Src = new Dictionary<string, string>();
        }

        public sealed class Ram
        {
            public double? UsedGb, TotalGb, Pct, SpeedMts;
            public readonly Dictionary<string, string> Src = new Dictionary<string, string>();
        }

        public sealed class Gpu
        {
            public GpuDevice Device;
            public double? Load, Temp, ClockMhz, MemClockMhz, VramUsedMb, VramTotalMb, PowerW, FanPct;
            public readonly Dictionary<string, string> Src = new Dictionary<string, string>();

            public bool MissingAny => Load == null || Temp == null || ClockMhz == null || VramUsedMb == null || PowerW == null || FanPct == null;
            public bool MissingBasic => Load == null || VramUsedMb == null;
        }

        public sealed class Fps
        {
            public double? Avg, Low1, Low01, FrameTimeMs;
            public string Src, App;
        }

        public readonly Cpu CpuData = new Cpu();
        public readonly Ram RamData = new Ram();
        public readonly List<Gpu> Gpus;
        public readonly Fps FpsData = new Fps();
        public string SelectedGpuId;
        /// <summary>Un écran affiche des FPS (sinon le module PresentMon reste arrêté).</summary>
        public bool FpsWanted;

        public SensorFrame(IEnumerable<GpuDevice> devices)
        {
            Gpus = devices.Select(d => new Gpu { Device = d, VramTotalMb = d.DedicatedMb > 0 ? Math.Round(d.DedicatedMb) : (double?)null }).ToList();
        }

        public Gpu Selected => Gpus.FirstOrDefault(g => g.Device.Id == SelectedGpuId) ?? Gpus.FirstOrDefault();

        /// <summary>Remplit le champ s'il est vide et mémorise la source.</summary>
        public static void Fill(ref double? field, double? value, Dictionary<string, string> src, string key, string source)
        {
            if (field != null || value == null || double.IsNaN(value.Value) || double.IsInfinity(value.Value)) return;
            field = value;
            src[key] = source;
        }

        public static void FillFps(SensorFrame f, ref double? field, double? value, string source)
        {
            if (field != null || value == null || double.IsNaN(value.Value) || value <= 0) return;
            field = value;
            f.FpsData.Src = f.FpsData.Src ?? source;
        }

        private static object R(double? v, int digits = 1) => v.HasValue ? (object)Math.Round(v.Value, digits) : null;

        private static JObj SrcJson(Dictionary<string, string> src)
        {
            var o = new JObj();
            foreach (var kv in src) o[kv.Key] = kv.Value;
            return o;
        }

        public JObj ToJson()
        {
            var gpus = new List<object>();
            foreach (var g in Gpus)
            {
                double? vramPct = g.VramUsedMb.HasValue && g.VramTotalMb > 0 ? g.VramUsedMb / g.VramTotalMb * 100 : null;
                gpus.Add(new JObj
                {
                    ["id"] = g.Device.Id,
                    ["name"] = g.Device.Name,
                    ["vendor"] = g.Device.Vendor,
                    ["integrated"] = g.Device.Integrated,
                    ["load"] = R(g.Load),
                    ["temp"] = R(g.Temp),
                    ["clock_mhz"] = R(g.ClockMhz, 0),
                    ["mem_clock_mhz"] = R(g.MemClockMhz, 0),
                    ["vram_used_mb"] = R(g.VramUsedMb, 0),
                    ["vram_total_mb"] = R(g.VramTotalMb, 0),
                    ["vram_pct"] = R(vramPct),
                    ["power_w"] = R(g.PowerW),
                    ["fan_pct"] = R(g.FanPct, 0),
                    ["src"] = SrcJson(g.Src),
                });
            }
            return new JObj
            {
                ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ["cpu"] = new JObj
                {
                    ["name"] = CpuData.Name,
                    ["cores"] = (long)CpuData.Cores,
                    ["threads"] = (long)CpuData.Threads,
                    ["load"] = R(CpuData.Load),
                    ["temp"] = R(CpuData.Temp),
                    ["clock_mhz"] = R(CpuData.ClockMhz, 0),
                    ["power_w"] = R(CpuData.PowerW),
                    ["src"] = SrcJson(CpuData.Src),
                },
                ["ram"] = new JObj
                {
                    ["used_gb"] = R(RamData.UsedGb, 2),
                    ["total_gb"] = R(RamData.TotalGb, 2),
                    ["pct"] = R(RamData.Pct),
                    ["speed_mts"] = R(RamData.SpeedMts, 0),
                    ["src"] = SrcJson(RamData.Src),
                },
                ["gpus"] = gpus,
                ["gpu"] = Selected?.Device.Id,
                ["fps"] = new JObj
                {
                    ["avg"] = R(FpsData.Avg, 0),
                    ["low1"] = R(FpsData.Low1, 0),
                    ["low01"] = R(FpsData.Low01, 0),
                    ["frametime_ms"] = R(FpsData.FrameTimeMs, 2),
                    ["src"] = FpsData.Src,
                    ["app"] = FpsData.App,
                },
            };
        }
    }
}
