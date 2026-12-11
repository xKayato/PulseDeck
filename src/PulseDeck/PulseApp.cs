using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using PulseDeck.Collectors;
using PulseDeck.Core;
using PulseDeck.Net;

namespace PulseDeck
{
    /// <summary>Contexte applicatif : config, scheduler, hub WebSocket, serveur HTTP.</summary>
    public sealed class PulseApp
    {
        public static readonly string Version =
            Assembly.GetExecutingAssembly().GetName().Version is Version v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

        public Config Config { get; }
        public Scheduler Scheduler { get; }
        public Hub Hub { get; }
        public int Port { get; private set; }
        public List<string> BoundAddresses { get; private set; } = new List<string>();
        private readonly Stopwatch _uptime = Stopwatch.StartNew();
        private HttpServer _server;

        public TimeSpan Uptime => _uptime.Elapsed;
        public HttpServer Server => _server;

        public PulseApp(Config config)
        {
            Config = config;
            Hub = new Hub(this);
            Scheduler = new Scheduler(config, (topic, data) => Hub.PublishAsync(topic, data));
            Scheduler.ModulesChanged += () => { _ = Hub.BroadcastModules(); };
            Scheduler.SleepEntered += ScheduleTrim;
            History = new History(config.GetInt("sensors.history_seconds", 300));

            Sensors = new SensorsCollector(this);
            Scheduler.Register(new ClockCollector(this));
            Scheduler.Register(Sensors);
            foreach (var p in Sensors.Providers) Scheduler.RegisterSubModule(Sensors.Name, p);
            Scheduler.Register(new ProcessesCollector(this));
            Smtc = new Media.Smtc();
            Scheduler.Register(new MediaCollector(this, Smtc));
            Audio = new AudioCollector(this);
            Scheduler.Register(Audio);
            Mixer = new MixerCollector(this);
            Scheduler.Register(Mixer);
            Discord = new global::PulseDeck.Discord.DiscordRpc(config);
            Scheduler.Register(new DiscordCollector(this, Discord));
            Obs = new global::PulseDeck.Obs.ObsClient(config);
            Scheduler.Register(new ObsCollector(this, Obs));
            Scheduler.Register(new AutoProfileCollector(this));
            Scheduler.Register(new SelfMonCollector(this));
            Launchers = new Actions.Launchers(config);
            Actions = new Actions.ActionRunner(this);
            Templates = new TemplateStore();
        }

        public Media.Smtc Smtc { get; }
        public global::PulseDeck.Discord.DiscordRpc Discord { get; }
        public global::PulseDeck.Obs.ObsClient Obs { get; }
        public AudioCollector Audio { get; }
        public MixerCollector Mixer { get; }
        public Actions.ActionRunner Actions { get; }
        public Actions.Launchers Launchers { get; }
        public TemplateStore Templates { get; }

        public History History { get; }
        public SensorsCollector Sensors { get; }

        private int _trimGeneration;

        /// <summary>En veille : libère la mémoire inutilisée (le dashboard fermé ne coûte rien).</summary>
        private void ScheduleTrim()
        {
            int gen = Interlocked.Increment(ref _trimGeneration);
            Task.Delay(5000).ContinueWith(_ =>
            {
                if (gen != _trimGeneration || !Scheduler.Sleeping) return;
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                Native.Win32.EmptyWorkingSet(Native.Win32.GetCurrentProcess());
                Log.Debug("Veille : mémoire compactée");
            });
        }

        /// <summary>Token via Authorization: Bearer, cookie pd_token ou ?token=.</summary>
        public bool IsAuthenticated(HttpRequest req)
        {
            string candidate = null;
            var auth = req.Header("Authorization");
            if (auth != null && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) candidate = auth.Substring(7).Trim();
            if (string.IsNullOrEmpty(candidate)) candidate = req.Cookie(Security.CookieName);
            if (string.IsNullOrEmpty(candidate)) candidate = req.QueryValue("token");
            return Security.TokenMatches(candidate, Config.Token);
        }

        public void Start()
        {
            Port = Config.PortOverride ?? Config.GetInt("server.port", 8787);
            var routes = new Routes(this);
            _server = new HttpServer(routes.Dispatch, Routes.Decorate);
            var hosts = NetInfo.BindAddresses(Config.Get("server.bind") ?? "auto", AllowedPublicAdapters(), AutoPublicPhysical);
            if (Config.GetBool("server.https", true))
            {
                // Même port en HTTP et HTTPS : HTTPS donne un « contexte sécurisé » (anti-veille natif sur Firefox/Chrome)
                try
                {
                    var ips = hosts.Contains("0.0.0.0") ? NetInfo.PrivateIPv4Addresses() : hosts.ToList();
                    _server.Certificate = LocalTls.LoadOrCreate(Config, ips);
                }
                catch (Exception ex) { Log.Warn("HTTPS local indisponible : " + ex.Message); }
            }
            BoundAddresses = _server.Start(hosts, Port);
            if (BoundAddresses.Count == 0)
                throw new InvalidOperationException($"Aucune interface disponible sur le port {Port} (déjà utilisé ?)");
            Log.Info($"PulseDeck {Version} en écoute sur {string.Join(", ", BoundAddresses)} (port {Port})");
            var lan = BoundAddresses.FirstOrDefault(h => h != "127.0.0.1");
            if (lan != null) Log.Info($"Dashboard téléphone : http://{lan}:{Port}/dashboard");
        }

        public bool HttpsEnabled => _server?.Certificate != null;

        /// <summary>Réseaux en profil Public : les vraies cartes (Ethernet, Wi-Fi) sont acceptées automatiquement,
        /// comme le font les applis de partage local, sauf si l'utilisateur choisit de les bloquer.</summary>
        public bool AutoPublicPhysical
        {
            get => Config.GetString("server.public_networks", "auto") != "block";
            set => Config.Set("server.public_networks", value ? "auto" : "block");
        }

        /// <summary>Noms des cartes en profil Public que PulseDeck doit pouvoir utiliser (pour le pare-feu).</summary>
        public List<string> PublicFirewallInterfaces()
        {
            var allowed = AllowedPublicAdapters();
            return NetworkCategory.Adapters()
                .Where(a => (AutoPublicPhysical && a.Physical) || allowed.Contains(a.Id))
                .Select(a => a.Name).Distinct().ToList();
        }

        /// <summary>Identifiants des cartes réseau en profil Public que l'utilisateur a autorisées.</summary>
        public HashSet<string> AllowedPublicAdapters() =>
            new HashSet<string>((Config.Get("server.public_adapters") as List<object>)?.OfType<string>() ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);

        public void SetPublicAdapterAllowed(string adapterId, bool allowed)
        {
            var set = AllowedPublicAdapters();
            if (allowed) set.Add(adapterId); else set.Remove(adapterId);
            Config.Set("server.public_adapters", set.Cast<object>().ToList());
        }

        private readonly object _bindGate = new object();

        /// <summary>Réécoute sur les interfaces actuelles (après un changement de réseau autorisé) :
        /// les écrans se reconnectent seuls.</summary>
        public void Rebind()
        {
            lock (_bindGate)
            {
                Hub.CloseAll();
                _server?.Stop();
                Start();
            }
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _tickets =
            new System.Collections.Concurrent.ConcurrentDictionary<string, DateTime>(StringComparer.Ordinal);

        /// <summary>Lien d'ouverture locale : ticket à usage unique valable 60 s (le token n'apparaît jamais
        /// dans l'historique du navigateur, qui peut être synchronisé dans le cloud).</summary>
        public string LocalUrl(string page = "/dashboard")
        {
            foreach (var kv in _tickets) if (kv.Value < DateTime.UtcNow) _tickets.TryRemove(kv.Key, out _);
            string ticket = Config.NewToken();
            _tickets[ticket] = DateTime.UtcNow.AddSeconds(60);
            return $"http://127.0.0.1:{Port}/auth?ticket={ticket}&next={Uri.EscapeDataString(page)}";
        }

        /// <summary>Consomme un ticket (une seule fois, avant expiration).</summary>
        public bool UseTicket(string ticket) =>
            !string.IsNullOrEmpty(ticket) && _tickets.TryRemove(ticket, out var exp) && exp >= DateTime.UtcNow;

        /// <summary>Nouveau token + PIN ; tous les écrans sont déconnectés et doivent se réappairer.</summary>
        public void RegenerateSecrets()
        {
            Config.RegenerateSecrets();
            Hub.CloseAll();
            Log.Warn("PIN et token régénérés : tous les écrans ont été déconnectés");
        }

        public void Stop()
        {
            Log.Info("Arrêt en cours…");
            Scheduler.StopAll();
            Hub.CloseAll();
            _server?.Stop();
        }
    }
}
