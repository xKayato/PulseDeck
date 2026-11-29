using System;
using System.Diagnostics;
using PulseDeck.Core;
using PulseDeck.Obs;

namespace PulseDeck.Collectors
{
    /// <summary>État d'OBS (scène, live, enregistrement, relecture, sources coupées). Piloté par les
    /// événements d'obs-websocket : la collecte ne fait que comparer un numéro de version.
    /// Connecté pendant qu'un écran affiche OBS, puis 60 s encore.</summary>
    public sealed class ObsCollector : Collector
    {
        public override string Name => "obs";
        public override string Label => "OBS Studio (obs-websocket)";
        public override string Topic => "obs";
        public override int IntervalMs => 500;

        private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(60);
        private readonly ObsClient _obs;
        private readonly Stopwatch _retry = new Stopwatch();
        private int _failures, _lastVersion = -1;
        private bool _lastConnected;

        public ObsCollector(PulseApp app, ObsClient obs) : base(app) { _obs = obs; }

        public override void Start()
        {
            Source = "API locale OBS";
            _lastVersion = -1;
            _obs.CancelScheduledDisconnect();
            if (!_obs.Connected && _obs.Enabled) TryConnect();
        }

        public override void Stop() => _obs.ScheduleDisconnect(KeepAlive);

        private void TryConnect()
        {
            _retry.Restart();
            try
            {
                _obs.EnsureConnectedAsync().GetAwaiter().GetResult();
                _failures = 0;
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is AggregateException)
            {
                _failures++;
            }
        }

        public override JObj Collect()
        {
            // OBS fermé puis relancé : nouvelles tentatives espacées (10 s, 20 s… jusqu'à 60 s)
            long wait = Math.Min(60000, 10000L * Math.Max(1, _failures));
            if (!_obs.Connected && _obs.Enabled && _retry.ElapsedMilliseconds > wait) TryConnect();
            int v = _obs.Version;
            bool connected = _obs.Connected;
            if (v == _lastVersion && connected == _lastConnected) return null;
            _lastVersion = v;
            _lastConnected = connected;
            return _obs.ToJson();
        }
    }
}
