using System.Collections.Generic;
using PulseDeck.Collectors;
using PulseDeck.Core;

namespace PulseDeck.Sensors
{
    /// <summary>Contexte partagé par les fournisseurs de capteurs.</summary>
    public sealed class SensorContext
    {
        public List<GpuDevice> Gpus;
        public StaticInfo Static;
    }

    /// <summary>Source de capteurs (Afterburner, HWiNFO, NVML, PDH…). Pilotée par SensorsCollector :
    /// ouverte au réveil, interrogée seulement si elle apporte une valeur manquante, fermée en veille.</summary>
    public abstract class SensorProvider : IModule
    {
        public abstract string Name { get; }
        public abstract string Label { get; }
        public readonly CostStats Stats = new CostStats();
        public CollectorStatus Status = CollectorStatus.Idle;
        public bool IsOpen;
        public long RetryAtMs;
        public int ConsecutiveErrors;
        /// <summary>Secondes consécutives sans être requise (fermeture après 30 s pour libérer la RAM).</summary>
        public int IdleTicks;
        /// <summary>Secondes d'inutilité avant fermeture (plus court pour les sources coûteuses).</summary>
        public virtual int IdleCloseTicks => 30;
        /// <summary>Raison lisible de l'état (ex. "Afterburner non lancé", "non requis").</summary>
        public string Detail = "";

        /// <summary>Ouvre la source. Lève une exception si elle est absente.</summary>
        public abstract void Open(SensorContext ctx);
        public virtual void Close() { }
        /// <summary>Indique si la source peut encore apporter quelque chose à cette frame.
        /// Doit pouvoir être évalué AVANT Open() : une source inutile n'est jamais chargée.</summary>
        public virtual bool IsNeeded(SensorFrame frame) => true;
        public abstract void Poll(SensorFrame frame);

        public JObj Info() => new JObj
        {
            ["name"] = Name,
            ["label"] = Label,
            ["parent"] = "sensors",
            ["status"] = Status.ToString().ToLowerInvariant(),
            ["detail"] = Detail,
            ["available"] = Status != CollectorStatus.Unavailable && Status != CollectorStatus.Error,
            ["cost"] = Stats.ToJson(),
        };
    }
}
