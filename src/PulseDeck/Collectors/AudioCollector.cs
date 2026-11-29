using System;
using PulseDeck.Core;
using PulseDeck.Media;

namespace PulseDeck.Collectors
{
    /// <summary>État audio (volume général, sourdine, micro coupé) pour les widgets média et boutons.
    /// Publié seulement en cas de changement.</summary>
    public sealed class AudioCollector : Collector
    {
        public override string Name => "audio";
        public override string Label => "Audio (Core Audio)";
        public override string Topic => "audio";

        private string _last;

        public AudioCollector(PulseApp app) : base(app) { }

        public override void Start()
        {
            _last = null;
            Source = "Windows Core Audio";
        }

        public override JObj Collect()
        {
            var s = CoreAudio.Snapshot();
            var data = new JObj
            {
                ["volume"] = s.level.HasValue ? Math.Round(s.level.Value * 100) : (object)null,
                ["muted"] = s.muted,
                ["mic_muted"] = s.micMuted,
                ["has_mic"] = s.micMuted.HasValue,
            };
            string fp = Json.Serialize(data);
            if (fp == _last) return null;
            _last = fp;
            return data;
        }

        /// <summary>Force la publication au prochain tour (après une action).</summary>
        public void Invalidate()
        {
            _last = null;
            CoreAudio.InvalidateCache();
        }
    }
}
