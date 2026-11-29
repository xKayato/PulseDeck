using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using PulseDeck.Core;

namespace PulseDeck.NativeDeck
{
    /// <summary>Catalogue des métriques (identique à web/shared/metrics.js) pour le rendu natif.</summary>
    public static class DeckMetrics
    {
        public sealed class Def
        {
            public string Label, Long, Unit, History;
            public double? Min, Max, Warn, Crit;
            public Func<JObj, JObj, double?> Get;
        }

        private static double? N(object v) => v == null ? (double?)null : Json.ToDouble(v, double.NaN) is double d && !double.IsNaN(d) ? d : (double?)null;

        public static readonly Dictionary<string, Def> All = new Dictionary<string, Def>
        {
            ["cpu.load"] = new Def { Label = "CPU", Long = "Charge CPU", Unit = "%", Min = 0, Max = 100, Warn = 85, Crit = 95, History = "cpu.load", Get = (f, g) => N(f.Obj("cpu")?.Get("load")) },
            ["cpu.temp"] = new Def { Label = "CPU", Long = "Température CPU", Unit = "°C", Min = 0, Max = 100, Warn = 75, Crit = 85, History = "cpu.temp", Get = (f, g) => N(f.Obj("cpu")?.Get("temp")) },
            ["cpu.clock"] = new Def { Label = "CPU", Long = "Fréquence CPU", Unit = "MHz", Get = (f, g) => N(f.Obj("cpu")?.Get("clock_mhz")) },
            ["cpu.power"] = new Def { Label = "CPU", Long = "Conso CPU", Unit = "W", Get = (f, g) => N(f.Obj("cpu")?.Get("power_w")) },
            ["gpu.load"] = new Def { Label = "GPU", Long = "Charge GPU", Unit = "%", Min = 0, Max = 100, Warn = 90, Crit = 98, History = "gpu.load", Get = (f, g) => N(g?.Get("load")) },
            ["gpu.temp"] = new Def { Label = "GPU", Long = "Température GPU", Unit = "°C", Min = 0, Max = 100, Warn = 75, Crit = 85, History = "gpu.temp", Get = (f, g) => N(g?.Get("temp")) },
            ["gpu.clock"] = new Def { Label = "GPU", Long = "Fréquence GPU", Unit = "MHz", Get = (f, g) => N(g?.Get("clock_mhz")) },
            ["gpu.power"] = new Def { Label = "GPU", Long = "Conso GPU", Unit = "W", Get = (f, g) => N(g?.Get("power_w")) },
            ["gpu.fan"] = new Def { Label = "Ventilo", Long = "Ventilateur GPU", Unit = "%", Min = 0, Max = 100, Get = (f, g) => N(g?.Get("fan_pct")) },
            ["vram.pct"] = new Def { Label = "VRAM", Long = "VRAM utilisée", Unit = "%", Min = 0, Max = 100, Warn = 85, Crit = 95, History = "vram.pct", Get = (f, g) => N(g?.Get("vram_pct")) },
            ["vram.used"] = new Def { Label = "VRAM", Long = "VRAM utilisée", Unit = "Go", Get = (f, g) => N(g?.Get("vram_used_mb")) / 1024 },
            ["ram.pct"] = new Def { Label = "RAM", Long = "RAM utilisée", Unit = "%", Min = 0, Max = 100, Warn = 80, Crit = 90, History = "ram.pct", Get = (f, g) => N(f.Obj("ram")?.Get("pct")) },
            ["ram.used"] = new Def { Label = "RAM", Long = "RAM utilisée", Unit = "Go", Get = (f, g) => N(f.Obj("ram")?.Get("used_gb")) },
            ["fps.avg"] = new Def { Label = "FPS", Long = "Images/s", Unit = "FPS", Min = 0, Max = 240, History = "fps", Get = (f, g) => N(f.Obj("fps")?.Get("avg")) },
            ["fps.low1"] = new Def { Label = "1% low", Long = "FPS 1 % low", Unit = "FPS", Min = 0, Max = 240, Get = (f, g) => N(f.Obj("fps")?.Get("low1")) },
        };

        public static Def Get(string key) => key != null && All.TryGetValue(key, out var d) ? d : new Def { Label = key ?? "?", Long = key ?? "?", Unit = "", Get = (f, g) => null };

        public static JObj GpuOf(JObj frame, string gpuId)
        {
            if (!(frame?.Get("gpus") is List<object> gpus) || gpus.Count == 0) return null;
            string id = string.IsNullOrEmpty(gpuId) || gpuId == "auto" ? frame.Str("gpu") : gpuId;
            return gpus.OfType<JObj>().FirstOrDefault(g => g.Str("id") == id) ?? gpus.OfType<JObj>().FirstOrDefault();
        }

        public static double? Value(JObj frame, string key, string gpuId)
        {
            if (frame == null || key == null || !All.TryGetValue(key, out var d)) return null;
            return d.Get(frame, GpuOf(frame, gpuId));
        }

        /// <summary>"" | "warn" | "crit" selon les seuils du widget ou de la métrique.</summary>
        public static string State(double? v, string key, JObj options)
        {
            if (!v.HasValue) return "";
            var th = options?.Obj("thresholds");
            var d = Get(key);
            double? warn = th?.Get("warn") != null ? th.Num("warn") : d.Warn;
            double? crit = th?.Get("crit") != null ? th.Num("crit") : d.Crit;
            if (crit.HasValue && v >= crit) return "crit";
            if (warn.HasValue && v >= warn) return "warn";
            return "";
        }

        public static string Format(double? v, string key, int? digits = null)
        {
            if (!v.HasValue) return "--";
            int n = digits ?? (Get(key).Unit == "Go" ? 1 : 0);
            return v.Value.ToString("N" + n, System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));
        }

        /// <summary>« AMD Ryzen 7 9800X3D 8-Core Processor » → « Ryzen 7 9800X3D » (comme widget-style.js).</summary>
        public static string ShortName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            string s = Regex.Replace(name, @"\(R\)|\(TM\)|®|™", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\b(AMD|NVIDIA|Intel|GeForce|Processor|CPU|Graphics)\b", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\b\d+-Core\b", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"@.*$", "");
            s = Regex.Replace(s, @"\s{2,}", " ").Trim();
            return s.Length > 0 ? s : name;
        }

        public static string Device(JObj frame, string key, string gpuId)
        {
            if (frame == null || key == null) return "";
            if (key.StartsWith("cpu.")) return ShortName(frame.Obj("cpu")?.Str("name"));
            if (key.StartsWith("gpu.") || key.StartsWith("vram.")) return ShortName(GpuOf(frame, gpuId)?.Str("name"));
            if (key.StartsWith("ram."))
            {
                var r = frame.Obj("ram");
                double total = r?.Num("total_gb") ?? 0, speed = r?.Num("speed_mts") ?? 0;
                return total > 0 ? $"{Math.Round(total)} Go" + (speed > 0 ? $" · {speed:0} MT/s" : "") : "";
            }
            if (key.StartsWith("fps.")) return (frame.Obj("fps")?.Str("app") ?? "").Replace(".exe", "");
            return "";
        }
    }
}
