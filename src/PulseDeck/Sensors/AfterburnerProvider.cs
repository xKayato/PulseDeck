using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Text.RegularExpressions;

namespace PulseDeck.Sensors
{
    /// <summary>Lecture SEULE de la mémoire partagée MSI Afterburner ("MAHMSharedMemory").
    /// L'en-tête est lu d'abord pour calculer la taille réelle :
    /// header_size + num_entries × entry_size + num_gpu × gpu_entry_size.</summary>
    public sealed class AfterburnerProvider : SensorProvider
    {
        public override string Name => "afterburner";
        public override string Label => "MSI Afterburner";
        private const string Src = "Afterburner";
        private const string MapName = "MAHMSharedMemory";
        private const uint Signature = 0x4D41484D; // 'MAHM'
        private const int HeaderMin = 32;
        private const int MaxPath = 260;
        // Offsets dans MAHM_SHARED_MEMORY_ENTRY
        private const int OffData = 5 * MaxPath, OffGpu = OffData + 16, OffSrcId = OffData + 20, EntryV2Size = OffData + 24;

        // Identifiants de sources (MAHMSharedMemory.h)
        private const uint SrcGpuTemp = 0x00, SrcFanSpeed = 0x10, SrcCoreClock = 0x20, SrcMemClock = 0x22,
            SrcGpuUsage = 0x30, SrcMemUsageMb = 0x31, /* 0x32 = FB usage en % */ SrcFramerate = 0x50, SrcFrametime = 0x51,
            SrcFramerate1Low = 0x55, SrcFramerate01Low = 0x56, SrcGpuPower = 0x61,
            SrcCpuTemp = 0x80, SrcCpuUsage = 0x90, SrcCpuClock = 0xA0;

        private MemoryMappedFile _mmf;
        private MemoryMappedViewAccessor _view;
        private long _mappedSize;
        private int _headerSize, _numEntries, _entrySize, _numGpu, _gpuEntrySize;
        private Entry[] _entries = new Entry[0];
        private int[] _gpuMap = new int[0]; // index GPU Afterburner -> index dans SensorFrame.Gpus (-1 si inconnu)
        private int _pollsSinceRefresh;
        private SensorContext _ctx;

        private struct Entry
        {
            public uint SrcId, Gpu;
            public string Name;
            public bool CpuPackageTemp, CpuCoreTemp, CpuPower;
        }

        private static readonly Regex CoreTemp = new Regex(@"^CPU\d+ temperature$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public override void Open(SensorContext ctx)
        {
            _ctx = ctx;
            try { _mmf = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read); }
            catch (FileNotFoundException) { throw new InvalidOperationException("Afterburner non lancé"); }

            // 1) en-tête seul
            using (var head = _mmf.CreateViewAccessor(0, HeaderMin, MemoryMappedFileAccess.Read))
                ReadHeader(head);
            // 2) vue exacte
            MapFull();
            RefreshLayout();
            Detail = $"{_numEntries} capteurs, {_numGpu} GPU";
            if (Core.Log.Level == Core.LogLevel.Debug)
            {
                for (int i = 0; i < _entries.Length; i++)
                {
                    long off = _headerSize + (long)i * _entrySize;
                    Core.Log.Debug($"MAHM[{i}] src=0x{_entries[i].SrcId:X2} gpu={(int)_entries[i].Gpu} '{_entries[i].Name}' unité='{ReadAnsi(off + MaxPath, MaxPath)}' = {_view.ReadSingle(off + OffData)}");
                }
            }
        }

        private void ReadHeader(MemoryMappedViewAccessor a)
        {
            uint sig = a.ReadUInt32(0);
            if (sig == 0xDEAD) throw new InvalidOperationException("Afterburner en cours d'arrêt");
            if (sig != Signature) throw new InvalidOperationException($"signature MAHM invalide (0x{sig:X8})");
            _headerSize = a.ReadInt32(8);
            _numEntries = a.ReadInt32(12);
            _entrySize = a.ReadInt32(16);
            uint version = a.ReadUInt32(4);
            if (version >= 0x00020000)
            {
                _numGpu = a.ReadInt32(24);
                _gpuEntrySize = a.ReadInt32(28);
            }
            else { _numGpu = 0; _gpuEntrySize = 0; }
            if (_headerSize < 24 || _entrySize < OffData + 16 || _numEntries < 0 || _numEntries > 4096 || _numGpu < 0 || _numGpu > 64)
                throw new InvalidOperationException("en-tête MAHM incohérent");
        }

        private long RequiredSize => (long)_headerSize + (long)_numEntries * _entrySize + (long)_numGpu * _gpuEntrySize;

        private void MapFull()
        {
            _view?.Dispose();
            _mappedSize = RequiredSize;
            _view = _mmf.CreateViewAccessor(0, _mappedSize, MemoryMappedFileAccess.Read);
        }

        private string ReadAnsi(long offset, int max)
        {
            var bytes = new byte[max];
            _view.ReadArray(offset, bytes, 0, max);
            int n = Array.IndexOf(bytes, (byte)0);
            return Encoding.Default.GetString(bytes, 0, n < 0 ? max : n).Trim();
        }

        /// <summary>Relit les métadonnées (noms, GPU) : au démarrage puis toutes les 30 lectures.</summary>
        private void RefreshLayout()
        {
            _pollsSinceRefresh = 0;
            bool v2 = _entrySize >= EntryV2Size;
            var entries = new Entry[_numEntries];
            for (int i = 0; i < _numEntries; i++)
            {
                long off = _headerSize + (long)i * _entrySize;
                string name = ReadAnsi(off, MaxPath);
                var e = new Entry
                {
                    Name = name,
                    Gpu = v2 ? _view.ReadUInt32(off + OffGpu) : uint.MaxValue,
                    SrcId = v2 ? _view.ReadUInt32(off + OffSrcId) : uint.MaxValue,
                };
                e.CpuPackageTemp = string.Equals(name, "CPU temperature", StringComparison.OrdinalIgnoreCase);
                e.CpuCoreTemp = CoreTemp.IsMatch(name);
                e.CpuPower = string.Equals(name, "CPU power", StringComparison.OrdinalIgnoreCase);
                entries[i] = e;
            }
            _entries = entries;

            // GPU Afterburner -> GPU DXGI via VEN/DEV/SUBSYS
            var map = new int[_numGpu];
            var used = new HashSet<int>();
            long gpuBase = _headerSize + (long)_numEntries * _entrySize;
            for (int g = 0; g < _numGpu; g++)
            {
                map[g] = -1;
                string id = ReadAnsi(gpuBase + (long)g * _gpuEntrySize, MaxPath).ToUpperInvariant();
                uint ven = Hex(id, "VEN_"), dev = Hex(id, "DEV_"), sub = Hex(id, "SUBSYS_");
                for (int k = 0; k < _ctx.Gpus.Count; k++)
                {
                    if (used.Contains(k) || !_ctx.Gpus[k].Matches(ven, dev, sub)) continue;
                    map[g] = k;
                    used.Add(k);
                    break;
                }
            }
            _gpuMap = map;
        }

        private static uint Hex(string s, string key)
        {
            int i = s.IndexOf(key, StringComparison.Ordinal);
            if (i < 0) return 0;
            i += key.Length;
            int j = i;
            while (j < s.Length && Uri.IsHexDigit(s[j])) j++;
            return j > i ? Convert.ToUInt32(s.Substring(i, j - i), 16) : 0;
        }

        public override void Close()
        {
            _view?.Dispose();
            _mmf?.Dispose();
            _view = null;
            _mmf = null;
        }

        public override void Poll(SensorFrame f)
        {
            // L'en-tête peut changer (Afterburner relancé / capteurs ajoutés)
            int oldEntries = _numEntries, oldGpu = _numGpu;
            ReadHeader(_view);
            if (RequiredSize > _mappedSize) MapFull();
            if (_numEntries != oldEntries || _numGpu != oldGpu || ++_pollsSinceRefresh >= 30) RefreshLayout();

            double? cpuPkg = null, cpuCoreMax = null, cpuPower = null;
            for (int i = 0; i < _entries.Length; i++)
            {
                var e = _entries[i];
                float raw = _view.ReadSingle(_headerSize + (long)i * _entrySize + OffData);
                if (float.IsNaN(raw) || raw >= 3.0e38f || raw <= -3.0e38f) continue; // FLT_MAX = invalide
                double v = raw;

                if (e.CpuPackageTemp) { cpuPkg = v; continue; }
                if (e.CpuCoreTemp) { cpuCoreMax = Math.Max(cpuCoreMax ?? double.MinValue, v); continue; }
                if (e.CpuPower) { cpuPower = v; continue; }

                switch (e.SrcId)
                {
                    case SrcFramerate: SensorFrame.FillFps(f, ref f.FpsData.Avg, v, Src); continue;
                    case SrcFrametime: SensorFrame.FillFps(f, ref f.FpsData.FrameTimeMs, v, Src); continue;
                    case SrcFramerate1Low: SensorFrame.FillFps(f, ref f.FpsData.Low1, v, Src); continue;
                    case SrcFramerate01Low: SensorFrame.FillFps(f, ref f.FpsData.Low01, v, Src); continue;
                    case SrcCpuUsage: case SrcCpuClock: case SrcCpuTemp: continue; // CPU : déjà traité / source native
                }

                if (e.Gpu >= (uint)_gpuMap.Length || _gpuMap[e.Gpu] < 0) continue;
                var gpu = f.Gpus[_gpuMap[e.Gpu]];
                switch (e.SrcId)
                {
                    case SrcGpuTemp: SensorFrame.Fill(ref gpu.Temp, v, gpu.Src, "temp", Src); break;
                    case SrcGpuUsage: SensorFrame.Fill(ref gpu.Load, v, gpu.Src, "load", Src); break;
                    case SrcCoreClock: SensorFrame.Fill(ref gpu.ClockMhz, v, gpu.Src, "clock", Src); break;
                    case SrcMemClock: SensorFrame.Fill(ref gpu.MemClockMhz, v, gpu.Src, "mem_clock", Src); break;
                    case SrcMemUsageMb: SensorFrame.Fill(ref gpu.VramUsedMb, v, gpu.Src, "vram", Src); break;
                    case SrcGpuPower: SensorFrame.Fill(ref gpu.PowerW, v, gpu.Src, "power", Src); break;
                    case SrcFanSpeed: SensorFrame.Fill(ref gpu.FanPct, v, gpu.Src, "fan", Src); break;
                }
            }
            var cpu = f.CpuData;
            SensorFrame.Fill(ref cpu.Temp, cpuPkg ?? cpuCoreMax, cpu.Src, "temp", Src);
            SensorFrame.Fill(ref cpu.PowerW, cpuPower, cpu.Src, "power", Src);
        }
    }
}
