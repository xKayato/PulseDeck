using System;
using System.Collections.Generic;
using PulseDeck.Sensors;

namespace PulseDeck.Core
{
    /// <summary>Historique circulaire à 1 Hz côté serveur (courbes du dashboard).
    /// Alimenté uniquement pendant que des clients regardent (mode veille sinon).</summary>
    public sealed class History
    {
        public static readonly string[] Series = { "cpu.load", "cpu.temp", "gpu.load", "gpu.temp", "ram.pct", "vram.pct", "fps", "net.down", "net.up", "disk.active" };
        public const int MaxSeconds = 900;

        private readonly object _gate = new object();
        private readonly float[][] _data;
        private readonly long[] _ts;
        private int _head, _count, _capacity;

        public History(int seconds)
        {
            _data = new float[Series.Length][];
            for (int i = 0; i < Series.Length; i++) _data[i] = new float[MaxSeconds];
            _ts = new long[MaxSeconds];
            Resize(seconds);
        }

        public int Capacity { get { lock (_gate) return _capacity; } }

        public void Resize(int seconds)
        {
            seconds = Math.Max(30, Math.Min(MaxSeconds, seconds));
            lock (_gate)
            {
                if (seconds == _capacity) return;
                _capacity = seconds;
                if (_count > _capacity) _count = _capacity;
            }
        }

        public void Push(SensorFrame f)
        {
            var g = f.Selected;
            double? vramPct = g != null && g.VramUsedMb.HasValue && g.VramTotalMb > 0 ? g.VramUsedMb / g.VramTotalMb * 100 : null;
            double?[] values = { f.CpuData.Load, f.CpuData.Temp, g?.Load, g?.Temp, f.RamData.Pct, vramPct, f.FpsData.Avg,
                f.NetData.DownBps / 1048576, f.NetData.UpBps / 1048576, f.DiskData.ActivePct };
            lock (_gate)
            {
                _head = (_head + 1) % MaxSeconds;
                _ts[_head] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                for (int i = 0; i < values.Length; i++) _data[i][_head] = values[i].HasValue ? (float)values[i].Value : float.NaN;
                if (_count < _capacity) _count++;
            }
        }

        public void Clear()
        {
            lock (_gate) _count = 0;
        }

        public JObj Snapshot()
        {
            lock (_gate)
            {
                var series = new JObj();
                for (int s = 0; s < Series.Length; s++)
                {
                    var list = new List<object>(_count);
                    for (int k = _count - 1; k >= 0; k--)
                    {
                        float v = _data[s][(_head - k + MaxSeconds) % MaxSeconds];
                        list.Add(float.IsNaN(v) ? null : (object)Math.Round(v, 1));
                    }
                    series[Series[s]] = list;
                }
                return new JObj
                {
                    ["interval_ms"] = 1000L,
                    ["capacity"] = (long)_capacity,
                    ["count"] = (long)_count,
                    ["end_ts"] = _count > 0 ? _ts[_head] : 0L,
                    ["series"] = series,
                };
            }
        }
    }
}
