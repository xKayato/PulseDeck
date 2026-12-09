using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using PulseDeck.Core;

namespace PulseDeck.Sensors
{
    /// <summary>Température, fréquences et ventilateur du GPU via les données de performance que le pilote
    /// expose à Windows (D3DKMTQueryAdapterInfo, WDDM 2.4+) : la même source que le Gestionnaire des tâches.
    /// Tous fabricants (AMD, Intel, NVIDIA), user-mode, sans logiciel tiers. La consommation n'y est donnée
    /// qu'en pourcentage d'une limite inconnue : elle n'est donc pas convertie en watts.</summary>
    public sealed class D3dkmtProvider : SensorProvider
    {
        public override string Name => "d3dkmt";
        public override string Label => "GPU (Windows, comme le Gestionnaire des tâches)";
        private const string Src = "Windows";

        // KMTQUERYADAPTERINFOTYPE (d3dkmthk.h)
        private const int KMTQAITYPE_NODEMETADATA = 25, KMTQAITYPE_NODEPERFDATA = 61, KMTQAITYPE_ADAPTERPERFDATA = 62;
        private const int DXGK_ENGINE_TYPE_3D = 1;
        private const int PerfDataSize = 64, NodePerfSize = 56, NodeMetaSize = 80;

        [StructLayout(LayoutKind.Sequential)] private struct LUID { public uint Low; public int High; }
        [StructLayout(LayoutKind.Sequential)] private struct OPENADAPTERFROMLUID { public LUID AdapterLuid; public uint hAdapter; }
        [StructLayout(LayoutKind.Sequential)] private struct QUERYADAPTERINFO { public uint hAdapter; public int Type; public IntPtr pPrivateDriverData; public uint PrivateDriverDataSize; }
        [StructLayout(LayoutKind.Sequential)] private struct CLOSEADAPTER { public uint hAdapter; }

        [DllImport("gdi32.dll")] private static extern int D3DKMTOpenAdapterFromLuid(ref OPENADAPTERFROMLUID open);
        [DllImport("gdi32.dll")] private static extern int D3DKMTQueryAdapterInfo(ref QUERYADAPTERINFO query);
        [DllImport("gdi32.dll")] private static extern int D3DKMTCloseAdapter(ref CLOSEADAPTER close);

        private sealed class Target
        {
            public int Index;      // position dans la trame
            public uint Handle;
            public int Node3D;     // nœud du moteur 3D (fréquence du GPU)
            public Values Last;    // dernière lecture
        }

        private readonly List<Target> _targets = new List<Target>();
        private IntPtr _buf = IntPtr.Zero;

        public override void Open(SensorContext ctx)
        {
            _buf = Marshal.AllocHGlobal(256);
            for (int i = 0; i < ctx.Gpus.Count; i++)
            {
                if (!TryParseLuid(ctx.Gpus[i].Luid, out var luid)) continue;
                var open = new OPENADAPTERFROMLUID { AdapterLuid = luid };
                if (D3DKMTOpenAdapterFromLuid(ref open) != 0) continue;
                var t = new Target { Index = i, Handle = open.hAdapter, Node3D = Find3DNode(open.hAdapter) };
                // Adaptateur sans données de performance (pilote trop ancien, adaptateur virtuel) : ignoré
                if (Query(t.Handle, KMTQAITYPE_ADAPTERPERFDATA, PerfDataSize, 0) != 0 && Query(t.Handle, KMTQAITYPE_NODEPERFDATA, NodePerfSize, t.Node3D) != 0)
                {
                    Close(t.Handle);
                    continue;
                }
                _targets.Add(t);
            }
            if (_targets.Count == 0) throw new InvalidOperationException("données de performance GPU indisponibles (pilote WDDM 2.4+ requis)");
            Detail = $"{_targets.Count} GPU";
        }

        public override void Close()
        {
            foreach (var t in _targets) Close(t.Handle);
            _targets.Clear();
            if (_buf != IntPtr.Zero) Marshal.FreeHGlobal(_buf);
            _buf = IntPtr.Zero;
        }

        public override bool IsNeeded(SensorFrame f)
        {
            foreach (var g in f.Gpus)
                if (g.Temp == null || g.ClockMhz == null || g.MemClockMhz == null || (g.FanPct == null && g.FanRpm == null)) return true;
            return false;
        }

        private int _tick;

        /// <summary>Le pilote répond en ~0,5 ms par requête : le GPU sélectionné est lu chaque seconde, les autres
        /// toutes les 5 s (dernière valeur réutilisée entre-temps).</summary>
        public override void Poll(SensorFrame f)
        {
            _tick++;
            foreach (var t in _targets)
            {
                if (t.Index >= f.Gpus.Count) continue;
                var g = f.Gpus[t.Index];
                bool selected = g.Device.Id == f.SelectedGpuId;
                if (selected || t.Last == null || _tick % 5 == 0) t.Last = Read(t, g.Device.Integrated);
                var v = t.Last;
                if (v.Temp.HasValue) SensorFrame.Fill(ref g.Temp, v.Temp, g.Src, "temp", Src);
                if (v.MemMhz.HasValue) SensorFrame.Fill(ref g.MemClockMhz, v.MemMhz, g.Src, "mem_clock", Src);
                if (v.FanRpm.HasValue) SensorFrame.Fill(ref g.FanRpm, v.FanRpm, g.Src, "fan_rpm", Src);
                if (v.ClockMhz.HasValue) SensorFrame.Fill(ref g.ClockMhz, v.ClockMhz, g.Src, "clock", Src);
            }
        }

        private sealed class Values { public double? Temp, MemMhz, FanRpm, ClockMhz; }

        private Values Read(Target t, bool integrated)
        {
            var v = new Values();
            if (Query(t.Handle, KMTQAITYPE_ADAPTERPERFDATA, PerfDataSize, 0) == 0)
            {
                // D3DKMT_ADAPTER_PERFDATA : fréquence mémoire (Hz) à +8, ventilateur (tr/min) à +48, température (dixièmes de °C) à +56
                long memHz = Marshal.ReadInt64(_buf, 8);
                int fanRpm = Marshal.ReadInt32(_buf, 48);
                int deci = Marshal.ReadInt32(_buf, 56);
                if (deci > 0 && deci < 1500) v.Temp = deci / 10.0;
                if (memHz > 0 && memHz < 50_000_000_000L) v.MemMhz = memHz / 1e6;
                // 0 tr/min est une vraie valeur (ventilateurs arrêtés au repos), si le pilote publie les mesures ;
                // un iGPU n'a pas de ventilateur : jamais de « 0 tr/min » trompeur
                if (!integrated && fanRpm >= 0 && fanRpm < 20000 && (fanRpm > 0 || deci > 0)) v.FanRpm = fanRpm;
            }
            if (Query(t.Handle, KMTQAITYPE_NODEPERFDATA, NodePerfSize, t.Node3D) == 0)
            {
                long hz = Marshal.ReadInt64(_buf, 8); // D3DKMT_NODE_PERFDATA.Frequency
                if (hz > 0 && hz < 10_000_000_000L) v.ClockMhz = hz / 1e6;
            }
            return v;
        }

        /// <summary>Nœud du moteur 3D (métadonnées des nœuds) ; 0 par défaut.</summary>
        private int Find3DNode(uint handle)
        {
            for (int node = 0; node < 16; node++)
            {
                if (Query(handle, KMTQAITYPE_NODEMETADATA, NodeMetaSize, node) != 0) break;
                if (Marshal.ReadInt32(_buf, 4) == DXGK_ENGINE_TYPE_3D) return node; // DXGK_NODEMETADATA.EngineType
            }
            return 0;
        }

        /// <summary>Requête dans le tampon partagé ; le premier entier d'entrée est le numéro de nœud.</summary>
        private int Query(uint handle, int type, int size, int node)
        {
            for (int k = 0; k < size; k++) Marshal.WriteByte(_buf, k, 0);
            Marshal.WriteInt32(_buf, 0, node);
            var q = new QUERYADAPTERINFO { hAdapter = handle, Type = type, pPrivateDriverData = _buf, PrivateDriverDataSize = (uint)size };
            return D3DKMTQueryAdapterInfo(ref q);
        }

        private static void Close(uint handle)
        {
            var c = new CLOSEADAPTER { hAdapter = handle };
            D3DKMTCloseAdapter(ref c);
        }

        /// <summary>« luid_0xHHHHHHHH_0xLLLLLLLL » → LUID.</summary>
        private static bool TryParseLuid(string s, out LUID luid)
        {
            luid = default;
            if (s == null || !s.StartsWith("luid_0x") || s.Length != 26 || s.Substring(15, 3) != "_0x") return false;
            if (!uint.TryParse(s.Substring(7, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint high)) return false;
            if (!uint.TryParse(s.Substring(18, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint low)) return false;
            luid = new LUID { Low = low, High = (int)high };
            return true;
        }
    }
}
