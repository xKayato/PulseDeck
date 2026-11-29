/* PulseDeck — contrôleur du dashboard : authentification, profils, thèmes, widgets, WebSocket.
 * Le changement de profil se fait SANS recharger la page : plein écran et orientation sont conservés. */
(function () {
  "use strict";
  const { PulseClient, checkSession, loginWithPin, api } = window.PulseDeck;
  const { h, icon } = window.Dom;
  const $ = (id) => document.getElementById(id);

  const THEMES = ["dark", "light", "oled", "neon", "cyberpunk"];
  const THEME_NAMES = { dark: "Sombre", light: "Clair", oled: "OLED", neon: "Néon", cyberpunk: "Cyberpunk" };
  const STATE_LABELS = { idle: "En veille", connecting: "Connexion…", open: "Connecté", closed: "Déconnecté" };
  const ROUTED_TOPICS = ["sensors", "history", "clock", "htop", "selfmon", "media", "audio", "fps", "discord", "mixer", "obs"];
  const MAX_GRID = 48; // grilles jusqu'à 48 × 48 cases (grands écrans)
  const store = {
    get(k) { try { return localStorage.getItem("pulsedeck." + k); } catch (_) { return null; } },
    set(k, v) { try { localStorage.setItem("pulsedeck." + k, v); } catch (_) {} },
  };

  // Tracés d'icônes (dessinés pour PulseDeck)
  const ICONS = {
    theme: ["M12 3a9 9 0 1 0 0 18c1 0 1.5-.7 1.5-1.5 0-.4-.2-.8-.4-1.1-.3-.3-.4-.7-.4-1.1 0-.8.7-1.5 1.5-1.5H16a5 5 0 0 0 5-5c0-4.4-4-7.8-9-7.8Z",
            "M7.5 10.5h.01", "M10.5 7h.01", "M15 7.5h.01"],
    wake: ["M12 4V2", "M12 22v-2", "M4.9 4.9 6.3 6.3", "M17.7 17.7l1.4 1.4", "M2 12h2", "M20 12h2", "M12 8a4 4 0 1 0 0 8 4 4 0 0 0 0-8Z"],
    full: ["M8 3H5a2 2 0 0 0-2 2v3", "M21 8V5a2 2 0 0 0-2-2h-3", "M3 16v3a2 2 0 0 0 2 2h3", "M16 21h3a2 2 0 0 0 2-2v-3"],
    hide: ["M18 15l-6-6-6 6"],
    info: ["M12 22a10 10 0 1 0 0-20 10 10 0 0 0 0 20Z", "M12 16v-4", "M12 8h.01"],
  };

  let client = null;
  let widgets = [];
  let wake = null;
  let templates = [];
  let current = null;
  let profileSelect = null;
  let switching = false;
  const lastData = {};

  // ---------------------------------------------------------------- toasts
  let toastTimer = null;
  function toast(msg) {
    const t = $("toast");
    t.textContent = msg;
    t.classList.add("show");
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => t.classList.remove("show"), 2600);
  }

  // ------------------------------------------------------------------ thème
  function themeColors() {
    const cs = getComputedStyle(document.documentElement);
    const v = (n) => cs.getPropertyValue(n).trim();
    return { c1: v("--c1"), c2: v("--c2"), c3: v("--c3"), c4: v("--c4"), grid: v("--border") };
  }

  function applyTheme(name) {
    if (!THEMES.includes(name)) name = "dark";
    document.documentElement.dataset.theme = name;
    const meta = document.querySelector('meta[name="theme-color"]');
    if (meta) meta.setAttribute("content", getComputedStyle(document.documentElement).getPropertyValue("--bg").trim());
    const colors = themeColors();
    widgets.forEach((w) => w.onTheme && w.onTheme(colors));
  }

  function cycleTheme() {
    const cur = document.documentElement.dataset.theme;
    const next = THEMES[(THEMES.indexOf(cur) + 1) % THEMES.length];
    store.set("theme", next);
    applyTheme(next);
    toast(`Thème ${THEME_NAMES[next]}`);
  }

  // Services offerts aux widgets
  const widgetCtx = {
    toggleModule: (...a) => toggleModule(...a),
    toast: (m) => toast(m),
    templateId: null,
    setTheme(name) {
      if (name === "next") { cycleTheme(); return; }
      if (!THEMES.includes(name)) return;
      store.set("theme", name);
      applyTheme(name);
      toast(`Thème ${THEME_NAMES[name]}`);
    },
    switchTemplate(id) { if (id) switchTo(id); },
  };

  // ------------------------------------------------------------- rendu grille
  function render(template, direction) {
    widgetCtx.templateId = template.id;
    widgets.forEach((w) => w.destroy && w.destroy());
    widgets = [];
    const grid = $("grid");
    grid.replaceChildren();
    const g = template.grid || {};
    grid.style.setProperty("--cols", Math.max(1, Math.min(MAX_GRID, g.columns || 12)));
    grid.style.setProperty("--rows", Math.max(1, Math.min(MAX_GRID, g.rows || 6)));
    grid.classList.toggle("dense", (g.columns || 12) > 16 || (g.rows || 6) > 9);
    // Profil dessiné pour le portrait : affiché tel quel (sinon, en portrait, les widgets sont réempilés)
    grid.classList.toggle("as-designed", template.orientation === "portrait");
    const colors = themeColors();
    for (const w of template.widgets || []) {
      const factory = window.Widgets[w.type] || window.Widgets.unknown;
      let inst;
      try { inst = factory(w, widgetCtx); }
      catch (e) { console.error("widget", w, e); inst = window.Widgets.unknown(w); }
      const x = num(w.x, 0), y = num(w.y, 0), ww = num(w.w, 2), hh = num(w.h, 2);
      inst.el.style.setProperty("--x", x);
      inst.el.style.setProperty("--y", y);
      inst.el.style.setProperty("--w", ww);
      inst.el.style.setProperty("--h", hh);
      // portrait : largeur 2 ou 4 colonnes (proportionnelle à la grille), hauteur réduite
      const cols = g.columns || 12;
      inst.el.style.setProperty("--pw", ww / cols >= 0.25 ? 4 : 2);
      inst.el.style.setProperty("--ph", Math.max(1, Math.round(hh * 4 / (g.rows || 6))));
      window.WidgetStyle.apply(inst.el, w.options || {});
      grid.appendChild(inst.el);
      widgets.push(inst);
      if (inst.onTheme) safe(() => inst.onTheme(colors));
      // dernières données connues : affichage immédiat, sans attendre le prochain envoi
      for (const t of inst.topics || []) if (lastData[t] && t !== "history") safe(() => inst.onData(t, lastData[t]));
    }
    applyTheme(document.documentElement.dataset.theme);
    if (direction) {
      grid.classList.remove("slide-left", "slide-right");
      void grid.offsetWidth; // relance l'animation
      grid.classList.add(direction > 0 ? "slide-left" : "slide-right");
    }
  }

  function safe(fn) { try { fn(); } catch (e) { console.error(e); } }
  function num(v, d) { return Number.isFinite(v) ? Math.max(0, Math.round(v)) : d; }

  function topicsNeeded() {
    // « autoprofile » : suggestion de profil selon le jeu (rien n'est envoyé si la fonction est coupée sur le PC)
    const set = new Set(["templates"]);
    if (store.get("autoprofile") !== "never") set.add("autoprofile");
    widgets.forEach((w) => (w.topics || []).forEach((t) => set.add(t)));
    return set;
  }

  /** Abonnements = union des topics des widgets affichés (les autres collecteurs dorment). */
  function syncSubscriptions() {
    const wanted = topicsNeeded();
    const removed = [...client.topics].filter((t) => !wanted.has(t) || t === "history");
    if (removed.length) client.unsubscribe(removed);
    const added = [...wanted].filter((t) => !client.topics.has(t));
    if (added.length) client.subscribe(added); // « history » renvoie l'historique complet aux nouvelles courbes
  }

  async function toggleModule(name, enabled, input) {
    try {
      await api(`/api/modules/${encodeURIComponent(name)}`, { method: "POST", body: { enabled } });
      toast(`${name} ${enabled ? "activé" : "désactivé"}`);
    } catch (e) {
      input.checked = !enabled;
      toast("Action refusée");
    }
  }

  // --------------------------------------------------------------- profils
  async function fetchTemplate(id) {
    return api("/api/dashboard" + (id ? `?template=${encodeURIComponent(id)}` : ""));
  }

  /** Change de profil en place (aucun rechargement : plein écran et paysage conservés). */
  async function switchTo(id, direction = 0, force = false) {
    if (switching || (!force && current && id === current.id)) return;
    switching = true;
    try {
      const data = await fetchTemplate(id);
      templates = data.templates || templates;
      current = data.template;
      window.__template = current;
      store.set("template", current.id);
      try { history.replaceState(null, "", "/dashboard?template=" + encodeURIComponent(current.id)); } catch (_) {}
      render(current, direction);
      syncSubscriptions();
      fillProfileSelect();
      if (direction) toast(current.name || current.id);
    } catch (e) {
      toast("Profil indisponible");
    } finally {
      switching = false;
    }
  }

  function step(delta) {
    if (templates.length < 2 || !current) return;
    const i = Math.max(0, templates.findIndex((t) => t.id === current.id));
    const next = templates[(i + delta + templates.length) % templates.length];
    switchTo(next.id, delta);
  }

  /** Glisser horizontalement pour changer de profil (ignore curseurs, listes défilantes, boutons). */
  function bindSwipe() {
    const grid = $("grid");
    let sx = 0, sy = 0, st = 0, tracking = false;
    grid.addEventListener("touchstart", (e) => {
      if (e.touches.length !== 1) { tracking = false; return; }
      const t = e.target;
      tracking = !(t.closest && t.closest("input, select, .scroll, .media-bar"));
      sx = e.touches[0].clientX; sy = e.touches[0].clientY; st = Date.now();
    }, { passive: true });
    grid.addEventListener("touchend", (e) => {
      if (!tracking) return;
      tracking = false;
      const t = e.changedTouches[0];
      const dx = t.clientX - sx, dy = t.clientY - sy;
      if (Date.now() - st > 700 || Math.abs(dx) < 70 || Math.abs(dx) < 2 * Math.abs(dy)) return;
      step(dx < 0 ? 1 : -1); // glisser vers la gauche = profil suivant
    }, { passive: true });
    // Clavier (écran PC) : flèches gauche/droite
    document.addEventListener("keydown", (e) => {
      if (/^(INPUT|SELECT|TEXTAREA)$/.test(document.activeElement.tagName)) return;
      if (e.key === "ArrowRight") step(1);
      if (e.key === "ArrowLeft") step(-1);
    });
  }

  function fillProfileSelect() {
    if (!profileSelect) return;
    profileSelect.replaceChildren(...templates.map((t) => h("option", { value: t.id, text: t.name, selected: current && t.id === current.id })));
  }

  // ---------------------------------------------------------------- barre
  function buildTopbar() {
    const bar = $("topbar");
    const dot = h("span.status-dot");
    const state = h("span", { text: "…" });
    profileSelect = h("select", { "aria-label": "Profil de dashboard", style: { padding: "2px 6px", fontSize: "12px", borderRadius: "6px" } });
    fillProfileSelect();
    profileSelect.addEventListener("change", () => switchTo(profileSelect.value));

    const btn = (ico, label, fn) => h("button.icon-btn", { type: "button", title: label, "aria-label": label, onclick: fn }, icon(ICONS[ico]));
    const wakeBtn = btn("wake", "Empêcher la mise en veille de l'écran", toggleWake);
    const fsBtn = btn("full", "Plein écran", toggleFullscreen);
    if (!document.fullscreenEnabled && !document.webkitFullscreenEnabled) fsBtn.hidden = true;

    bar.replaceChildren(dot, h("span.title", { text: "PulseDeck" }), state, h("span.spacer"), profileSelect,
      btn("theme", "Changer de thème", cycleTheme), wakeBtn, fsBtn,
      btn("hide", "Masquer la barre (toucher deux fois l'écran pour la revoir)", () => document.body.classList.add("chrome-hidden")),
      btn("info", "À propos et crédits", () => { $("about").hidden = false; }));

    let failures = 0;
    client.onState((st) => {
      // Token révoqué (nouveau PIN sur le PC) : retour à l'écran d'appairage
      if (st === "closed" && ++failures >= 3) {
        failures = 0;
        checkSession().then((s) => { if (!s.authenticated) { try { localStorage.removeItem("pulsedeck.token"); } catch (_) {} location.reload(); } }).catch(() => {});
      }
      if (st === "open") failures = 0;
      dot.className = "status-dot " + st;
      state.textContent = STATE_LABELS[st] || st;
      $("offline").hidden = st === "open" || st === "idle";
    });

    wake = new window.WakeKeeper((mode) => {
      wakeBtn.classList.toggle("on", mode !== "off");
      wakeBtn.title = mode === "native" ? "Anti-veille actif" : mode === "video" ? "Anti-veille actif (mode compatibilité)" : "Empêcher la mise en veille de l'écran";
    });
    const params = new URLSearchParams(location.search);
    if (params.get("wake") === "1") {
      store.set("wake", "1");
      params.delete("wake");
      history.replaceState(null, "", location.pathname + (params.toString() ? "?" + params : "") + location.hash);
      toast("Touchez l'écran pour activer l'anti-veille");
    }
    if (store.get("wake") === "1") {
      // Les navigateurs exigent un geste : réactivation au premier toucher.
      const arm = () => { wake.enable(); document.removeEventListener("pointerdown", arm); };
      document.addEventListener("pointerdown", arm);
    }
    document.addEventListener("dblclick", () => document.body.classList.remove("chrome-hidden"));
  }

  let httpsAvailable = false;

  /** En HTTP, l'anti-veille natif est interdit par les navigateurs : on propose la même page en HTTPS
   *  (même port, certificat local généré par le PC). Le stockage local étant propre à chaque adresse,
   *  le souhait d'anti-veille est transmis dans l'URL. */
  function offerHttps() {
    if (window.isSecureContext || !httpsAvailable) return false;
    const ok = window.confirm(
      "Pour que l'écran reste allumé de façon fiable, le navigateur exige une connexion sécurisée (HTTPS).\n\n" +
      "PulseDeck va rouvrir cette page en HTTPS. La première fois, le navigateur affiche un avertissement " +
      "(certificat créé par votre PC, pas par une autorité) : touchez « Avancé » puis « Accepter le risque et poursuivre ».\n\n" +
      "Continuer ?");
    if (!ok) return false;
    const url = new URL(location.href);
    url.protocol = "https:";
    url.searchParams.set("wake", "1");
    location.href = url.toString();
    return true;
  }

  async function toggleWake() {
    if (wake.mode === "off" && offerHttps()) return;
    if (wake.mode !== "off") {
      await wake.disable();
      store.set("wake", "0");
      toast("Anti-veille désactivé");
      return;
    }
    const mode = await wake.enable();
    store.set("wake", mode === "off" ? "0" : "1");
    toast(mode === "native" ? "L'écran restera allumé" : mode === "video" ? "L'écran restera allumé (mode compatibilité)" : "Anti-veille non supporté par ce navigateur");
  }

  async function toggleFullscreen() {
    const doc = document;
    if (doc.fullscreenElement || doc.webkitFullscreenElement) {
      (doc.exitFullscreen || doc.webkitExitFullscreen).call(doc);
      return;
    }
    const el = doc.documentElement;
    try {
      await (el.requestFullscreen ? el.requestFullscreen({ navigationUI: "hide" }) : el.webkitRequestFullscreen());
      const want = window.__template && window.__template.orientation;
      if ((want === "landscape" || want === "portrait") && screen.orientation && screen.orientation.lock) screen.orientation.lock(want).catch(() => {});
    } catch (_) { toast("Plein écran indisponible"); }
  }

  // --------------------------------------------------------------- démarrage
  async function startDashboard() {
    $("login").hidden = true;
    document.body.classList.add("dash");
    const wanted = new URLSearchParams(location.search).get("template") || store.get("template");
    let data;
    try { data = await fetchTemplate(wanted); }
    catch (e) { showLogin(); return; }
    templates = data.templates || [];
    current = data.template;
    window.__template = current;
    await window.Icons.load();
    applyTheme(store.get("theme") || data.theme);
    client = new PulseClient();
    buildTopbar();
    render(current);
    $("app").hidden = false;

    // Routage des données vers les widgets affichés
    for (const t of ROUTED_TOPICS) {
      client.on(t, (d, topic) => {
        if (topic !== "history") lastData[topic] = d;
        for (const w of widgets) {
          if (!(w.topics || []).includes(topic)) continue;
          safe(() => w.onData(topic, d));
        }
      });
    }
    // Profil automatique : PROPOSÉ par le PC, accepté ou non par cet écran
    let apPending = null;
    const apHide = () => { $("autoprofile").hidden = true; apPending = null; };
    const apName = (id) => ((templates || []).find((t) => t.id === id) || {}).name || id;
    client.on("autoprofile", (d) => {
      if (!d || !d.enabled || !d.template || (current && d.template === current.id)) { apHide(); return; }
      const pref = store.get("autoprofile") || "ask";
      if (pref === "never") return;
      if (pref === "always") {
        switchTo(d.template).then(() => toast(d.game ? `${d.game} : profil « ${apName(d.template)} »` : `Profil « ${apName(d.template)} »`));
        return;
      }
      apPending = d.template;
      $("ap-text").textContent = (d.game
        ? `${d.game} est lancé. Passer au profil « ${apName(d.template)} » ?`
        : `Jeu fermé. Revenir au profil « ${apName(d.template)} » ?`);
      $("autoprofile").hidden = false;
    });
    $("ap-yes").onclick = () => { if (apPending) switchTo(apPending); apHide(); };
    $("ap-always").onclick = () => { store.set("autoprofile", "always"); $("ap-pref").value = "always"; if (apPending) switchTo(apPending); apHide(); };
    $("ap-no").onclick = apHide;
    $("ap-never").onclick = () => { store.set("autoprofile", "never"); $("ap-pref").value = "never"; apHide(); syncSubscriptions(); toast("Profil automatique désactivé sur cet écran"); };
    $("ap-pref").value = store.get("autoprofile") || "ask";
    $("ap-pref").onchange = () => { store.set("autoprofile", $("ap-pref").value); syncSubscriptions(); };

    // Profil modifié depuis l'éditeur du PC : rafraîchi en place
    client.on("templates", (d) => {
      if (d && current && d.changed === current.id) {
        toast("Profil mis à jour depuis le PC");
        switchTo(current.id, 0, true);
      } else if (d) {
        fetchTemplate(current.id).then((x) => { templates = x.templates || templates; fillProfileSelect(); }).catch(() => {});
      }
    });
    syncSubscriptions();
    client.connect();
    bindSwipe();
  }

  function showLogin() {
    $("app").hidden = true;
    $("login").hidden = false;
    document.body.classList.remove("dash");
    applyTheme(store.get("theme") || "dark");
    $("pin").focus();
  }

  $("login-form").addEventListener("submit", async (ev) => {
    ev.preventDefault();
    $("login-error").textContent = "";
    const res = await loginWithPin($("pin").value.trim());
    if (res.ok) startDashboard();
    else if (res.status === 429) $("login-error").textContent = `Trop d'essais. Réessayez dans ${res.retry_after} s.`;
    else $("login-error").textContent = res.error || "PIN incorrect";
  });
  $("about-close").addEventListener("click", () => { $("about").hidden = true; });

  checkSession()
    .then((s) => { httpsAvailable = !!s.https; return s.authenticated ? startDashboard() : showLogin(); })
    .catch(showLogin);
})();
