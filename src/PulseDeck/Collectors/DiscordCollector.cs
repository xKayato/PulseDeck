using System;
using System.Diagnostics;
using PulseDeck.Core;
using PulseDeck.Discord;

namespace PulseDeck.Collectors
{
    /// <summary>Statut vocal Discord (salon, membres, qui parle, micro/casque coupés).
    /// Connecté à Discord seulement pendant qu'un écran affiche le widget Discord.</summary>
    public sealed class DiscordCollector : Collector
    {
        public override string Name => "discord";
        public override string Label => "Discord (statut vocal)";
        public override string Topic => "discord";
        public override int IntervalMs => 250; // « qui parle » doit être réactif ; sinon simple lecture d'état

        private readonly DiscordRpc _rpc;
        private int _lastVersion = -1;
        private bool _lastConnected;
        private readonly Stopwatch _retry = new Stopwatch();

        public DiscordCollector(PulseApp app, DiscordRpc rpc) : base(app) { _rpc = rpc; }

        public override void Start()
        {
            Source = "API locale Discord";
            _lastVersion = -1;
            TryConnect();
        }

        public override void Stop() => _rpc.Disconnect();

        private void TryConnect()
        {
            _retry.Restart();
            try { _rpc.EnsureConnectedAsync().GetAwaiter().GetResult(); }
            catch (Exception ex) { Log.Debug("Discord : " + ex.Message); }
        }

        public override JObj Collect()
        {
            // Discord fermé puis relancé : nouvelle tentative toutes les 10 s
            if (!_rpc.Connected && _rpc.Configured && _rpc.Authorized && _retry.ElapsedMilliseconds > 10000) TryConnect();
            int v = _rpc.Version;
            bool connected = _rpc.Connected;
            if (v == _lastVersion && connected == _lastConnected) return null;
            _lastVersion = v;
            _lastConnected = connected;
            return _rpc.ToJson();
        }
    }
}
