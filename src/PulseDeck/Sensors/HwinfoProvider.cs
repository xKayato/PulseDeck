using System;
using System.Collections.Generic;
using PulseDeck.Core;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;

namespace PulseDeck.Sensors
{
    /// <summary>Lecture SEULE de la mémoire partagée HWiNFO ("Global\HWiNFO_SENS_SM2").
    /// Utilisée surtout pour la température et la consommation CPU. Option « Shared Memory Support »
    /// à activer dans HWiNFO.</summary>
    public sealed class HwinfoProvider : SensorProvider
    {
        public override string Name => "hwinfo";
        public override string Label => "HWiNFO";
        private const string Src = "HWiNFO";
        private const uint Signature = 0x53695748; // 'HWiS'
        private const uint SignatureDead = 0x44414544; // 'DEAD'
        private const int HeaderSize = 44;
        // HWiNFO_SENSORS_READING_ELEMENT (pack 1)
        private const int RdType = 0, RdSensorIndex = 4, RdLabelOrig = 12, RdLabelUser = 140, RdUnit = 268, RdValue = 284;
        // HWiNFO_SENSORS_SENSOR_ELEMENT (pack 1)
        private const int SnNameOrig = 8, SnNameUser = 136;
        private const uint TypeTemp = 1, TypePower = 5;

        /// <summary>Libellés de température CPU, par ordre de préférence (Intel puis AMD).</summary>
        private static readonly string[] CpuTempLabels =
        {
            "CPU Package", "CPU (Tctl/Tdie)", "CPU Die (average)", "CPU (Tdie)", "CPU (Tctl)", "Core Max", "CPU",
        };
        private static readonly string[] CpuPowerLabels = { "CPU Package Power", "CPU PPT", "CPU Power" };

        private MemoryMappedFile _mmf;
        private MemoryMappedViewAccessor _view;
        private long _mapped;
        private int _offReading, _sizeReading, _numReading, _offSensor, _sizeSensor, _numSensor;
        private int _tempIndex = -1, _powerIndex = -1;
        private int _polls;
        /// <summary>Lectures choisies dans l'éditeur : id stable → index courant.</summary>
        private readonly Dictionary<string, int> _wantedIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        private HashSet<string> _wantedIds = new HashSet<string>(StringComparer.Ordinal);

        public override void Open(SensorContext ctx)
        {
            try { _mmf = MemoryMappedFile.OpenExisting(@"Global\HWiNFO_SENS_SM2", MemoryMappedFileRights.Read); }
            catch (FileNotFoundException) { throw new InvalidOperationException("HWiNFO non lancé (ou mémoire partagée désactivée)"); }
            using (var head = _mmf.CreateViewAccessor(0, HeaderSize, MemoryMappedFileAccess.Read)) ReadHeader(head);
            Map();
            Locate();
        }

        private void ReadHeader(MemoryMappedViewAccessor a)
        {
            uint sig = a.ReadUInt32(0);
            if (sig == SignatureDead) throw new InvalidOperationException("HWiNFO inactif");
            if (sig != Signature) throw new InvalidOperationException($"signature HWiNFO invalide (0x{sig:X8})");
            _offSensor = a.ReadInt32(20);
            _sizeSensor = a.ReadInt32(24);
            _numSensor = a.ReadInt32(28);
            _offReading = a.ReadInt32(32);
            _sizeReading = a.ReadInt32(36);
            _numReading = a.ReadInt32(40);
            if (_sizeReading < RdValue + 8 || _numReading < 0 || _numReading > 100000 || _sizeSensor < SnNameOrig + 128)
                throw new InvalidOperationException("en-tête HWiNFO incohérent");
        }

        private long Required => Math.Max((long)_offReading + (long)_numReading * _sizeReading, (long)_offSensor + (long)_numSensor * _sizeSensor);

        private void Map()
        {
            _view?.Dispose();
            _mapped = Required;
            _view = _mmf.CreateViewAccessor(0, _mapped, MemoryMappedFileAccess.Read);
        }

        private string Ansi(long off, int max)
        {
            var b = new byte[max];
            _view.ReadArray(off, b, 0, max);
            int n = Array.IndexOf(b, (byte)0);
            return Encoding.Default.GetString(b, 0, n < 0 ? max : n).Trim();
        }

        /// <summary>Trouve une fois les index des lectures utiles (pas de recherche à chaque seconde).</summary>
        private void Locate()
        {
            _polls = 0;
            int bestTemp = int.MaxValue, bestPower = int.MaxValue;
            _tempIndex = _powerIndex = -1;
            for (int i = 0; i < _numReading; i++)
            {
                long off = _offReading + (long)i * _sizeReading;
                uint type = _view.ReadUInt32(off + RdType);
                if (type != TypeTemp && type != TypePower) continue;
                int sensor = _view.ReadInt32(off + RdSensorIndex);
                if (sensor < 0 || sensor >= _numSensor) continue;
                string sensorName = Ansi(_offSensor + (long)sensor * _sizeSensor + SnNameOrig, 128);
                if (sensorName.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) < 0) continue;
                string label = Ansi(off + RdLabelOrig, 128);
                var labels = type == TypeTemp ? CpuTempLabels : CpuPowerLabels;
                int rank = Array.FindIndex(labels, l => string.Equals(l, label, StringComparison.OrdinalIgnoreCase));
                if (rank < 0) continue;
                if (type == TypeTemp && rank < bestTemp) { bestTemp = rank; _tempIndex = i; }
                if (type == TypePower && rank < bestPower) { bestPower = rank; _powerIndex = i; }
            }
            _wantedIndex.Clear();
            if (_wantedIds.Count > 0)
                for (int i = 0; i < _numReading; i++)
                {
                    string id = IdAt(i, out _, out _);
                    if (id != null && _wantedIds.Contains(id)) _wantedIndex[id] = i;
                }
            Detail = _tempIndex >= 0 || _wantedIndex.Count > 0 ? $"{_numReading} lectures" : "aucune température CPU trouvée";
        }

        public override bool IsNeeded(SensorFrame f) =>
            f.CpuData.Temp == null || f.CpuData.PowerW == null || (f.Wanted.Contains("hw") && f.HwWanted.Count > 0);

        /// <summary>Identifiant stable d'une lecture : FNV-1a(capteur | libellé d'origine), indépendant de l'ordre.</summary>
        public static string MakeId(string sensor, string label)
        {
            uint h = 2166136261;
            foreach (char c in sensor + "|" + label) { h ^= c; h *= 16777619; }
            return "hw:" + h.ToString("x8");
        }

        private string IdAt(int i, out string sensorName, out string label)
        {
            long off = _offReading + (long)i * _sizeReading;
            int sensor = _view.ReadInt32(off + RdSensorIndex);
            sensorName = label = null;
            if (sensor < 0 || sensor >= _numSensor) return null;
            sensorName = Ansi(_offSensor + (long)sensor * _sizeSensor + SnNameOrig, 128);
            label = Ansi(off + RdLabelOrig, 128);
            return MakeId(sensorName, label);
        }

        /// <summary>Catalogue complet pour l'éditeur (ouvre et referme la mémoire partagée).</summary>
        public static List<JObj> Catalog()
        {
            var p = new HwinfoProvider();
            var list = new List<JObj>();
            try
            {
                p.Open(null);
                for (int i = 0; i < p._numReading; i++)
                {
                    long off = p._offReading + (long)i * p._sizeReading;
                    uint type = p._view.ReadUInt32(off + RdType);
                    if (type == 0) continue;
                    string id = p.IdAt(i, out string sensorName, out string label);
                    if (id == null) continue;
                    int sensor = p._view.ReadInt32(off + RdSensorIndex);
                    string sensorUser = p.Ansi(p._offSensor + (long)sensor * p._sizeSensor + SnNameUser, 128);
                    string labelUser = p.Ansi(off + RdLabelUser, 128);
                    list.Add(new JObj
                    {
                        ["id"] = id,
                        ["sensor"] = string.IsNullOrEmpty(sensorUser) ? sensorName : sensorUser,
                        ["label"] = string.IsNullOrEmpty(labelUser) ? label : labelUser,
                        ["unit"] = p.Ansi(off + RdUnit, 16),
                        ["value"] = p.Read(i),
                    });
                }
            }
            finally { p.Close(); }
            return list;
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
            int oldNum = _numReading;
            ReadHeader(_view);
            if (Required > _mapped) Map();
            if (_numReading != oldNum || ++_polls >= 30) Locate();
            if (f.Wanted.Contains("hw") && !f.HwWanted.SetEquals(_wantedIds))
            {
                _wantedIds = new HashSet<string>(f.HwWanted, StringComparer.Ordinal);
                Locate();
            }
            if (f.Wanted.Contains("hw"))
                foreach (var kv in _wantedIndex)
                {
                    double? v = Read(kv.Value);
                    if (!v.HasValue) continue;
                    long off = _offReading + (long)kv.Value * _sizeReading;
                    int sensor = _view.ReadInt32(off + RdSensorIndex);
                    string labelUser = Ansi(off + RdLabelUser, 128);
                    f.Hw[kv.Key] = new SensorFrame.HwValue
                    {
                        Value = v.Value,
                        Unit = Ansi(off + RdUnit, 16),
                        Label = string.IsNullOrEmpty(labelUser) ? Ansi(off + RdLabelOrig, 128) : labelUser,
                        Sensor = Ansi(_offSensor + (long)sensor * _sizeSensor + SnNameUser, 128),
                    };
                }
            var cpu = f.CpuData;
            if (_tempIndex >= 0) SensorFrame.Fill(ref cpu.Temp, Read(_tempIndex), cpu.Src, "temp", Src);
            if (_powerIndex >= 0) SensorFrame.Fill(ref cpu.PowerW, Read(_powerIndex), cpu.Src, "power", Src);
        }

        private double? Read(int i)
        {
            double v = _view.ReadDouble(_offReading + (long)i * _sizeReading + RdValue);
            return double.IsNaN(v) ? (double?)null : v;
        }
    }
}
