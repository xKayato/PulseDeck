using System;
using PulseDeck.Core;

namespace PulseDeck.Collectors
{
    /// <summary>Coût mesuré d'un module (widget d'auto-monitoring).</summary>
    public sealed class CostStats
    {
        private readonly object _gate = new object();
        public long Runs;
        public double LastMs, AvgMs, MaxMs;
        public long Errors;
        public string LastError = "";

        public void Record(double ms)
        {
            lock (_gate)
            {
                Runs++;
                LastMs = ms;
                if (ms > MaxMs) MaxMs = ms;
                // La 1re exécution (ouverture des sources) n'est pas un coût récurrent : exclue de la moyenne.
                // Moyenne exacte sur les 20 suivantes, puis moyenne mobile exponentielle.
                long n = Runs - 1;
                if (n <= 0) AvgMs = ms;
                else AvgMs = n <= 20 ? (n == 1 ? ms : AvgMs + (ms - AvgMs) / n) : AvgMs * 0.95 + ms * 0.05;
            }
        }

        public void Fail(Exception ex)
        {
            lock (_gate)
            {
                Errors++;
                LastError = ex.GetType().Name + ": " + ex.Message;
            }
        }

        public JObj ToJson()
        {
            lock (_gate)
                return new JObj
                {
                    ["runs"] = Runs,
                    ["last_ms"] = Math.Round(LastMs, 3),
                    ["avg_ms"] = Math.Round(AvgMs, 3),
                    ["max_ms"] = Math.Round(MaxMs, 3),
                    ["errors"] = Errors,
                    ["last_error"] = LastError,
                };
        }
    }

    public enum CollectorStatus { Idle, Running, Standby, Unavailable, Error, Disabled }

    /// <summary>Module affiché dans l'auto-monitoring (collecteur ou sous-source de capteurs).</summary>
    public interface IModule
    {
        string Name { get; }
        string Label { get; }
        JObj Info();
    }

    /// <summary>Un collecteur ne tourne que si son module est activé, qu'un client est abonné
    /// à l'un de ses topics et que l'application n'est pas en pause. Sinon : 0 % CPU.</summary>
    public abstract class Collector : IModule
    {
        /// <summary>Identifiant du module (clé dans config.modules).</summary>
        public abstract string Name { get; }
        public abstract string Label { get; }
        /// <summary>Topic WebSocket publié.</summary>
        public abstract string Topic { get; }
        /// <summary>Topics qui réveillent ce collecteur (par défaut : Topic).</summary>
        public virtual string[] WakeTopics => new[] { Topic };
        public virtual int IntervalMs => 1000;

        public readonly CostStats Stats = new CostStats();
        /// <summary>Temps (ms) à exclure du coût de l'exécution en cours (ex. ouverture unique d'une source).</summary>
        public double ExcludeMs;
        internal readonly System.Threading.SemaphoreSlim RunLock = new System.Threading.SemaphoreSlim(1, 1);
        public volatile bool Available = true;
        public CollectorStatus Status = CollectorStatus.Idle;
        /// <summary>Source effectivement utilisée (ex. "Afterburner", "NVML").</summary>
        public string Source = "";

        protected readonly PulseApp App;
        protected Collector(PulseApp app) { App = app; }

        /// <summary>Ouvre les ressources. Lève une exception si la source est absente.</summary>
        public virtual void Start() { }
        /// <summary>Libère les ressources (appelé à l'endormissement).</summary>
        public virtual void Stop() { }
        /// <summary>Renvoie les données à publier, ou null.</summary>
        public abstract JObj Collect();

        public virtual JObj Info() => new JObj
        {
            ["name"] = Name,
            ["label"] = Label,
            ["topic"] = Topic,
            ["interval_ms"] = IntervalMs,
            ["status"] = Status.ToString().ToLowerInvariant(),
            ["available"] = Available,
            ["source"] = Source,
            ["cost"] = Stats.ToJson(),
        };
    }
}
