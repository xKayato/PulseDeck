using System;
using PulseDeck.Core;

namespace PulseDeck.Collectors
{
    /// <summary>Heure & date du PC (le téléphone peut avoir une autre heure / un autre fuseau).</summary>
    public sealed class ClockCollector : Collector
    {
        public ClockCollector(PulseApp app) : base(app) { }
        public override string Name => "clock";
        public override string Label => "Horloge";
        public override string Topic => "clock";

        public override JObj Collect()
        {
            var now = DateTimeOffset.Now;
            return new JObj
            {
                ["epoch_ms"] = now.ToUnixTimeMilliseconds(),
                ["iso"] = now.ToString("yyyy-MM-ddTHH:mm:sszzz"),
                ["tz_offset_min"] = (long)now.Offset.TotalMinutes,
            };
        }
    }
}
