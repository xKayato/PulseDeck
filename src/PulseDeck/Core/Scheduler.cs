using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PulseDeck.Collectors;

namespace PulseDeck.Core
{
    /// <summary>Orchestrateur des collecteurs + mode veille intelligente.
    /// Aucun client abonné => aucune tâche active => 0 % CPU.</summary>
    public sealed class Scheduler
    {
        private const int RetryUnavailableMs = 30000;
        private const int MaxConsecutiveErrors = 5;

        private readonly Config _config;
        private readonly Func<string, JObj, Task> _publish;
        private readonly object _gate = new object();
        private readonly Dictionary<string, Collector> _collectors = new Dictionary<string, Collector>(StringComparer.Ordinal);
        private readonly Dictionary<string, CancellationTokenSource> _running = new Dictionary<string, CancellationTokenSource>(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _unavailableSince = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<string, JObj> _last = new Dictionary<string, JObj>(StringComparer.Ordinal);
        private HashSet<string> _activeTopics = new HashSet<string>(StringComparer.Ordinal);
        private volatile bool _paused;

        public event Action ModulesChanged;

        public Scheduler(Config config, Func<string, JObj, Task> publish)
        {
            _config = config;
            _publish = publish;
        }

        public IEnumerable<Collector> Collectors { get { lock (_gate) return _collectors.Values.ToList(); } }
        public bool Paused => _paused;
        public bool Sleeping { get { lock (_gate) return _running.Count == 0; } }

        public void Register(Collector c)
        {
            lock (_gate) _collectors[c.Name] = c;
        }

        public bool ModuleEnabled(string name) => _config.GetBool("modules." + name, true);

        public JObj LastValue(string topic)
        {
            lock (_gate) return _last.TryGetValue(topic, out var v) ? v : null;
        }

        // -------------------------------------------------------------- contrôles
        public void SetActiveTopics(HashSet<string> topics)
        {
            lock (_gate) _activeTopics = new HashSet<string>(topics, StringComparer.Ordinal);
            Reconcile();
        }

        public void SetPaused(bool paused)
        {
            _paused = paused;
            Log.Info(paused ? "Collecte en pause" : "Collecte reprise");
            Reconcile();
        }

        private readonly Dictionary<string, List<IModule>> _subModules = new Dictionary<string, List<IModule>>(StringComparer.Ordinal);

        /// <summary>Sous-modules (ex. sources de capteurs) affichés et pilotables comme des modules.</summary>
        public void RegisterSubModule(string parent, IModule module)
        {
            lock (_gate)
            {
                if (!_subModules.TryGetValue(parent, out var list)) _subModules[parent] = list = new List<IModule>();
                list.Add(module);
            }
        }

        private bool IsKnownModule(string name) =>
            _collectors.ContainsKey(name) || _subModules.Values.Any(l => l.Any(m => m.Name == name));

        public void SetModuleEnabled(string name, bool enabled)
        {
            lock (_gate)
            {
                if (!IsKnownModule(name)) throw new KeyNotFoundException(name);
                _unavailableSince.Remove(name);
            }
            _config.Set("modules." + name, enabled);
            Reconcile();
        }

        private static long NowMs => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

        private bool ShouldRun(Collector c)
        {
            if (_paused || !ModuleEnabled(c.Name)) return false;
            if (!c.WakeTopics.Any(t => _activeTopics.Contains(t))) return false;
            if (_unavailableSince.TryGetValue(c.Name, out long since) && NowMs - since < RetryUnavailableMs) return false;
            return true;
        }

        public void Reconcile()
        {
            bool changed = false;
            lock (_gate)
            {
                foreach (var c in _collectors.Values)
                {
                    bool running = _running.ContainsKey(c.Name);
                    bool want = ShouldRun(c);
                    if (want && !running)
                    {
                        var cts = new CancellationTokenSource();
                        _running[c.Name] = cts;
                        Task.Run(() => RunLoop(c, cts));
                        changed = true;
                    }
                    else if (!want && running)
                    {
                        _running[c.Name].Cancel();
                        _running.Remove(c.Name);
                        changed = true;
                    }
                    if (!ModuleEnabled(c.Name)) c.Status = CollectorStatus.Disabled;
                    else if (c.Status == CollectorStatus.Disabled) c.Status = CollectorStatus.Idle;
                }
            }
            if (changed)
            {
                ModulesChanged?.Invoke();
                if (Sleeping) SleepEntered?.Invoke();
            }
        }

        /// <summary>Déclenché quand plus aucun collecteur ne tourne.</summary>
        public event Action SleepEntered;

        public void StopAll()
        {
            lock (_gate)
            {
                foreach (var cts in _running.Values) cts.Cancel();
                _running.Clear();
            }
        }

        private void MarkUnavailable(Collector c, CollectorStatus status, CancellationTokenSource cts)
        {
            c.Available = false;
            c.Status = status;
            lock (_gate)
            {
                _unavailableSince[c.Name] = NowMs;
                if (_running.TryGetValue(c.Name, out var cur) && cur == cts) _running.Remove(c.Name);
            }
            // nouvel essai plus tard (un seul timer, aucune boucle active)
            Task.Delay(RetryUnavailableMs + 500).ContinueWith(_ => Reconcile());
            ModulesChanged?.Invoke();
        }

        // ------------------------------------------------------------------ boucle
        private async Task RunLoop(Collector c, CancellationTokenSource cts)
        {
            // Une seule boucle à la fois par collecteur (réabonnement rapide pendant un arrêt)
            await c.RunLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!cts.IsCancellationRequested) await RunLoopCore(c, cts).ConfigureAwait(false);
            }
            finally { c.RunLock.Release(); }
        }

        private async Task RunLoopCore(Collector c, CancellationTokenSource cts)
        {
            var ct = cts.Token;
            try { c.Start(); }
            catch (Exception ex)
            {
                c.Stats.LastError = ex.Message;
                Log.Info($"Module {c.Name} indisponible : {ex.Message}");
                MarkUnavailable(c, CollectorStatus.Unavailable, cts);
                return;
            }

            c.Available = true;
            c.Status = CollectorStatus.Running;
            lock (_gate) _unavailableSince.Remove(c.Name);
            Log.Debug($"Module {c.Name} démarré");
            int consecutiveErrors = 0;
            var sw = new Stopwatch();
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    sw.Restart();
                    c.ExcludeMs = 0;
                    JObj data = null;
                    try
                    {
                        data = c.Collect();
                        consecutiveErrors = 0;
                    }
                    catch (Exception ex)
                    {
                        consecutiveErrors++;
                        c.Stats.Fail(ex);
                        Log.Warn($"Module {c.Name} : {c.Stats.LastError}");
                        if (consecutiveErrors >= MaxConsecutiveErrors)
                        {
                            MarkUnavailable(c, CollectorStatus.Error, cts);
                            return;
                        }
                    }
                    c.Stats.Record(Math.Max(0, sw.Elapsed.TotalMilliseconds - c.ExcludeMs));
                    if (data != null)
                    {
                        lock (_gate) _last[c.Topic] = data;
                        await _publish(c.Topic, data).ConfigureAwait(false);
                    }
                    int wait = Math.Max(50, c.IntervalMs - (int)sw.ElapsedMilliseconds);
                    await Task.Delay(wait, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                try { c.Stop(); }
                catch (Exception ex) { Log.Error($"Arrêt du module {c.Name}", ex); }
                if (c.Status == CollectorStatus.Running) c.Status = CollectorStatus.Idle;
                cts.Dispose();
                Log.Debug($"Module {c.Name} endormi");
            }
        }

        public List<object> ModulesInfo()
        {
            var list = new List<object>();
            foreach (var c in Collectors)
            {
                var info = c.Info();
                info["enabled"] = ModuleEnabled(c.Name);
                list.Add(info);
                List<IModule> subs;
                lock (_gate) subs = _subModules.TryGetValue(c.Name, out var l) ? l.ToList() : new List<IModule>();
                foreach (var m in subs)
                {
                    var si = m.Info();
                    si["enabled"] = ModuleEnabled(m.Name);
                    list.Add(si);
                }
            }
            return list;
        }
    }
}
