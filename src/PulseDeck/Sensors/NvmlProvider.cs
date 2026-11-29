using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using PulseDeck.Native;

namespace PulseDeck.Sensors
{
    /// <summary>NVIDIA NVML (nvml.dll installé avec le pilote) : bibliothèque officielle user-mode.</summary>
    public sealed class NvmlProvider : SensorProvider
    {
        public override string Name => "nvml";
        public override string Label => "NVIDIA NVML";
        private const string Src = "NVML";

        private readonly List<KeyValuePair<IntPtr, int>> _devices = new List<KeyValuePair<IntPtr, int>>(); // handle -> index frame
        private static bool _loaded;

        public override void Open(SensorContext ctx)
        {
            if (!ctx.Gpus.Exists(g => g.VendorId == GpuEnumerator.VendorNvidia))
                throw new InvalidOperationException("aucun GPU NVIDIA");
            EnsureLoaded();
            Check(nvmlInit_v2(), "nvmlInit");
            _devices.Clear();
            Check(nvmlDeviceGetCount_v2(out uint count), "nvmlDeviceGetCount");
            var used = new HashSet<int>();
            for (uint i = 0; i < count; i++)
            {
                if (nvmlDeviceGetHandleByIndex_v2(i, out IntPtr dev) != 0) continue;
                if (nvmlDeviceGetPciInfo_v3(dev, out var pci) != 0) continue;
                uint vendor = pci.pciDeviceId & 0xFFFF, device = pci.pciDeviceId >> 16;
                for (int k = 0; k < ctx.Gpus.Count; k++)
                {
                    if (used.Contains(k) || !ctx.Gpus[k].Matches(vendor, device, pci.pciSubSystemId)) continue;
                    used.Add(k);
                    _devices.Add(new KeyValuePair<IntPtr, int>(dev, k));
                    break;
                }
            }
            if (_devices.Count == 0)
            {
                nvmlShutdown();
                throw new InvalidOperationException("aucun GPU NVML associé");
            }
            Detail = $"{_devices.Count} GPU";
        }

        private static void EnsureLoaded()
        {
            if (_loaded) return;
            var candidates = new[]
            {
                Path.Combine(Environment.SystemDirectory, "nvml.dll"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvml.dll"),
            };
            foreach (var c in candidates)
            {
                if (File.Exists(c) && Win32.LoadLibraryEx(c, IntPtr.Zero, 0) != IntPtr.Zero) { _loaded = true; return; }
            }
            throw new InvalidOperationException("nvml.dll introuvable (pilote NVIDIA absent)");
        }

        private static void Check(int rc, string fn)
        {
            if (rc != 0) throw new InvalidOperationException($"{fn} : code NVML {rc}");
        }

        /// <summary>Évalué AVANT ouverture : NVML n'est chargé que si le GPU affiché est NVIDIA
        /// et qu'une source plus légère (Afterburner) n'a pas tout fourni.</summary>
        public override bool IsNeeded(SensorFrame f)
        {
            var g = f.Selected;
            return g != null && g.Device.VendorId == GpuEnumerator.VendorNvidia && g.MissingAny;
        }

        public override void Close()
        {
            if (_devices.Count > 0 || _loaded)
            {
                try { nvmlShutdown(); } catch (DllNotFoundException) { }
            }
            _devices.Clear();
        }

        public override void Poll(SensorFrame f)
        {
            foreach (var d in _devices)
            {
                var g = f.Gpus[d.Value];
                if (g != f.Selected) continue; // seul le GPU affiché est interrogé
                IntPtr h = d.Key;
                if (g.Temp == null && nvmlDeviceGetTemperature(h, 0, out uint t) == 0)
                    SensorFrame.Fill(ref g.Temp, t, g.Src, "temp", Src);
                if (g.Load == null && nvmlDeviceGetUtilizationRates(h, out var u) == 0)
                    SensorFrame.Fill(ref g.Load, u.gpu, g.Src, "load", Src);
                if (g.ClockMhz == null && nvmlDeviceGetClockInfo(h, 0, out uint clk) == 0)
                    SensorFrame.Fill(ref g.ClockMhz, clk, g.Src, "clock", Src);
                if (g.MemClockMhz == null && nvmlDeviceGetClockInfo(h, 2, out uint mclk) == 0)
                    SensorFrame.Fill(ref g.MemClockMhz, mclk, g.Src, "mem_clock", Src);
                if (g.VramUsedMb == null && nvmlDeviceGetMemoryInfo(h, out var mem) == 0)
                {
                    SensorFrame.Fill(ref g.VramUsedMb, mem.used / 1048576.0, g.Src, "vram", Src);
                    if (mem.total > 0) g.VramTotalMb = Math.Round(mem.total / 1048576.0);
                }
                if (g.PowerW == null && nvmlDeviceGetPowerUsage(h, out uint mw) == 0)
                    SensorFrame.Fill(ref g.PowerW, mw / 1000.0, g.Src, "power", Src);
                if (g.FanPct == null && nvmlDeviceGetFanSpeed(h, out uint fan) == 0)
                    SensorFrame.Fill(ref g.FanPct, fan, g.Src, "fan", Src);
            }
        }

        // ------------------------------------------------------------------ interop
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private struct nvmlPciInfo_t
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] busIdLegacy;
            public uint domain, bus, device, pciDeviceId, pciSubSystemId;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] busId;
        }

        [StructLayout(LayoutKind.Sequential)] private struct nvmlUtilization_t { public uint gpu, memory; }
        [StructLayout(LayoutKind.Sequential)] private struct nvmlMemory_t { public ulong total, free, used; }

        [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
        [DllImport("nvml.dll")] private static extern int nvmlShutdown();
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetCount_v2(out uint count);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPciInfo_v3(IntPtr device, out nvmlPciInfo_t pci);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temp);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out nvmlUtilization_t util);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetClockInfo(IntPtr device, int type, out uint mhz);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out nvmlMemory_t mem);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);
    }
}
