/* PulseDeck — contrôleur du dashboard : authentification, template, thèmes, widgets, WebSocket. */
(function () {
  "use strict";
  const { PulseClient, checkSession, loginWithPin, api } = window.PulseDeck;
  const { h, icon } = window.Dom;
  const $ = (id) => document.getElementById(id);

  const THEMES = ["dark", "light", "oled", "neon", "cyberpunk"];
  const THEME_NAMES = { dark: "Sombre", light: "Clair", oled: "OLED", neon: "Néon", cyberpunk: "Cyberpunk" };
  const STATE_LABELS = { idle: "En veille", connecting: "Connexion…", open: "Connecté", closed: "Déconnecté" };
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
    switchTemplate(id) {
      if (!id) return;
      store.set("template", id);
      location.href = "/dashboard?template=" + encodeURIComponent(id);
    },
  };

  // ------------------------------------------------------------- rendu grille
  function render(template) {
    widgetCtx.templateId = template.id;
    widgets.forEach((w) => w.destroy && w.destroy());
    widgets = [];
    const grid = $("grid");
    grid.replaceChildren();
    const g = template.grid || {};
    grid.style.setProperty("--cols", Math.max(1, Math.min(24, g.columns || 12)));
    grid.style.setProperty("--rows", Math.max(1, Math.min(24, g.rows || 6)));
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
      // portrait : largeur 2 ou 4 colonnes, hauteur réduite
      inst.el.style.setProperty("--pw", ww >= 3 ? 4 : 2);
      inst.el.style.setProperty("--ph", Math.max(1, Math.round(hh * 2 / 3)));
      grid.appendChild(inst.el);
      widgets.push(inst);
    }
    applyTheme(document.documentElement.dataset.theme);
  }

  function num(v, d) { return Number.isFinite(v) ? Math.max(0, Math.round(v)) : d; }

  function topicsNeeded() {
    const set = new Set();
    widgets.forEach((w) => (w.topics || []).forEach((t) => set.add(t)));
    return [...set];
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

  // ---------------------------------------------------------------- barre
  function buildTopbar(data) {
    const bar = $("topbar");
    const dot = h("span.status-dot");
    const state = h("span", { text: "…" });
    const select = h("select", { "aria-label": "Profil de dashboard", style: { padding: "2px 6px", fontSize: "12px", borderRadius: "6px" } });
    for (const t of data.templates || []) select.appendChild(h("option", { value: t.id, text: t.name, selected: t.id === data.template.id }));
    select.addEventListener("change", () => { store.set("template", select.value); location.reload(); });

    const btn = (ico, label, fn) => h("button.icon-btn", { type: "button", title: label, "aria-label": label, onclick: fn }, icon(ICONS[ico]));
    const wakeBtn = btn("wake", "Empêcher la mise en veille de l'écran", toggleWake);
    const fsBtn = btn("full", "Plein écran", toggleFullscreen);
    if (!document.fullscreenEnabled && !document.webkitFullscreenEnabled) fsBtn.hidden = true;

    bar.replaceChildren(dot, h("span.title", { text: "PulseDeck" }), state, h("span.spacer"), select,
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
    if (store.get("wake") === "1") {
      // Les navigateurs exigent un geste : réactivation au premier toucher.
      const arm = () => { wake.enable(); document.removeEventListener("pointerdown", arm); };
      document.addEventListener("pointerdown", arm);
    }
    document.addEventListener("dblclick", () => document.body.classList.remove("chrome-hidden"));
  }

  async function toggleWake() {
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
      if (want === "landscape" && screen.orientation && screen.orientation.lock) screen.orientation.lock("landscape").catch(() => {});
    } catch (_) { toast("Plein écran indisponible"); }
  }

  // --------------------------------------------------------------- démarrage
  async function startDashboard() {
    $("login").hidden = true;
    document.body.classList.add("dash");
    const wanted = new URLSearchParams(location.search).get("template") || store.get("template");
    let data;
    try {
      data = await api("/api/dashboard" + (wanted ? `?template=${encodeURIComponent(wanted)}` : ""));
    } catch (e) {
      showLogin();
      return;
    }
    window.__template = data.template;
    await window.Icons.load();
    applyTheme(store.get("theme") || data.theme);
    client = new PulseClient();
    buildTopbar(data);
    render(data.template);
    $("app").hidden = false;

    // Routage des données vers les widgets abonnés
    const topics = topicsNeeded();
    for (const t of topics) {
      client.on(t, (d, topic) => {
        for (const w of widgets) {
          if (!w.topics.includes(topic)) continue;
          try { w.onData(topic, d); } catch (e) { console.error(e); }
        }
      });
    }
    // Profil modifié depuis l'éditeur du PC : rechargement automatique
    client.on("templates", (d) => {
      if (d && d.changed === data.template.id) {
        toast("Profil mis à jour depuis le PC");
        setTimeout(() => location.reload(), 600);
      }
    });
    client.subscribe(topics.concat("templates"));
    client.connect();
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
    .then((s) => (s.authenticated ? startDashboard() : showLogin()))
    .catch(showLogin);
})();
