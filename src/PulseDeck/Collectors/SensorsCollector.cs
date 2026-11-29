using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using PulseDeck.Core;
using PulseDeck.Sensors;

namespace PulseDeck.Collectors
{
    /// <summary>Capteurs CPU / GPU / RAM / FPS à 1 Hz, avec repli automatique entre sources.
    /// Ordre de priorité par champ : la première source qui fournit une valeur l'emporte.
    /// Une source n'est interrogée que si elle peut combler un champ encore vide.</summary>
    public sealed class SensorsCollector : Collector
    {
        public override string Name => "sensors";
        public override string Label => "Capteurs";
        public override string Topic => "sensors";
        /// <summary>« fps » : marqueur publié par les widgets FPS, qui autorise le module PresentMon.</summary>
        public override string[] WakeTopics => new[] { "sensors", "history", "fps", "net", "disk", "sys", "cores", "hw" };

        private const int RetryMs = 30000;
        private const int MaxErrors = 3;

        public readonly List<SensorProvider> Providers;
        private readonly SensorContext _ctx = new SensorContext();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly Stopwatch _sw = new Stopwatch();
        private bool _initialized;

        public SensorsCollector(PulseApp app) : base(app)
        {
            // Ordre = priorité. CPU/RAM natif d'abord (exact et quasi gratuit), puis les sources riches.
            Providers = new List<SensorProvider>
            {
                new CpuRamProvider(),
                new AfterburnerProvider(),
                new HwinfoProvider(),
                new NvmlProvider(),
                new PdhGpuProvider(),
                new AcpiThermalProvider(),
                new PresentMonProvider(),
                new NetDiskProvider(app.Config),
                new SystemProvider(),
            };
        }

        public List<GpuDevice> Gpus => _ctx.Gpus ?? new List<GpuDevice>();

        /// <summary>Détection matérielle unique (DXGI + SMBIOS + registre).</summary>
        public void EnsureInitialized()
        {
            if (_initialized) return;
            _initialized = true;
            _ctx.Static = StaticInfo.Read();
            try { _ctx.Gpus = GpuEnumerator.Enumerate(); }
            catch (Exception ex)
            {
                Log.Warn("Énumération GPU impossible : " + ex.Message);
                _ctx.Gpus = new List<GpuDevice>();
            }
            foreach (var g in _ctx.Gpus)
                Log.Info($"GPU {g.Id} : {g.Name} ({g.Vendor}, {(g.Integrated ? "intégré" : "dédié")} [{g.IntegratedSource}], {g.DedicatedMb:0} Mo)");
            var def = GpuEnumerator.PickDefault(_ctx.Gpus);
            if (def != null) Log.Info($"GPU par défaut : {def.Name}");
        }

        public string SelectedGpuId()
        {
            string wanted = App.Config.GetString("sensors.gpu", "auto");
            if (wanted != "auto" && Gpus.Any(g => g.Id == wanted)) return wanted;
            return GpuEnumerator.PickDefault(Gpus)?.Id;
        }

        public override void Start()
        {
            EnsureInitialized();
            foreach (var p in Providers) p.RetryAtMs = 0; // réveil : nouvel essai immédiat de chaque source
            App.History.Resize(App.Config.GetInt("sensors.history_seconds", 300));
        }

        public override void Stop()
        {
            foreach (var p in Providers) CloseProvider(p, CollectorStatus.Idle);
        }

        private long Now => _clock.ElapsedMilliseconds;

        private HashSet<string> _hwWanted = new HashSet<string>(StringComparer.Ordinal);
        private long _hwWantedAt = -1;

        /// <summary>Lectures HWiNFO utilisées par les profils (relu toutes les 10 s : aucune donnée envoyée inutilement).</summary>
        private HashSet<string> HwWanted()
        {
            if (_hwWantedAt >= 0 && Now - _hwWantedAt < 10000) return _hwWanted;
            _hwWantedAt = Now;
            var set = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (var t in App.Templates.List())
                {
                    var tpl = App.Templates.Get(t.Str("id"));
                    if (!(tpl?.Get("widgets") is List<object> widgets)) continue;
                    foreach (var w in widgets.OfType<JObj>())
                    {
                        var o = w.Obj("options");
                        if (o == null) continue;
                        if (o.Str("metric") is string m && m.StartsWith("hw:")) set.Add(m);
                        if (o.Get("metrics") is List<object> ms) foreach (var x in ms.OfType<string>().Where(x => x.StartsWith("hw:"))) set.Add(x);
                    }
                }
            }
            catch (Exception ex) { Log.Debug("Profils (HWiNFO) : " + ex.Message); }
            _hwWanted = set;
            return set;
        }

        /// <summary>L'éditeur vient d'enregistrer un profil : relire les lectures HWiNFO demandées.</summary>
        public void InvalidateHwWanted() => _hwWantedAt = -1;

        private void CloseProvider(SensorProvider p, CollectorStatus status)
        {
            if (p.IsOpen)
            {
                try { p.Close(); }
                catch (Exception ex) { Log.Debug($"Fermeture {p.Name} : {ex.Message}"); }
                p.IsOpen = false;
            }
            p.Status = status;
        }

        public override JObj Collect()
        {
            var frame = new SensorFrame(Gpus)
            {
                SelectedGpuId = SelectedGpuId(),
            };
            frame.Wanted = App.Hub.ActiveTopics();
            frame.FpsWanted = frame.Wanted.Contains("fps");
            if (frame.Wanted.Contains("hw")) frame.HwWanted = HwWanted();
            foreach (var p in Providers)
            {
                if (!App.Config.GetBool("modules." + p.Name, true))
                {
                    CloseProvider(p, CollectorStatus.Disabled);
                    p.Detail = "désactivé";
                    continue;
                }
                if (!p.IsNeeded(frame))
                {
                    // Source inutile : jamais ouverte, ou refermée après 30 s pour libérer la mémoire
                    if (p.IsOpen && ++p.IdleTicks >= p.IdleCloseTicks) CloseProvider(p, CollectorStatus.Standby);
                    if (p.Status != CollectorStatus.Unavailable || !p.IsOpen) p.Status = CollectorStatus.Standby;
                    p.Detail = "non requise (valeurs déjà fournies)";
                    continue;
                }
                p.IdleTicks = 0;
                if (!p.IsOpen)
                {
                    if (Now < p.RetryAtMs) continue;
                    _sw.Restart();
                    try
                    {
                        p.Open(_ctx);
                        p.IsOpen = true;
                        p.ConsecutiveErrors = 0;
                        p.Detail = p.Detail.StartsWith("non requise") ? "" : p.Detail;
                        Log.Info($"Source {p.Label} ouverte");
                    }
                    catch (Exception ex)
                    {
                        p.RetryAtMs = Now + RetryMs;
                        p.Status = CollectorStatus.Unavailable;
                        p.Detail = ex.Message;
                        continue;
                    }
                    finally { ExcludeMs += _sw.Elapsed.TotalMilliseconds; } // ouverture ≠ coût récurrent
                }
                _sw.Restart();
                try
                {
                    p.Poll(frame);
                    p.ConsecutiveErrors = 0;
                    p.Status = CollectorStatus.Running;
                }
                catch (Exception ex)
                {
                    p.Stats.Fail(ex);
                    if (++p.ConsecutiveErrors >= MaxErrors)
                    {
                        Log.Info($"Source {p.Label} perdue : {ex.Message}");
                        CloseProvider(p, CollectorStatus.Unavailable);
                        p.Detail = ex.Message;
                        p.RetryAtMs = Now + RetryMs;
                    }
                }
                p.Stats.Record(_sw.Elapsed.TotalMilliseconds);
            }
            App.History.Push(frame);
            return frame.ToJson();
        }
    }
}
