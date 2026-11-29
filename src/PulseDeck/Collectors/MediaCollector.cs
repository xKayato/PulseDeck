using System;
using PulseDeck.Core;
using PulseDeck.Media;
using Windows.Foundation;
using Windows.Media.Control;

namespace PulseDeck.Collectors
{
    /// <summary>Média en cours (titre, artiste, appli, pochette, progression) via SMTC.
    /// Publie seulement quand quelque chose change (et un battement toutes les 5 s pour la position).</summary>
    public sealed class MediaCollector : Collector
    {
        public override string Name => "media";
        public override string Label => "Média (SMTC)";
        public override string Topic => "media";

        private readonly Smtc _smtc;
        private GlobalSystemMediaTransportControlsSession _session;
        private volatile bool _propsDirty = true;
        private string _title, _artist, _album;
        private string _lastFingerprint;
        private DateTime _lastPublish;
        private double _lastPos;
        private long _ticks;
        private TypedEventHandler<GlobalSystemMediaTransportControlsSession, MediaPropertiesChangedEventArgs> _onProps;

        public MediaCollector(PulseApp app, Smtc smtc) : base(app) { _smtc = smtc; }

        public override void Start()
        {
            _smtc.Manager();
            _onProps = (s, e) => _propsDirty = true;
            _lastFingerprint = null;
            Source = "Windows SMTC";
        }

        public override void Stop()
        {
            Detach();
            _lastFingerprint = null;
        }

        private void Detach()
        {
            if (_session != null)
            {
                try { _session.MediaPropertiesChanged -= _onProps; } catch (Exception) { }
                _session = null;
            }
        }

        public override JObj Collect()
        {
            var s = _smtc.Current();
            if (!SameSession(s, _session))
            {
                Detach();
                _session = s;
                if (s != null) s.MediaPropertiesChanged += _onProps;
                _propsDirty = true;
            }
            // Filet de sécurité si une appli ne signale pas ses changements : relecture toutes les 15 s
            // (titres seulement ; la pochette n'est relue que si le morceau a changé)
            if (++_ticks % 15 == 0) _propsDirty = true;
            if (s == null)
            {
                return Publish(new JObj { ["active"] = false }, "none", 0);
            }
            if (_propsDirty)
            {
                _propsDirty = false;
                var p = _smtc.ReadPropertiesAsync(s).GetAwaiter().GetResult();
                _title = p.title; _artist = p.artist; _album = p.album;
            }
            var snap = _smtc.Read(s);
            var data = new JObj
            {
                ["active"] = true,
                ["app"] = snap.App,
                ["title"] = _title,
                ["artist"] = _artist,
                ["album"] = _album,
                ["status"] = snap.Status,
                ["position_s"] = Math.Round(snap.PositionS, 1),
                ["duration_s"] = Math.Round(snap.DurationS, 1),
                ["can"] = new JObj { ["play_pause"] = snap.CanPlayPause, ["next"] = snap.CanNext, ["prev"] = snap.CanPrev, ["seek"] = snap.CanSeek },
                ["thumb"] = _smtc.ThumbHash == null ? null : "/api/media/thumb?v=" + _smtc.ThumbHash,
                ["ts"] = snap.UpdatedMs,
            };
            string fp = string.Join("|", snap.App, _title, _artist, snap.Status, snap.DurationS, _smtc.ThumbHash,
                snap.CanPlayPause, snap.CanNext, snap.CanPrev, snap.CanSeek);
            return Publish(data, fp, snap.PositionS, snap.Status == "playing");
        }

        private static bool SameSession(GlobalSystemMediaTransportControlsSession a, GlobalSystemMediaTransportControlsSession b)
        {
            if (a == null || b == null) return a == null && b == null;
            return a.SourceAppUserModelId == b.SourceAppUserModelId;
        }

        /// <summary>Publie si l'état change, si la position saute (seek) ou toutes les 5 s en lecture.</summary>
        private JObj Publish(JObj data, string fingerprint, double pos, bool playing = false)
        {
            var now = DateTime.UtcNow;
            double expected = _lastPos + (playing ? (now - _lastPublish).TotalSeconds : 0);
            bool jumped = Math.Abs(pos - expected) > 2.5;
            bool heartbeat = playing && (now - _lastPublish).TotalSeconds >= 5;
            if (fingerprint == _lastFingerprint && !jumped && !heartbeat) return null;
            _lastFingerprint = fingerprint;
            _lastPublish = now;
            _lastPos = pos;
            return data;
        }
    }
}
