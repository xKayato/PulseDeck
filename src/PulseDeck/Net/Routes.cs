using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PulseDeck.Core;

namespace PulseDeck.Net
{
    /// <summary>Routage HTTP : pages, API, statiques, WebSocket.</summary>
    public sealed class Routes
    {
        private readonly PulseApp _app;
        private readonly PinGuard _pinGuard;
        private readonly Dictionary<string, Func<HttpRequest, Task<HttpResponse>>> _exact =
            new Dictionary<string, Func<HttpRequest, Task<HttpResponse>>>(StringComparer.Ordinal);
        private readonly List<KeyValuePair<string, Func<HttpRequest, Task<HttpResponse>>>> _prefix =
            new List<KeyValuePair<string, Func<HttpRequest, Task<HttpResponse>>>>();

        public static readonly Dictionary<string, string> SecurityHeaders = new Dictionary<string, string>
        {
            ["X-Content-Type-Options"] = "nosniff",
            ["Referrer-Policy"] = "no-referrer",
            ["X-Frame-Options"] = "DENY",
            ["Content-Security-Policy"] =
                "default-src 'self'; img-src 'self' data: blob:; style-src 'self' 'unsafe-inline'; " +
                "script-src 'self'; connect-src 'self' ws: wss:; frame-ancestors 'none'; base-uri 'none'",
            ["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()",
        };

        public Routes(PulseApp app)
        {
            _app = app;
            _pinGuard = new PinGuard(app.Config.GetInt("security.pin_max_attempts", 5), app.Config.GetInt("security.pin_lockout_seconds", 300));

            Get("/", _ => HttpResponse.Redirect("/dashboard"));
            Get("/dashboard", _ => Page("dashboard"));   // public sur le LAN : écran PIN si non authentifié
            Get("/editor", Editor);
            Get("/auth", AuthWithToken);
            Get("/ws", req => _app.Hub.Handle(req));
            Post("/api/login", Login);
            Get("/api/session", req => HttpResponse.JsonBody(new JObj
            {
                ["authenticated"] = _app.IsAuthenticated(req),
                ["local"] = Security.IsLoopback(req.Remote),
            }));
            Get("/api/status", Status);
            Post("/api/pause", Pause);
            Get("/api/network", Network);
            Get("/api/gpus", Gpus);
            Get("/api/dashboard", Dashboard);
            Get("/api/templates", req => { RequireAuth(req); return HttpResponse.JsonBody(new JObj { ["templates"] = _templates.List().Cast<object>().ToList() }); });
            PrefixGet("/api/templates/", TemplateById);
            Get("/api/settings", req => { RequireAuth(req); return HttpResponse.JsonBody(_app.Config.PublicView()); });
            Post("/api/settings", Settings);
            PrefixPost("/api/modules/", ToggleModule);
            PrefixGet("/static/", Static);
        }

        // ------------------------------------------------------------ enregistrement
        private void Get(string path, Func<HttpRequest, HttpResponse> h) => _exact["GET " + path] = r => Task.FromResult(h(r));
        private void Post(string path, Func<HttpRequest, HttpResponse> h) => _exact["POST " + path] = r => Task.FromResult(h(r));
        private void PrefixGet(string p, Func<HttpRequest, HttpResponse> h) => _prefix.Add(new KeyValuePair<string, Func<HttpRequest, Task<HttpResponse>>>("GET " + p, r => Task.FromResult(h(r))));
        private void PrefixPost(string p, Func<HttpRequest, HttpResponse> h) => _prefix.Add(new KeyValuePair<string, Func<HttpRequest, Task<HttpResponse>>>("POST " + p, r => Task.FromResult(h(r))));

        public Task<HttpResponse> Dispatch(HttpRequest req)
        {
            // Anti DNS-rebinding (le filtrage IP est fait à l'acceptation du socket)
            if (!Security.IsLocalHostHeader(req.Host))
            {
                Log.Warn("Requête refusée (Host suspect) : " + req.Host);
                throw new HttpError(403, "hôte non autorisé");
            }
            string method = req.Method == "HEAD" ? "GET" : req.Method;
            string key = method + " " + req.Path;
            if (_exact.TryGetValue(key, out var h)) return h(req);
            foreach (var p in _prefix)
                if (key.StartsWith(p.Key, StringComparison.Ordinal)) return p.Value(req);
            bool pathExists = _exact.Keys.Any(k => k.EndsWith(" " + req.Path, StringComparison.Ordinal));
            throw new HttpError(pathExists ? 405 : 404, pathExists ? "méthode non autorisée" : "introuvable");
        }

        public static void Decorate(HttpResponse resp)
        {
            foreach (var kv in SecurityHeaders)
                if (!resp.Headers.ContainsKey(kv.Key)) resp.Headers[kv.Key] = kv.Value;
        }

        // --------------------------------------------------------------- helpers
        private void RequireAuth(HttpRequest req)
        {
            if (!_app.IsAuthenticated(req)) throw new HttpError(401, "token requis");
        }

        private static void RequireLocal(HttpRequest req)
        {
            if (!Security.IsLoopback(req.Remote)) throw new HttpError(403, "accessible uniquement depuis ce PC (127.0.0.1)");
        }

        private HttpResponse Page(string name)
        {
            var path = Path.Combine(Paths.WebDir, name, "index.html");
            if (!File.Exists(path)) throw new HttpError(404, "page introuvable");
            var resp = HttpResponse.Bytes(File.ReadAllBytes(path), "text/html; charset=utf-8");
            resp.Headers["Cache-Control"] = "no-cache";
            return resp;
        }

        // ---------------------------------------------------------------- pages
        private HttpResponse Editor(HttpRequest req)
        {
            RequireLocal(req);
            if (!_app.IsAuthenticated(req)) throw new HttpError(401, "ouvrez l'éditeur depuis l'icône de la barre des tâches");
            return Page("editor");
        }

        /// <summary>Lien du QR Code : /auth?token=… → cookie → redirection (token retiré de l'URL).</summary>
        private HttpResponse AuthWithToken(HttpRequest req)
        {
            string token = req.QueryValue("token");
            if (!Security.TokenMatches(token, _app.Config.Token)) throw new HttpError(401, "token invalide");
            string next = req.QueryValue("next");
            if (next != "/dashboard" && next != "/editor") next = "/dashboard";
            return HttpResponse.Redirect(next).WithCookie(Security.CookieName, token, Security.CookieMaxAge);
        }

        private HttpResponse Static(HttpRequest req)
        {
            string rel = req.Path.Substring("/static/".Length);
            string full = StaticFiles.Resolve(Paths.WebDir, rel);
            if (full == null) throw new HttpError(404, "introuvable");
            return StaticFiles.Serve(req, full);
        }

        // ------------------------------------------------------------------ API
        private HttpResponse Login(HttpRequest req)
        {
            string ip = req.RemoteString;
            int wait = _pinGuard.RetryAfter(ip);
            if (wait > 0)
                return HttpResponse.JsonBody(new JObj { ["ok"] = false, ["error"] = "trop d'essais", ["retry_after"] = (long)wait }, 429);
            string pin = req.BodyJson().Get("pin")?.ToString() ?? "";
            if (!Security.TokenMatches(pin, _app.Config.Pin))
            {
                _pinGuard.RecordFailure(ip);
                Log.Warn("PIN incorrect depuis " + ip);
                return HttpResponse.JsonBody(new JObj { ["ok"] = false, ["error"] = "PIN incorrect" }, 401);
            }
            _pinGuard.Reset(ip);
            string token = _app.Config.Token;
            return HttpResponse.JsonBody(new JObj { ["ok"] = true, ["token"] = token })
                .WithCookie(Security.CookieName, token, Security.CookieMaxAge);
        }

        private HttpResponse Status(HttpRequest req)
        {
            RequireAuth(req);
            var proc = Process.GetCurrentProcess();
            return HttpResponse.JsonBody(new JObj
            {
                ["version"] = PulseApp.Version,
                ["uptime_s"] = Math.Round(_app.Uptime.TotalSeconds, 1),
                ["paused"] = _app.Scheduler.Paused,
                ["sleeping"] = _app.Scheduler.Sleeping,
                ["clients"] = (long)_app.Hub.ClientCount,
                ["active_topics"] = _app.Hub.ActiveTopics().OrderBy(t => t, StringComparer.Ordinal).ToList(),
                ["process"] = new JObj
                {
                    ["private_mb"] = Math.Round(proc.PrivateMemorySize64 / 1048576.0, 1),
                    ["working_set_mb"] = Math.Round(proc.WorkingSet64 / 1048576.0, 1),
                    ["threads"] = (long)proc.Threads.Count,
                },
                ["modules"] = _app.Scheduler.ModulesInfo(),
            });
        }

        private HttpResponse Pause(HttpRequest req)
        {
            RequireAuth(req);
            var body = req.BodyJson();
            bool paused = body.Get("paused") is bool b ? b : !_app.Scheduler.Paused;
            _app.Scheduler.SetPaused(paused);
            return HttpResponse.JsonBody(new JObj { ["ok"] = true, ["paused"] = paused });
        }

        private HttpResponse ToggleModule(HttpRequest req)
        {
            RequireAuth(req);
            string name = req.Path.Substring("/api/modules/".Length);
            if (!(req.BodyJson().Get("enabled") is bool enabled)) throw new HttpError(400, "attendu : {\"enabled\": true|false}");
            try { _app.Scheduler.SetModuleEnabled(name, enabled); }
            catch (KeyNotFoundException) { throw new HttpError(404, "module inconnu : " + name); }
            _ = _app.Hub.BroadcastModules();
            return HttpResponse.JsonBody(new JObj { ["ok"] = true, ["name"] = name, ["enabled"] = enabled });
        }

        private readonly TemplateStore _templates = new TemplateStore();

        /// <summary>Template actif + thème par défaut (le téléphone peut surcharger le thème localement).</summary>
        private HttpResponse Dashboard(HttpRequest req)
        {
            RequireAuth(req);
            string id = req.QueryValue("template") ?? _app.Config.GetString("dashboard.template", "gaming-paysage");
            var t = _templates.Get(id) ?? _templates.Get("gaming-paysage") ?? _templates.List().Select(x => _templates.Get(x.Str("id"))).FirstOrDefault();
            if (t == null) throw new HttpError(404, "aucun template disponible");
            return HttpResponse.JsonBody(new JObj
            {
                ["template"] = t,
                ["theme"] = t.Str("theme") ?? _app.Config.GetString("dashboard.theme", "dark"),
                ["templates"] = _templates.List().Cast<object>().ToList(),
            });
        }

        private HttpResponse TemplateById(HttpRequest req)
        {
            RequireAuth(req);
            string id = req.Path.Substring("/api/templates/".Length);
            var t = _templates.Get(id) ?? throw new HttpError(404, "template introuvable");
            return HttpResponse.JsonBody(t);
        }

        private HttpResponse Gpus(HttpRequest req)
        {
            RequireAuth(req);
            _app.Sensors.EnsureInitialized();
            return HttpResponse.JsonBody(new JObj
            {
                ["setting"] = _app.Config.GetString("sensors.gpu", "auto"),
                ["selected"] = _app.Sensors.SelectedGpuId(),
                ["gpus"] = _app.Sensors.Gpus.Select(g => (object)new JObj
                {
                    ["id"] = g.Id,
                    ["name"] = g.Name,
                    ["vendor"] = g.Vendor,
                    ["integrated"] = g.Integrated,
                    ["integrated_source"] = g.IntegratedSource,
                    ["vram_mb"] = Math.Round(g.DedicatedMb),
                }).ToList(),
            });
        }

        /// <summary>Réglages modifiables : liste blanche stricte de clés et de valeurs.</summary>
        private HttpResponse Settings(HttpRequest req)
        {
            RequireAuth(req);
            var body = req.BodyJson();
            var applied = new JObj();
            if (body.Get("sensors.gpu") is string gpu)
            {
                _app.Sensors.EnsureInitialized();
                if (gpu != "auto" && !_app.Sensors.Gpus.Any(g => g.Id == gpu)) throw new HttpError(400, "GPU inconnu : " + gpu);
                _app.Config.Set("sensors.gpu", gpu);
                applied["sensors.gpu"] = gpu;
            }
            if (body.Get("sensors.history_seconds") != null)
            {
                int s = (int)Json.ToDouble(body.Get("sensors.history_seconds"));
                if (s != 120 && s != 300 && s != 900) throw new HttpError(400, "history_seconds : 120, 300 ou 900");
                _app.Config.Set("sensors.history_seconds", (long)s);
                _app.History.Resize(s);
                applied["sensors.history_seconds"] = (long)s;
            }
            if (applied.Count == 0) throw new HttpError(400, "aucun réglage reconnu");
            return HttpResponse.JsonBody(new JObj { ["ok"] = true, ["applied"] = applied });
        }

        private HttpResponse Network(HttpRequest req)
        {
            RequireAuth(req);
            RequireLocal(req);
            int port = _app.Port;
            var ips = NetInfo.PrivateIPv4Addresses();
            return HttpResponse.JsonBody(new JObj
            {
                ["port"] = (long)port,
                ["addresses"] = ips.Cast<object>().ToList(),
                ["urls"] = ips.Select(ip => (object)$"http://{ip}:{port}/dashboard").ToList(),
            });
        }
    }
}
