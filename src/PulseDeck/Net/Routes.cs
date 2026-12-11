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
                "default-src 'self'; img-src 'self' data: blob:; media-src 'self'; style-src 'self' 'unsafe-inline'; " +
                "script-src 'self'; connect-src 'self' ws: wss:; object-src 'none'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'",
            ["Cross-Origin-Opener-Policy"] = "same-origin",
            ["Cross-Origin-Resource-Policy"] = "same-origin",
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
                ["https"] = _app.HttpsEnabled,
            }));
            Get("/api/status", Status);
            Post("/api/pause", Pause);
            Get("/api/network", Network);
            Get("/api/gpus", Gpus);
            Get("/api/dashboard", Dashboard);
            _exact["POST /api/action"] = RunButton;
            _exact["POST /api/media"] = MediaCommand;
            Post("/api/audio", AudioCommand);
            Get("/api/media/thumb", MediaThumb);
            Get("/api/templates", req => { RequireAuth(req); return HttpResponse.JsonBody(new JObj { ["templates"] = _templates.List().Cast<object>().ToList() }); });
            PrefixGet("/api/templates/", TemplateById);
            Get("/api/settings", req => { RequireAuth(req); return HttpResponse.JsonBody(_app.Config.PublicView()); });
            Post("/api/settings", Settings);
            PrefixPost("/api/modules/", ToggleModule);
            // Éditeur HUD : 127.0.0.1 uniquement
            Get("/api/editor/meta", EditorMeta);
            Get("/api/editor/pairing", EditorPairing);
            Get("/api/editor/launchers", LaunchersList);
            Post("/api/editor/launchers", LaunchersAdd);
            _exact["POST /api/editor/launchers/browse"] = LaunchersBrowse;
            Post("/api/editor/launchers/remove", req =>
            {
                RequireEditor(req);
                _app.Launchers.Remove(req.BodyJson().Str("id"));
                return HttpResponse.JsonBody(new JObj { ["launchers"] = _app.Launchers.List().Cast<object>().ToList() });
            });
            Get("/api/editor/hwinfo", req =>
            {
                RequireEditor(req);
                try { return HttpResponse.JsonBody(new JObj { ["available"] = true, ["readings"] = Sensors.HwinfoProvider.Catalog().Cast<object>().ToList() }); }
                catch (Exception ex) when (ex is InvalidOperationException || ex is UnauthorizedAccessException || ex is System.IO.IOException)
                { return HttpResponse.JsonBody(new JObj { ["available"] = false, ["error"] = ex.Message, ["readings"] = new List<object>() }); }
            });
            Get("/api/editor/discord", req => { RequireEditor(req); return HttpResponse.JsonBody(DiscordStatus()); });
            Post("/api/editor/discord", DiscordSave);
            _exact["POST /api/editor/discord/connect"] = DiscordConnect;
            Post("/api/editor/discord/forget", req => { RequireEditor(req); _app.Discord.Forget(); return HttpResponse.JsonBody(DiscordStatus()); });
            _exact["POST /api/discord"] = DiscordCommand;
            _exact["POST /api/obs"] = ObsCommand;
            Get("/api/editor/drives", req => { RequireEditor(req); return HttpResponse.JsonBody(DrivesStatus()); });
            Post("/api/editor/drives", DrivesSave);
            Get("/api/editor/autoprofile", req => { RequireEditor(req); return HttpResponse.JsonBody(AutoProfileStatus(true)); });
            Post("/api/editor/autoprofile", AutoProfileSave);
            _exact["GET /api/editor/obs"] = ObsStatus;
            _exact["POST /api/editor/obs"] = ObsSave;
            Get("/api/editor/qr.svg", EditorQr);
            Post("/api/editor/active", EditorSetActive);
            _prefix.Add(new KeyValuePair<string, Func<HttpRequest, Task<HttpResponse>>>("PUT /api/editor/templates/", r => Task.FromResult(EditorSave(r))));
            _prefix.Add(new KeyValuePair<string, Func<HttpRequest, Task<HttpResponse>>>("DELETE /api/editor/templates/", r => Task.FromResult(EditorDelete(r))));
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
            // Anti-CSRF : toute requête qui modifie quelque chose doit porter un en-tête personnalisé,
            // impossible à envoyer depuis un autre site sans pré-vérification CORS (jamais accordée).
            if ((method == "POST" || method == "PUT" || method == "DELETE") && req.Header("X-PulseDeck") != "1")
                throw new HttpError(403, "en-tête X-PulseDeck requis");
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
            if (!resp.Headers.ContainsKey("Cache-Control") && resp.ContentType != null && resp.ContentType.StartsWith("application/json"))
                resp.Headers["Cache-Control"] = "no-store";
        }

        // --------------------------------------------------------------- helpers
        private void RequireAuth(HttpRequest req)
        {
            if (!_app.IsAuthenticated(req)) throw new HttpError(401, "token requis");
        }

        private static void RequireLocal(HttpRequest req)
        {
            if (!Security.IsLoopback(req.Remote) || !Security.IsLoopbackHostHeader(req.Host))
                throw new HttpError(403, "accessible uniquement depuis ce PC (127.0.0.1)");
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
            // Ticket à usage unique (ouverture depuis la barre des tâches, sur ce PC uniquement)
            if (token == null && Security.IsLoopback(req.Remote) && _app.UseTicket(req.QueryValue("ticket"))) token = _app.Config.Token;
            if (!Security.TokenMatches(token, _app.Config.Token)) throw new HttpError(401, "lien invalide ou expiré : rouvrez-le depuis l'icône PulseDeck");
            string next = req.QueryValue("next") ?? "";
            // Page autorisée, éventuellement avec un panneau à ouvrir (ex. /editor#drives) : jamais une autre adresse
            int hash = next.IndexOf('#');
            string page = hash >= 0 ? next.Substring(0, hash) : next, panel = hash >= 0 ? next.Substring(hash + 1) : "";
            if ((page != "/dashboard" && page != "/editor") || !System.Text.RegularExpressions.Regex.IsMatch(panel, "^[a-z]{0,20}\\z")) next = "/dashboard";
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

        private TemplateStore _templates => _app.Templates;

        // -------------------------------------------------------------- actions
        /// <summary>Bouton : le client désigne un bouton d'un template ; l'action exécutée est celle
        /// enregistrée dans le template côté PC (jamais une action fournie par le réseau).</summary>
        private async Task<HttpResponse> RunButton(HttpRequest req)
        {
            RequireAuth(req);
            var body = req.BodyJson();
            string tid = body.Str("template"), wid = body.Str("widget");
            var t = _templates.Get(tid) ?? throw new HttpError(404, "template introuvable");
            var widget = (t.Get("widgets") as List<object>)?.OfType<JObj>()
                .FirstOrDefault(w => w.Str("id") == wid && w.Str("type") == "button")
                ?? throw new HttpError(404, "bouton introuvable");
            var action = widget.Obj("options")?.Obj("action") ?? throw new HttpError(400, "bouton sans action");
            try
            {
                var result = await _app.Actions.RunAsync(action).ConfigureAwait(false);
                Log.Info($"Bouton {tid}/{wid} : {action.Str("kind")} ({req.RemoteString})");
                return HttpResponse.JsonBody(result);
            }
            catch (ArgumentException ex) { throw new HttpError(400, ex.Message); }
            catch (InvalidOperationException ex) { return HttpResponse.JsonBody(new JObj { ["ok"] = false, ["error"] = ex.Message }, 409); }
        }

        /// <summary>Commandes média fixes (lecture/pause, piste, ±10 s).</summary>
        private async Task<HttpResponse> MediaCommand(HttpRequest req)
        {
            RequireAuth(req);
            var body = req.BodyJson();
            string cmd = body.Str("cmd");
            if (cmd != "play_pause" && cmd != "next" && cmd != "prev" && cmd != "seek") throw new HttpError(400, "commande inconnue");
            double delta = Math.Max(-600, Math.Min(600, body.Num("delta_s", 10)));
            if (SafeMode.On) return HttpResponse.JsonBody(new JObj { ["ok"] = true, ["dry_run"] = true });
            try
            {
                bool ok = await _app.Smtc.CommandAsync(cmd, delta).ConfigureAwait(false);
                return HttpResponse.JsonBody(new JObj { ["ok"] = ok });
            }
            catch (Exception ex) when (!(ex is HttpError))
            {
                return HttpResponse.JsonBody(new JObj { ["ok"] = false, ["error"] = ex.Message }, 409);
            }
        }

        /// <summary>Volume général (0-100), sourdine, micro.</summary>
        private static readonly System.Text.RegularExpressions.Regex AppName =
            new System.Text.RegularExpressions.Regex(@"^(#system|[\w .()+-]{1,64})\z");

        private HttpResponse AudioCommand(HttpRequest req)
        {
            RequireAuth(req);
            var body = req.BodyJson();
            if (SafeMode.On)
            {
                if (body.Str("app") is string a0 && !AppName.IsMatch(a0)) throw new HttpError(400, "application invalide");
                if (body.Str("output") is string o0 && o0.Length > 200) throw new HttpError(400, "sortie invalide");
                return HttpResponse.JsonBody(new JObj { ["ok"] = true, ["dry_run"] = true });
            }
            try
            {
                var result = new JObj { ["ok"] = true };
                if (body.Get("volume") != null)
                    Media.CoreAudio.SetMaster((float)(Math.Max(0, Math.Min(100, body.Num("volume"))) / 100.0), null, null);
                if (body.Bool("mute_toggle")) Media.CoreAudio.ToggleMasterMute();
                if (body.Bool("mic_toggle")) result["mic_muted"] = Media.CoreAudio.SetMicMute(null);
                // Mélangeur : une appli qui a une session audio (nom d'exécutable), ou la sortie par défaut
                if (body.Str("app") is string app)
                {
                    if (!AppName.IsMatch(app)) throw new HttpError(400, "application invalide");
                    float? level = body.Get("app_volume") != null ? (float?)(Math.Max(0, Math.Min(100, body.Num("app_volume"))) / 100.0) : null;
                    Media.CoreAudio.SetAppVolume(app, level, null, null, body.Bool("app_mute_toggle"));
                }
                if (body.Str("output") is string output)
                {
                    if (output.Length > 200) throw new HttpError(400, "sortie invalide");
                    Media.CoreAudio.SetDefaultOutput(output);
                }
                _app.Audio.Invalidate();
                _app.Mixer.Invalidate();
                return HttpResponse.JsonBody(result);
            }
            catch (InvalidOperationException ex)
            {
                return HttpResponse.JsonBody(new JObj { ["ok"] = false, ["error"] = ex.Message }, 409);
            }
        }

        private HttpResponse MediaThumb(HttpRequest req)
        {
            RequireAuth(req);
            var bytes = _app.Smtc.Thumb ?? throw new HttpError(404, "aucune pochette");
            var resp = HttpResponse.Bytes(bytes, _app.Smtc.ThumbType);
            resp.Headers["Cache-Control"] = "private, max-age=3600";
            return resp;
        }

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

        // ------------------------------------------------------------ lanceurs
        private HttpResponse LaunchersList(HttpRequest req)
        {
            RequireEditor(req);
            return HttpResponse.JsonBody(new JObj
            {
                ["launchers"] = _app.Launchers.List().Cast<object>().ToList(),
                ["start_menu"] = Actions.Launchers.StartMenu().Cast<object>().ToList(),
            });
        }

        private HttpResponse LaunchersAdd(HttpRequest req)
        {
            RequireEditor(req);
            var body = req.BodyJson();
            try { return HttpResponse.JsonBody(_app.Launchers.Add(body.Str("name"), body.Str("target"))); }
            catch (ArgumentException ex) { throw new HttpError(400, ex.Message); }
        }

        private static int _browsing;

        /// <summary>Boîte « Parcourir » affichée SUR LE PC (l'éditeur n'est accessible qu'en local).</summary>
        private async Task<HttpResponse> LaunchersBrowse(HttpRequest req)
        {
            RequireEditor(req);
            if (SafeMode.On) return HttpResponse.JsonBody(new JObj { ["path"] = null, ["dry_run"] = true });
            if (System.Threading.Interlocked.Exchange(ref _browsing, 1) == 1) throw new HttpError(409, "une fenêtre de sélection est déjà ouverte");
            try
            {
                var tcs = new TaskCompletionSource<string>();
                var t = new System.Threading.Thread(() =>
                {
                    try
                    {
                        using (var owner = new System.Windows.Forms.Form { TopMost = true, ShowInTaskbar = false, Width = 0, Height = 0, StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen })
                        using (var dlg = new System.Windows.Forms.OpenFileDialog
                        {
                            Title = "PulseDeck — application à lancer depuis un bouton",
                            Filter = "Programmes et raccourcis (*.exe;*.lnk;*.url)|*.exe;*.lnk;*.url",
                            DereferenceLinks = false,
                            CheckFileExists = true,
                        })
                        {
                            owner.Show();
                            owner.Activate();
                            tcs.TrySetResult(dlg.ShowDialog(owner) == System.Windows.Forms.DialogResult.OK ? dlg.FileName : null);
                        }
                    }
                    catch (Exception ex) { tcs.TrySetException(ex); }
                });
                t.SetApartmentState(System.Threading.ApartmentState.STA);
                t.IsBackground = true;
                t.Start();
                string path = await tcs.Task.ConfigureAwait(false);
                return HttpResponse.JsonBody(new JObj { ["path"] = path });
            }
            finally { System.Threading.Interlocked.Exchange(ref _browsing, 0); }
        }

        // ------------------------------------------------------------- éditeur
        private void RequireEditor(HttpRequest req)
        {
            RequireLocal(req);
            RequireAuth(req);
        }

        private HttpResponse EditorMeta(HttpRequest req)
        {
            RequireEditor(req);
            _app.Sensors.EnsureInitialized();
            return HttpResponse.JsonBody(new JObj
            {
                ["widget_types"] = TemplateStore.WidgetTypes.Cast<object>().ToList(),
                ["themes"] = TemplateStore.Themes.Cast<object>().ToList(),
                ["action_kinds"] = Actions.ActionRunner.Kinds.Cast<object>().ToList(),
                ["keys"] = Actions.Keyboard.AllowedKeys.Cast<object>().ToList(),
                ["active"] = _app.Config.GetString("dashboard.template", "gaming-paysage"),
                ["max_grid"] = (long)TemplateStore.MaxGrid,
                ["gpus"] = _app.Sensors.Gpus.Select(g => (object)new JObj { ["id"] = g.Id, ["name"] = g.Name, ["integrated"] = g.Integrated }).ToList(),
                ["templates"] = _templates.List().Cast<object>().ToList(),
                ["launchers"] = _app.Launchers.List().Select(l => (object)new JObj { ["id"] = l.Str("id"), ["name"] = l.Str("name"), ["target"] = l.Str("target") }).ToList(),
            });
        }

        // --------------------------------------------------------------- Discord
        private JObj DiscordStatus()
        {
            var d = _app.Discord;
            return new JObj
            {
                ["client_id"] = d.ClientId,
                ["has_secret"] = !string.IsNullOrEmpty(_app.Config.GetString("discord.client_secret", "")),
                ["configured"] = d.Configured,
                ["authorized"] = d.Authorized,
                ["connected"] = d.Connected,
                ["user"] = d.UserName,
                ["error"] = d.LastError,
                ["redirect_uri"] = global::PulseDeck.Discord.DiscordRpc.RedirectUri,
            };
        }

        private static readonly System.Text.RegularExpressions.Regex DiscordId = new System.Text.RegularExpressions.Regex(@"^\d{15,25}\z");
        private static readonly System.Text.RegularExpressions.Regex DiscordSecret = new System.Text.RegularExpressions.Regex(@"^[A-Za-z0-9_\-]{16,100}\z");

        private HttpResponse DiscordSave(HttpRequest req)
        {
            RequireEditor(req);
            var body = req.BodyJson();
            string id = body.Str("client_id")?.Trim(), secret = body.Str("client_secret")?.Trim();
            if (id != null)
            {
                if (id.Length > 0 && !DiscordId.IsMatch(id)) throw new HttpError(400, "client ID invalide (chiffres uniquement)");
                if (id != _app.Discord.ClientId) _app.Discord.Forget();
                _app.Config.Set("discord.client_id", id);
            }
            if (!string.IsNullOrEmpty(secret))
            {
                if (!DiscordSecret.IsMatch(secret)) throw new HttpError(400, "secret client invalide");
                _app.Config.Set("discord.client_secret", secret);
            }
            return HttpResponse.JsonBody(DiscordStatus());
        }

        private async Task<HttpResponse> DiscordConnect(HttpRequest req)
        {
            RequireEditor(req);
            if (SafeMode.On) throw new HttpError(409, "mode test : autorisation Discord désactivée");
            try
            {
                await _app.Discord.AuthorizeInteractiveAsync().ConfigureAwait(false);
                Log.Info("Discord autorisé pour " + _app.Discord.UserName);
                return HttpResponse.JsonBody(DiscordStatus());
            }
            catch (Exception ex) when (!(ex is HttpError))
            {
                var s = DiscordStatus();
                s["error"] = ex.GetBaseException().Message;
                return HttpResponse.JsonBody(s, 409);
            }
        }

        /// <summary>Depuis le widget Discord du téléphone : couper le micro / le casque.</summary>
        // ------------------------------------------------------- disques surveillés
        /// <summary>Lecteurs fixes du PC et sélection. Lister les lecteurs les interroge une fois (action de l'utilisateur).</summary>
        private JObj DrivesStatus()
        {
            var chosen = Sensors.NetDiskProvider.SelectedDrives(_app.Config);
            var list = new List<object>();
            foreach (var d in System.IO.DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != System.IO.DriveType.Fixed || !d.IsReady || d.TotalSize < 1L << 30) continue;
                    string letter = d.Name.Substring(0, 1).ToUpperInvariant();
                    list.Add(new JObj
                    {
                        ["letter"] = letter,
                        ["label"] = string.IsNullOrWhiteSpace(d.VolumeLabel) ? null : d.VolumeLabel,
                        ["total_gb"] = Math.Round(d.TotalSize / 1073741824.0),
                        ["selected"] = chosen == null || chosen.Contains(letter),
                    });
                }
                catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) { }
            }
            return new JObj { ["all"] = chosen == null, ["drives"] = list };
        }

        private HttpResponse DrivesSave(HttpRequest req)
        {
            RequireEditor(req);
            var body = req.BodyJson();
            if (body.Bool("all")) _app.Config.Set("sensors.drives", null); // pas de liste = tous les disques
            else if (body.Get("drives") is List<object> drives)
            {
                var letters = new List<object>();
                foreach (var x in drives)
                {
                    if (!(x is string s) || s.Length != 1 || !char.IsLetter(s[0])) throw new HttpError(400, "lecteur invalide");
                    string up = s.ToUpperInvariant();
                    if (!letters.Contains(up)) letters.Add(up);
                }
                _app.Config.Set("sensors.drives", letters);
            }
            else throw new HttpError(400, "« drives » ou « all » attendu");
            foreach (var p in _app.Sensors.Providers.OfType<Sensors.NetDiskProvider>()) p.InvalidateDrives();
            return HttpResponse.JsonBody(DrivesStatus());
        }

        // ------------------------------------------------------- profil automatique
        private JObj AutoProfileStatus(bool withProcesses)
        {
            var st = new JObj
            {
                ["enabled"] = _app.Config.GetBool("autoprofile.enabled", false),
                ["fallback"] = _app.Config.GetString("autoprofile.fallback", ""),
                ["rules"] = Collectors.AutoProfileCollector.Rules(_app.Config).Cast<object>().ToList(),
            };
            if (withProcesses) st["processes"] = Collectors.AutoProfileCollector.WindowedProcesses().Cast<object>().ToList();
            return st;
        }

        private static readonly System.Text.RegularExpressions.Regex ExeName =
            new System.Text.RegularExpressions.Regex(@"^[\w .()+-]{1,60}\.exe\z", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        private HttpResponse AutoProfileSave(HttpRequest req)
        {
            RequireEditor(req);
            var body = req.BodyJson();
            if (body.Get("enabled") is bool en) _app.Config.Set("autoprofile.enabled", en);
            if (body.Get("fallback") is string fb)
            {
                if (fb.Length > 0 && !TemplateStore.IsValidId(fb)) throw new HttpError(400, "profil de base invalide");
                _app.Config.Set("autoprofile.fallback", fb);
            }
            if (body.Get("rules") is List<object> rules)
            {
                var clean = new List<object>();
                foreach (var r in rules.OfType<JObj>().Take(50))
                {
                    string proc = r.Str("process")?.Trim(), tpl = r.Str("template");
                    if (proc != null && !proc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) proc += ".exe";
                    if (proc == null || !ExeName.IsMatch(proc)) throw new HttpError(400, $"programme invalide : {proc}");
                    if (!TemplateStore.IsValidId(tpl)) throw new HttpError(400, $"profil invalide pour {proc}");
                    var rule = new JObj { ["process"] = proc, ["template"] = tpl };
                    string label = TemplateStore.CleanText(r.Str("label"), 40);
                    if (label != null) rule["label"] = label;
                    clean.Add(rule);
                }
                _app.Config.Set("autoprofile.rules", clean);
            }
            return HttpResponse.JsonBody(AutoProfileStatus(false));
        }

        // ------------------------------------------------------------------- OBS
        private static readonly string[] ObsCommands = { "scene", "stream_toggle", "record_toggle", "record_pause", "replay_toggle", "replay_save", "mute_toggle" };

        /// <summary>Commandes du widget OBS (téléphone authentifié) : liste fermée.</summary>
        private async Task<HttpResponse> ObsCommand(HttpRequest req)
        {
            RequireAuth(req);
            var body = req.BodyJson();
            string cmd = body.Str("cmd");
            if (!ObsCommands.Contains(cmd)) throw new HttpError(400, "commande OBS inconnue");
            var action = new JObj { ["kind"] = "obs." + cmd };
            if (body.Str("scene") is string sc) action["scene"] = sc;
            if (body.Str("input") is string inp) action["input"] = inp;
            try { return HttpResponse.JsonBody(await _app.Actions.RunAsync(action).ConfigureAwait(false)); }
            catch (ArgumentException ex) { throw new HttpError(400, ex.Message); }
            catch (InvalidOperationException ex) { return HttpResponse.JsonBody(new JObj { ["ok"] = false, ["error"] = ex.Message }, 409); }
        }

        /// <summary>Éditeur : état, scènes et sources audio (tente une connexion si OBS est activé).</summary>
        private async Task<HttpResponse> ObsStatus(HttpRequest req)
        {
            RequireEditor(req);
            var st = _app.Obs.ToJson();
            st["port"] = (long)_app.Obs.Port;
            st["has_password"] = !string.IsNullOrEmpty(_app.Config.GetString("obs.password", ""));
            if (_app.Obs.Enabled)
            {
                try
                {
                    await _app.Obs.EnsureConnectedAsync().ConfigureAwait(false);
                    var fresh = _app.Obs.ToJson();
                    foreach (var kv in fresh) st[kv.Key] = kv.Value;
                    st["inputs"] = (await _app.Obs.AudioInputsAsync().ConfigureAwait(false)).Cast<object>().ToList();
                }
                catch (InvalidOperationException ex) { st["error"] = ex.Message; st["connected"] = false; }
            }
            return HttpResponse.JsonBody(st);
        }

        private async Task<HttpResponse> ObsSave(HttpRequest req)
        {
            RequireEditor(req);
            var body = req.BodyJson();
            if (body.Get("port") != null)
            {
                double port = body.Num("port");
                if (port < 1 || port > 65535) throw new HttpError(400, "port invalide");
                _app.Config.Set("obs.port", (long)port);
            }
            if (body.Str("password") is string pw)
            {
                if (pw.Length > 200 || pw.Any(char.IsControl)) throw new HttpError(400, "mot de passe invalide");
                if (pw.Length > 0) _app.Config.Set("obs.password", pw);
            }
            if (body.Bool("forget_password")) _app.Config.Set("obs.password", "");
            if (body.Get("enabled") is bool en) _app.Config.Set("obs.enabled", en);
            _app.Obs.Disconnect(); // nouvelle configuration : reconnexion
            return await ObsStatus(req).ConfigureAwait(false);
        }

        private async Task<HttpResponse> DiscordCommand(HttpRequest req)
        {
            RequireAuth(req);
            string action = req.BodyJson().Str("action");
            if (action != "toggle_mute" && action != "toggle_deafen") throw new HttpError(400, "action inconnue");
            try
            {
                var res = await _app.Actions.RunAsync(new JObj { ["kind"] = "discord." + action }).ConfigureAwait(false);
                return HttpResponse.JsonBody(res);
            }
            catch (Exception ex) when (!(ex is HttpError))
            {
                return HttpResponse.JsonBody(new JObj { ["ok"] = false, ["error"] = ex.GetBaseException().Message }, 409);
            }
        }

        /// <summary>Appairage (PC uniquement) : adresses LAN, PIN ; le QR contient le token.</summary>
        private HttpResponse EditorPairing(HttpRequest req)
        {
            RequireEditor(req);
            var resp = HttpResponse.JsonBody(new JObj
            {
                ["pin"] = _app.Config.Pin,
                ["port"] = (long)_app.Port,
                ["links"] = Pairing.PairingLinks.Build(_app).Select(l => (object)new JObj
                {
                    ["ip"] = l.Ip,
                    ["url"] = l.PublicUrl,
                    ["category"] = l.Category,
                    ["warning"] = l.IsPublic ? Pairing.PairingLinks.PublicWarning : null,
                    ["qr"] = "/api/editor/qr.svg?ip=" + Uri.EscapeDataString(l.Ip),
                }).ToList(),
            });
            resp.Headers["Cache-Control"] = "no-store";
            return resp;
        }

        private HttpResponse EditorQr(HttpRequest req)
        {
            RequireEditor(req);
            var links = Pairing.PairingLinks.Build(_app);
            var link = links.FirstOrDefault(l => l.Ip == req.QueryValue("ip")) ?? links.FirstOrDefault()
                       ?? throw new HttpError(404, "aucun réseau local détecté");
            var resp = HttpResponse.Bytes(System.Text.Encoding.UTF8.GetBytes(Pairing.QrCode.EncodeText(link.Url).ToSvg()), "image/svg+xml");
            resp.Headers["Cache-Control"] = "no-store";
            return resp;
        }

        private HttpResponse EditorSave(HttpRequest req)
        {
            RequireEditor(req);
            string id = req.Path.Substring("/api/editor/templates/".Length);
            JObj saved;
            try { saved = _templates.Save(id, req.BodyJson()); }
            catch (FormatException ex) { throw new HttpError(400, ex.Message); }
            Log.Info($"Template enregistré : {id}");
            _app.Sensors.InvalidateHwWanted();
            _ = _app.Hub.PublishAsync("templates", new JObj { ["changed"] = id, ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
            return HttpResponse.JsonBody(saved);
        }

        private HttpResponse EditorDelete(HttpRequest req)
        {
            RequireEditor(req);
            string id = req.Path.Substring("/api/editor/templates/".Length);
            if (!_templates.Delete(id)) throw new HttpError(404, _templates.IsBuiltin(id) ? "profil livré non modifié : rien à supprimer" : "profil introuvable");
            Log.Info($"Template supprimé : {id}");
            _ = _app.Hub.PublishAsync("templates", new JObj { ["changed"] = id, ["deleted"] = !_templates.IsBuiltin(id), ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
            return HttpResponse.JsonBody(new JObj { ["ok"] = true, ["reverted"] = _templates.IsBuiltin(id) });
        }

        private HttpResponse EditorSetActive(HttpRequest req)
        {
            RequireEditor(req);
            string id = req.BodyJson().Str("template");
            if (_templates.Get(id) == null) throw new HttpError(404, "profil introuvable");
            _app.Config.Set("dashboard.template", id);
            return HttpResponse.JsonBody(new JObj { ["ok"] = true, ["active"] = id });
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
