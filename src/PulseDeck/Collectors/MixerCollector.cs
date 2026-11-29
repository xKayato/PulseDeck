using System;
using System.Collections.Generic;
using System.Linq;
using PulseDeck.Core;
using PulseDeck.Media;

namespace PulseDeck.Collectors
{
    /// <summary>Mélangeur : volume et sourdine de chaque application qui utilise le son, et sorties audio.
    /// Publié seulement en cas de changement, et seulement si un écran affiche le widget « Mélangeur ».</summary>
    public sealed class MixerCollector : Collector
    {
        public override string Name => "mixer";
        public override string Label => "Mélangeur audio (par appli)";
        public override string Topic => "mixer";
        /// <summary>Chaque lecture de volume est un appel au service audio (~70 µs) : 2 s suffisent,
        /// une commande depuis un écran rafraîchit immédiatement.</summary>
        public override int IntervalMs => 2000;

        private string _last;
        private int _ticks;
        private List<object> _outputs = new List<object>();

        public MixerCollector(PulseApp app) : base(app) { }

        public override void Start()
        {
            _last = null;
            _ticks = 0;
            Source = "Windows Core Audio";
        }

        public override JObj Collect()
        {
            // Les sorties changent rarement : relues toutes les 10 s
            if (_ticks++ % 5 == 0)
                _outputs = CoreAudio.Outputs().Select(o => (object)new JObj { ["id"] = o.Id, ["name"] = o.Name, ["default"] = o.Default }).ToList();
            var apps = CoreAudio.Sessions().Select(s => (object)new JObj
            {
                ["process"] = s.Process,
                ["name"] = s.Name,
                ["volume"] = Math.Round(s.Volume * 100),
                ["muted"] = s.Muted,
                ["active"] = s.Active,
            }).ToList();
            var data = new JObj { ["apps"] = apps, ["outputs"] = _outputs };
            string fp = Json.Serialize(data);
            if (fp == _last) return null;
            _last = fp;
            return data;
        }

        /// <summary>Après une commande : publication et relecture des sorties au prochain tour.</summary>
        public void Invalidate()
        {
            _last = null;
            _ticks = 0;
        }
    }
}
