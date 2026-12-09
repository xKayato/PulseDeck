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
            /// <summary>Topic marqueur requis (fps, net, disk, sys, hw) ; null = « sensors » suffit.</summary>
            public string Need;
            /// <summary>Décimales par défaut ; -1 = automatique (1 si inférieur à 10).</summary>
            public int? Digits;
            public bool Duration;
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
            ["fps.low1"] = new Def { Label = "1% low", Long = "FPS 1 % low", Unit = "FPS", Min = 0, Max = 240, Need = "fps", Get = (f, g) => N(f.Obj("fps")?.Get("low1")) },
            ["fps.low01"] = new Def { Label = "0,1% low", Long = "FPS 0,1 % low", Unit = "FPS", Min = 0, Max = 240, Need = "fps", Get = (f, g) => N(f.Obj("fps")?.Get("low01")) },
            ["fps.frametime"] = new Def { Label = "Frametime", Long = "Temps de frame", Unit = "ms", Min = 0, Max = 50, Digits = 1, Need = "fps", Get = (f, g) => N(f.Obj("fps")?.Get("frametime_ms")) },
            ["gpu.fan_rpm"] = new Def { Label = "Ventilo", Long = "Ventilateur GPU (tr/min)", Unit = "tr/min", Min = 0, Max = 3500, Get = (f, g) => N(g?.Get("fan_rpm")) },
            ["gpu.memclock"] = new Def { Label = "VRAM", Long = "Fréquence mémoire GPU", Unit = "MHz", Get = (f, g) => N(g?.Get("mem_clock_mhz")) },
            ["ram.speed"] = new Def { Label = "RAM", Long = "Vitesse RAM", Unit = "MT/s", Get = (f, g) => N(f.Obj("ram")?.Get("speed_mts")) },
            ["net.down"] = new Def { Label = "Réception", Long = "Débit descendant", Unit = "Mo/s", Min = 0, Need = "net", History = "net.down", Digits = -1, Get = (f, g) => N(f.Obj("net")?.Get("down_bps")) / 1048576 },
            ["net.up"] = new Def { Label = "Envoi", Long = "Débit montant", Unit = "Mo/s", Min = 0, Need = "net", History = "net.up", Digits = -1, Get = (f, g) => N(f.Obj("net")?.Get("up_bps")) / 1048576 },
            ["net.ping"] = new Def { Label = "Ping", Long = "Ping", Unit = "ms", Min = 0, Max = 200, Warn = 60, Crit = 120, Need = "net", Get = (f, g) => N(f.Obj("net")?.Get("ping_ms")) },
            ["disk.read"] = new Def { Label = "Lecture", Long = "Lecture disques", Unit = "Mo/s", Min = 0, Need = "disk", Digits = -1, Get = (f, g) => N(f.Obj("disk")?.Get("read_bps")) / 1048576 },
            ["disk.write"] = new Def { Label = "Écriture", Long = "Écriture disques", Unit = "Mo/s", Min = 0, Need = "disk", Digits = -1, Get = (f, g) => N(f.Obj("disk")?.Get("write_bps")) / 1048576 },
            ["disk.active"] = new Def { Label = "Disques", Long = "Activité disques", Unit = "%", Min = 0, Max = 100, Need = "disk", History = "disk.active", Get = (f, g) => N(f.Obj("disk")?.Get("active")) },
            ["sys.uptime"] = new Def { Label = "Uptime", Long = "Allumé depuis", Unit = "", Need = "sys", Duration = true, Get = (f, g) => N(f.Obj("sys")?.Get("uptime_s")) },
            ["sys.battery"] = new Def { Label = "Batterie", Long = "Batterie du PC", Unit = "%", Min = 0, Max = 100, Need = "sys", Get = (f, g) => N(f.Obj("sys")?.Get("battery")) },
            ["sys.processes"] = new Def { Label = "Processus", Long = "Nombre de processus", Unit = "", Need = "sys", Get = (f, g) => N(f.Obj("sys")?.Get("processes")) },
            ["phone.battery"] = new Def { Label = "Batterie", Long = "Batterie (sur téléphone uniquement)", Unit = "%", Min = 0, Max = 100, Get = (f, g) => null },
            ["sys.threads"] = new Def { Label = "Threads", Long = "Nombre de threads", Unit = "", Need = "sys", Get = (f, g) => N(f.Obj("sys")?.Get("threads")) },
        };

        private static readonly Dictionary<string, Def> Dynamic = new Dictionary<string, Def>(StringComparer.Ordinal);

        /// <summary>Clés dynamiques (comme metrics.js) : drive.C.pct / drive.C.free et lectures HWiNFO hw:xxxxxxxx.</summary>
        private static Def Dyn(string key)
        {
            if (key == null) return null;
            lock (Dynamic)
            {
                if (Dynamic.TryGetValue(key, out var d)) return d;
                var m = Regex.Match(key, @"^drive\.([A-Z])\.(pct|free)$");
                if (m.Success)
                {
                    string L = m.Groups[1].Value;
                    Func<JObj, JObj> drive = f => (f.Obj("disk")?.Get("drives") as List<object>)?.OfType<JObj>().FirstOrDefault(x => x.Str("letter") == L);
                    d = m.Groups[2].Value == "pct"
                        ? new Def { Label = L + ":", Long = "Disque " + L + ": utilisé", Unit = "%", Min = 0, Max = 100, Warn = 85, Crit = 95, Need = "disk", Get = (f, g) => N(drive(f)?.Get("pct")) }
                        : new Def { Label = L + ":", Long = "Disque " + L + ": libre", Unit = "Go", Need = "disk", Get = (f, g) => N(drive(f)?.Get("free_gb")) };
                }
                else if (Regex.IsMatch(key, "^hw:[0-9a-f]{8}$"))
                {
                    // Libellé et unité lus dans la trame (connus dès la première valeur)
                    d = new Def { Label = "HWiNFO", Long = "Capteur HWiNFO", Unit = "", Need = "hw", Digits = -1, Get = (f, g) => N(f.Obj("hw")?.Obj(key)?.Get("v")) };
                }
                if (d != null) Dynamic[key] = d;
                return d;
            }
        }

        public static Def Get(string key) =>
            key != null && All.TryGetValue(key, out var d) ? d : Dyn(key) ?? new Def { Label = key ?? "?", Long = key ?? "?", Unit = "", Get = (f, g) => null };

        /// <summary>Topics marqueurs à demander (fps, net, disk, sys, hw) pour ces métriques.</summary>
        public static IEnumerable<string> Needs(IEnumerable<string> keys) =>
            keys.Select(k => Get(k).Need ?? (k.StartsWith("fps.") ? "fps" : null)).Where(t => t != null).Distinct();

        /// <summary>Libellé/unité d'une lecture HWiNFO, depuis la dernière trame.</summary>
        public static void LearnHw(JObj frame)
        {
            if (!(frame?.Obj("hw") is JObj hw)) return;
            foreach (var kv in hw)
            {
                var d = Dyn(kv.Key);
                if (d == null || !(kv.Value is JObj r)) continue;
                d.Unit = r.Str("unit") ?? "";
                d.Label = r.Str("label") ?? d.Label;
                string sn = r.Str("sensor");
                d.Long = r.Str("label") + (string.IsNullOrEmpty(sn) ? "" : " (" + sn + ")");
            }
        }

        public static JObj GpuOf(JObj frame, string gpuId)
        {
            if (!(frame?.Get("gpus") is List<object> gpus) || gpus.Count == 0) return null;
            string id = string.IsNullOrEmpty(gpuId) || gpuId == "auto" ? frame.Str("gpu") : gpuId;
            return gpus.OfType<JObj>().FirstOrDefault(g => g.Str("id") == id) ?? gpus.OfType<JObj>().FirstOrDefault();
        }

        public static double? Value(JObj frame, string key, string gpuId)
        {
            if (frame == null || key == null) return null;
            var d = All.TryGetValue(key, out var s) ? s : Dyn(key);
            if (d == null) return null;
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
            var d = Get(key);
            if (d.Duration)
            {
                long s = (long)v.Value, dd = s / 86400, hh = s % 86400 / 3600, mm = s % 3600 / 60;
                return dd > 0 ? dd + " j " + hh + " h" : hh > 0 ? hh + " h " + mm.ToString("00") : mm + " min";
            }
            int n = digits ?? d.Digits ?? (d.Unit == "Go" ? 1 : 0);
            if (n < 0) n = Math.Abs(v.Value) < 10 ? 1 : 0;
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
