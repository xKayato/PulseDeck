using System;
using System.Diagnostics;
using PulseDeck.Core;
using PulseDeck.Discord;

namespace PulseDeck.Collectors
{
    /// <summary>Statut vocal Discord (salon, membres, qui parle, micro/casque coupés).
    /// Connecté à Discord pendant qu'un écran affiche le widget Discord, puis 60 s encore
    /// (un changement de profil ne provoque pas de reconnexion).</summary>
    public sealed class DiscordCollector : Collector
    {
        public override string Name => "discord";
        public override string Label => "Discord (statut vocal)";
        public override string Topic => "discord";
        public override int IntervalMs => 250; // « qui parle » doit être réactif ; sinon simple lecture d'état

        private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(60);
        private readonly DiscordRpc _rpc;
        private int _lastVersion = -1;
        private bool _lastConnected;
        private string _lastError;
        private readonly Stopwatch _retry = new Stopwatch();
        private int _failures;

        public DiscordCollector(PulseApp app, DiscordRpc rpc) : base(app) { _rpc = rpc; }

        public override void Start()
        {
            Source = "API locale Discord";
            _lastVersion = -1;
            _rpc.CancelScheduledDisconnect();
            if (!_rpc.Connected) TryConnect();
        }

        public override void Stop() => _rpc.ScheduleDisconnect(KeepAlive);

        private void TryConnect()
        {
            _retry.Restart();
            try
            {
                _rpc.EnsureConnectedAsync().GetAwaiter().GetResult();
                _failures = 0;
            }
            catch (Exception ex)
            {
                _failures++;
                Log.Debug("Discord : " + ex.Message);
            }
        }

        public override JObj Collect()
        {
            // Discord fermé puis relancé : nouvelles tentatives espacées (10 s, 20 s… jusqu'à 60 s)
            long wait = Math.Min(60000, 10000L * Math.Max(1, _failures));
            if (!_rpc.Connected && _rpc.Configured && _rpc.Authorized && _retry.ElapsedMilliseconds > wait) TryConnect();
            int v = _rpc.Version;
            bool connected = _rpc.Connected;
            string err = _rpc.LastError;
            if (v == _lastVersion && connected == _lastConnected && err == _lastError) return null;
            _lastVersion = v;
            _lastConnected = connected;
            _lastError = err;
            return _rpc.ToJson();
        }
    }
}
