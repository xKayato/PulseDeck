using System;
using System.Collections.Generic;
using PulseDeck.Native;

namespace PulseDeck.Sensors
{
    /// <summary>Compteurs GPU universels de Windows (tous fabricants : NVIDIA, AMD, Intel) :
    /// utilisation (méthode du Gestionnaire des tâches) et VRAM dédiée utilisée.
    /// Interrogé UNIQUEMENT si une source plus riche n'a pas fourni ces valeurs.</summary>
    public sealed class PdhGpuProvider : SensorProvider
    {
        public override string Name => "pdh_gpu";
        public override string Label => "Compteurs GPU Windows";
        private const string Src = "Windows";

        private PdhQuery _pdh;
        private IntPtr _engine, _memory;
        private SensorContext _ctx;
        private readonly Dictionary<string, double> _engineSums = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, double> _maxByLuid = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, double> _dedicated = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        public override void Open(SensorContext ctx)
        {
            _ctx = ctx;
            _pdh = new PdhQuery();
            try
            {
                _engine = _pdh.Add(@"\GPU Engine(*)\Utilization Percentage");
                _memory = _pdh.Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
            }
            catch
            {
                _pdh.Dispose();
                _pdh = null;
                throw;
            }
            _pdh.Collect(); // amorce (compteur de taux)
        }

        public override void Close()
        {
            _pdh?.Dispose();
            _pdh = null;
        }

        /// <summary>Évalué AVANT ouverture : seulement si le GPU affiché n'a pas charge/VRAM.</summary>
        public override bool IsNeeded(SensorFrame f) => f.Selected != null && f.Selected.MissingBasic;

        /// <summary>"pid_1234_luid_0x00000000_0x0000D1A3_phys_0_eng_3_engtype_3D" -> luid, moteur.</summary>
        internal static bool ParseEngine(string instance, out string luid, out string engine)
        {
            luid = engine = null;
            int l = instance.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
            int p = instance.IndexOf("_phys_", StringComparison.OrdinalIgnoreCase);
            int t = instance.IndexOf("_engtype_", StringComparison.OrdinalIgnoreCase);
            if (l < 0 || p < l || t < p) return false;
            luid = instance.Substring(l, p - l);
            engine = instance.Substring(l, t - l);
            return true;
        }

        public override void Poll(SensorFrame f)
        {
            if (!_pdh.Collect()) throw new InvalidOperationException("PdhCollectQueryData");

            // Utilisation = max sur les moteurs de la somme des utilisations par processus
            _engineSums.Clear();
            _pdh.ForEach(_engine, (name, value) =>
            {
                if (!ParseEngine(name, out _, out string engine)) return;
                _engineSums.TryGetValue(engine, out double sum);
                _engineSums[engine] = sum + value;
            });
            _maxByLuid.Clear();
            foreach (var kv in _engineSums)
            {
                string luid = kv.Key.Substring(0, kv.Key.IndexOf("_phys_", StringComparison.OrdinalIgnoreCase));
                if (!_maxByLuid.TryGetValue(luid, out double max) || kv.Value > max) _maxByLuid[luid] = kv.Value;
            }

            _dedicated.Clear();
            _pdh.ForEach(_memory, (name, value) =>
            {
                int p = name.IndexOf("_phys_", StringComparison.OrdinalIgnoreCase);
                string luid = p > 0 ? name.Substring(0, p) : name;
                _dedicated.TryGetValue(luid, out double sum);
                _dedicated[luid] = sum + value;
            });

            foreach (var g in f.Gpus)
            {
                if (_maxByLuid.TryGetValue(g.Device.Luid, out double load))
                    SensorFrame.Fill(ref g.Load, Math.Min(100, load), g.Src, "load", Src);
                if (_dedicated.TryGetValue(g.Device.Luid, out double bytes))
                    SensorFrame.Fill(ref g.VramUsedMb, bytes / 1048576.0, g.Src, "vram", Src);
            }
        }
    }
}
