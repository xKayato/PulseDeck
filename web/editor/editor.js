/* PulseDeck — éditeur HUD (127.0.0.1 uniquement) : grille drag & drop, propriétés, profils JSON.
 * N'existe que pendant que l'onglet est ouvert : fermé, il ne coûte rien au PC. */
(function () {
  "use strict";
  const { PulseClient, api } = window.PulseDeck;
  const { h } = window.Dom;
  const Icons = window.Icons;
  const Props = window.EditorProps;
  const M = window.Metrics;
  const $ = (id) => document.getElementById(id);

  const THEME_LABELS = { dark: "Sombre", light: "Clair", oled: "OLED", neon: "Néon", cyberpunk: "Cyberpunk" };
  const state = { meta: null, templates: [], id: null, tpl: null, selected: null, dirty: false, instances: [] };
  let client = null;
  const lastData = {};

  // ------------------------------------------------------------------ outils
  let toastTimer = null;
  function toast(msg) {
    const t = $("toast");
    t.textContent = msg;
    t.classList.add("show");
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => t.classList.remove("show"), 3200);
  }
  function setDirty(v) {
    state.dirty = v;
    $("dirty").hidden = !v;
    document.title = (v ? "● " : "") + "PulseDeck — Éditeur HUD";
  }
  const clone = (o) => JSON.parse(JSON.stringify(o));
  const grid = () => state.tpl.grid || (state.tpl.grid = { columns: 12, rows: 6 });

  function uniqueWidgetId(type) {
    const used = new Set(state.tpl.widgets.map((w) => w.id));
    let n = 1;
    while (used.has(`${type}-${n}`)) n++;
    return `${type}-${n}`;
  }
  function uniqueTemplateId(base) {
    const used = new Set(state.templates.map((t) => t.id));
    base = (base || "profil").toLowerCase().normalize("NFD").replace(/[̀-ͯ]/g, "").replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "").slice(0, 48) || "profil";
    if (!used.has(base)) return base;
    let n = 2;
    while (used.has(`${base}-${n}`)) n++;
    return `${base}-${n}`;
  }

  // --------------------------------------------------------------- géométrie
  const overlaps = (a, b) => a.x < b.x + b.w && b.x < a.x + a.w && a.y < b.y + b.h && b.y < a.y + a.h;
  function fits(rect, ignoreId) {
    const g = grid();
    if (rect.x < 0 || rect.y < 0 || rect.w < 1 || rect.h < 1 || rect.x + rect.w > g.columns || rect.y + rect.h > g.rows) return false;
    return !state.tpl.widgets.some((w) => w.id !== ignoreId && overlaps(rect, w));
  }
  function findSpot(w, hh) {
    const g = grid();
    for (const [sw, sh] of [[w, hh], [Math.min(w, 2), Math.min(hh, 2)], [1, 1]]) {
      for (let y = 0; y + sh <= g.rows; y++)
        for (let x = 0; x + sw <= g.columns; x++)
          if (fits({ x, y, w: sw, h: sh })) return { x, y, w: sw, h: sh };
    }
    return null;
  }

  // ------------------------------------------------------------------ rendu
  function renderCanvas() {
    const g = grid();
    const canvas = $("canvas");
    canvas.style.setProperty("--cols", g.columns);
    canvas.style.setProperty("--rows", g.rows);
    // format paysage d'un téléphone (≈ 20:9) ; portrait si demandé
    canvas.style.setProperty("--ar", state.tpl.orientation === "portrait" ? (9 / 19).toFixed(3) : (915 / 412).toFixed(3));
    $("cells").replaceChildren(...Array.from({ length: g.columns * g.rows }, () => h("div")));

    state.instances.forEach((i) => i.inst.destroy && i.inst.destroy());
    state.instances = [];
    const items = $("items");
    items.replaceChildren();
    const ctx = {
      toast, templateId: state.id, toggleModule: () => toast("Interrupteurs actifs sur le dashboard"),
      setTheme: () => {}, switchTemplate: () => {},
    };
    for (const w of state.tpl.widgets) {
      const factory = window.Widgets[w.type] || window.Widgets.unknown;
      let inst;
      try { inst = factory(w, ctx); } catch (e) { console.error(e); inst = window.Widgets.unknown(w); }
      const hit = h("div.ed-hit", { title: `${Props.TYPE_INFO[w.type]?.label || w.type} · glisser pour déplacer` });
      const handle = h("div.ed-resize", { title: "Redimensionner" });
      window.WidgetStyle.apply(inst.el, w.options || {});
      const item = h("div.ed-item", { dataset: { id: w.id } }, inst.el, hit, handle);
      place(item, w);
      item.classList.toggle("selected", w.id === state.selected);
      bindDrag(item, hit, w, "move");
      bindDrag(item, handle, w, "resize");
      items.appendChild(item);
      state.instances.push({ w, inst, item });
      // dernières données connues pour un aperçu immédiat
      for (const t of inst.topics || []) if (lastData[t]) safe(() => inst.onData(t, lastData[t]));
    }
    applyThemeColors();
    syncSubscriptions();
  }

  function place(item, r) {
    item.style.setProperty("--x", r.x);
    item.style.setProperty("--y", r.y);
    item.style.setProperty("--w", r.w);
    item.style.setProperty("--h", r.h);
  }

  function safe(fn) { try { fn(); } catch (e) { console.error(e); } }

  function applyThemeColors() {
    const cs = getComputedStyle(document.documentElement);
    const v = (n) => cs.getPropertyValue(n).trim();
    const colors = { c1: v("--c1"), c2: v("--c2"), c3: v("--c3"), c4: v("--c4"), grid: v("--border") };
    state.instances.forEach(({ inst }) => inst.onTheme && inst.onTheme(colors));
  }

  // ---------------------------------------------------------- glisser-déposer
  function bindDrag(item, handleEl, w, mode) {
    handleEl.addEventListener("pointerdown", (ev) => {
      if (ev.button !== 0) return;
      ev.preventDefault();
      ev.stopPropagation();
      select(w.id);
      const g = grid();
      const rect = $("items").getBoundingClientRect();
      const pad = 8, gap = 8;
      const stepX = (rect.width - 2 * pad + gap) / g.columns;
      const stepY = (rect.height - 2 * pad + gap) / g.rows;
      const start = { x: ev.clientX, y: ev.clientY, r: { x: w.x, y: w.y, w: w.w, h: w.h } };
      let cand = start.r;
      handleEl.setPointerCapture(ev.pointerId);
      item.classList.add("dragging");

      const move = (e) => {
        const dx = Math.round((e.clientX - start.x) / stepX), dy = Math.round((e.clientY - start.y) / stepY);
        cand = mode === "move"
          ? { x: start.r.x + dx, y: start.r.y + dy, w: start.r.w, h: start.r.h }
          : { x: start.r.x, y: start.r.y, w: Math.max(1, start.r.w + dx), h: Math.max(1, start.r.h + dy) };
        cand.x = Math.max(0, Math.min(g.columns - cand.w, cand.x));
        cand.y = Math.max(0, Math.min(g.rows - cand.h, cand.y));
        cand.w = Math.min(cand.w, g.columns - cand.x);
        cand.h = Math.min(cand.h, g.rows - cand.y);
        place(item, cand);
        item.classList.toggle("invalid", !fits(cand, w.id));
      };
      const up = () => {
        handleEl.removeEventListener("pointermove", move);
        handleEl.removeEventListener("pointerup", up);
        handleEl.removeEventListener("pointercancel", up);
        item.classList.remove("dragging", "invalid");
        const changed = cand.x !== w.x || cand.y !== w.y || cand.w !== w.w || cand.h !== w.h;
        if (changed && fits(cand, w.id)) {
          Object.assign(w, cand);
          setDirty(true);
          renderProps();
          // un redimensionnement change le rendu interne : on reconstruit ce widget
          if (mode === "resize") renderCanvas();
        } else {
          place(item, w);
          if (changed) toast("Emplacement occupé ou hors de la grille");
        }
      };
      handleEl.addEventListener("pointermove", move);
      handleEl.addEventListener("pointerup", up);
      handleEl.addEventListener("pointercancel", up);
    });
  }

  function select(id) {
    state.selected = id;
    state.instances.forEach(({ w, item }) => item.classList.toggle("selected", w.id === id));
    renderProps();
  }

  // ------------------------------------------------------------- propriétés
  function renderProps() {
    const w = state.tpl.widgets.find((x) => x.id === state.selected) || null;
    Props.render($("props"), w, {
      meta: state.meta,
      templates: state.templates,
      grid: grid(),
      toast,
      onChange(rebuildProps) {
        if (w) {
          const g = grid();
          w.w = Math.min(w.w, g.columns); w.h = Math.min(w.h, g.rows);
          w.x = Math.min(w.x, g.columns - w.w); w.y = Math.min(w.y, g.rows - w.h);
        }
        setDirty(true);
        renderCanvas();
        if (rebuildProps) renderProps();
      },
      costOf: (x) => costText(modulesFor(x.type, x.options)),
      extraMetrics,
      openDrives: () => openDrives(),
      openLaunchers,
      obs: () => state.obs,
      loadObs: async () => { await loadObs(); renderProps(); },
      hwError: state.hwError,
      onDelete: () => removeSelected(),
      onDuplicate: () => duplicateSelected(),
      pickIcon: openIconPicker,
    });
  }

  function addWidget(type) {
    const info = Props.TYPE_INFO[type];
    const spot = findSpot(info.size[0], info.size[1]);
    if (!spot) { toast("Plus de place libre : agrandissez la grille ou retirez un widget"); return; }
    const w = Object.assign({ id: uniqueWidgetId(type), type, options: defaultOptions(type) }, spot);
    state.tpl.widgets.push(w);
    setDirty(true);
    state.selected = w.id;
    renderCanvas();
    renderProps();
  }

  function defaultOptions(type) {
    switch (type) {
      case "gauge": return { metric: "cpu.temp" };
      case "value": return { metric: "cpu.load" };
      case "card": return { kind: "gpu" };
      case "chart": return { metrics: ["cpu.load", "gpu.load"], window: 120 };
      case "htop": return { count: 8, sortBy: "cpu" };
      case "cores": return { numbers: true };
      case "mixer": return { showOutput: true, activeOnly: false };
      case "obs": return { showScenes: true, showControls: true };
      case "button": return { label: "Micro", icon: "mic", action: { kind: "audio.mic_toggle" } };
      default: return {};
    }
  }

  function removeSelected() {
    if (!state.selected) return;
    const w = state.tpl.widgets.find((x) => x.id === state.selected);
    const name = (Props.TYPE_INFO[w && w.type] || {}).label || "widget";
    const label = w && w.options && w.options.label ? ` « ${w.options.label} »` : "";
    if (!confirm(`Supprimer le widget ${name}${label} ?\n(Ctrl+Z n'existe pas : fermez sans enregistrer pour annuler.)`)) return;
    state.tpl.widgets = state.tpl.widgets.filter((x) => x.id !== state.selected);
    state.selected = null;
    setDirty(true);
    renderCanvas();
    renderProps();
  }

  function duplicateSelected() {
    const src = state.tpl.widgets.find((w) => w.id === state.selected);
    if (!src) return;
    const spot = findSpot(src.w, src.h);
    if (!spot) { toast("Plus de place libre"); return; }
    const copy = Object.assign(clone(src), spot, { id: uniqueWidgetId(src.type) });
    state.tpl.widgets.push(copy);
    state.selected = copy.id;
    setDirty(true);
    renderCanvas();
    renderProps();
  }

  // --------------------------------------------------------- sélecteur icône
  function openIconPicker(current, onPick) {
    const modal = $("icon-picker"), search = $("icon-search"), gridEl = $("icon-grid");
    const draw = () => {
      const names = Icons.search(search.value).slice(0, 400);
      gridEl.replaceChildren(...names.map((n) => {
        const b = h("button", { type: "button", title: n }, Icons.el(n, 24), h("span", { text: n }));
        if (n === current) b.classList.add("current");
        b.addEventListener("click", () => { modal.hidden = true; onPick(n); });
        return b;
      }));
      if (!names.length) gridEl.appendChild(h("p.muted", { text: "Aucune icône ne correspond." }));
    };
    search.value = "";
    search.oninput = draw;
    draw();
    modal.hidden = false;
    search.focus();
  }
  $("icon-close").addEventListener("click", () => { $("icon-picker").hidden = true; });
  $("icon-picker").addEventListener("click", (e) => { if (e.target.id === "icon-picker") e.currentTarget.hidden = true; });

  // ----------------------------------------------------------- appairage
  async function openPairing() {
    let p;
    try { p = await api("/api/editor/pairing"); } catch (e) { toast(e.message); return; }
    const sel = $("pair-ip");
    const show = (i) => {
      const l = p.links[i];
      if (!l) { $("pair-url").textContent = "aucun réseau local détecté"; $("pair-qr").removeAttribute("src"); return; }
      $("pair-qr").src = l.qr + "&t=" + Date.now();
      $("pair-url").textContent = l.url;
      $("pair-warn").textContent = l.warning ? "⚠ " + l.warning : "";
      $("pair-warn").hidden = !l.warning;
    };
    sel.replaceChildren(...p.links.map((l, i) => h("option", {
      value: i,
      text: l.ip + (l.category === "public" ? " (réseau Public : bloqué)" : i === 0 ? " (interface principale)" : ""),
    })));
    sel.hidden = p.links.length < 2;
    sel.onchange = () => show(Number(sel.value));
    $("pair-pin").textContent = p.pin;
    show(0);
    $("pairing").hidden = false;
  }
  $("pair-close").addEventListener("click", () => { $("pairing").hidden = true; $("pair-qr").removeAttribute("src"); });

  // --------------------------------------------------------------- Discord
  function showDiscordStatus(s) {
    const el = $("dc-status");
    el.className = "ed-help " + (s.connected ? "ok" : s.error ? "err" : "");
    el.textContent = s.connected ? `✔ Connecté à Discord${s.user ? " : " + s.user : ""}`
      : s.authorized ? "Autorisé — connexion à la prochaine utilisation" + (s.error ? ` (${s.error})` : "")
      : s.configured ? "Configuré — cliquez sur Connecter" + (s.error ? ` (${s.error})` : "")
      : "Non configuré";
  }
  async function openDiscord() {
    try {
      const s = await api("/api/editor/discord");
      $("dc-id").value = s.client_id || "";
      $("dc-secret").value = "";
      $("dc-secret").placeholder = s.has_secret ? "(enregistré — laisser vide pour le garder)" : "";
      $("dc-redirect").textContent = s.redirect_uri;
      showDiscordStatus(s);
      $("discord").hidden = false;
    } catch (e) { toast(e.message); }
  }
  $("dc-close").addEventListener("click", () => { $("discord").hidden = true; });
  $("dc-save").addEventListener("click", async () => {
    try {
      showDiscordStatus(await api("/api/editor/discord", { method: "POST", body: { client_id: $("dc-id").value.trim(), client_secret: $("dc-secret").value.trim() } }));
      $("dc-secret").value = "";
      toast("Configuration Discord enregistrée");
    } catch (e) { toast(e.message); }
  });
  $("dc-connect").addEventListener("click", async () => {
    $("dc-status").className = "ed-help";
    $("dc-status").textContent = "Regardez Discord : une fenêtre d'autorisation s'est ouverte…";
    try { showDiscordStatus(await api("/api/editor/discord/connect", { method: "POST", body: {} })); }
    catch (e) { $("dc-status").className = "ed-help err"; $("dc-status").textContent = e.message; }
  });
  $("dc-forget").addEventListener("click", async () => {
    if (!confirm("Oublier l'autorisation Discord sur ce PC ?")) return;
    try { showDiscordStatus(await api("/api/editor/discord/forget", { method: "POST", body: {} })); } catch (e) { toast(e.message); }
  });
  $("btn-discord").addEventListener("click", openDiscord);

  // ------------------------------------------------------- disques surveillés
  function renderDrives(s) {
    $("drives-all").checked = !!s.all;
    $("drives-list").replaceChildren(...(s.drives || []).map((d) => {
      const i = h("input", { type: "checkbox", dataset: { letter: d.letter } });
      i.checked = !!d.selected;
      i.disabled = !!s.all;
      const size = d.total_gb >= 1000 ? `${(d.total_gb / 1024).toFixed(1)} To` : `${d.total_gb} Go`;
      return h("label", null, i, ` ${d.letter}:${d.label ? ` — ${d.label}` : ""} (${size})`);
    }));
  }
  async function openDrives() {
    try { renderDrives(await api("/api/editor/drives")); $("drives").hidden = false; } catch (e) { toast(e.message); }
  }
  $("btn-drives").addEventListener("click", openDrives);
  // Ouvert depuis l'icône (« Disques surveillés… ») : le réglage s'affiche directement
  if (location.hash === "#drives") setTimeout(openDrives, 300);
  $("drives-close").addEventListener("click", () => { $("drives").hidden = true; });
  $("drives-all").addEventListener("change", () => {
    $("drives-list").querySelectorAll("input").forEach((i) => { i.disabled = $("drives-all").checked; if ($("drives-all").checked) i.checked = true; });
  });
  $("drives-save").addEventListener("click", async () => {
    const all = $("drives-all").checked;
    const drives = [...$("drives-list").querySelectorAll("input:checked")].map((i) => i.dataset.letter);
    try {
      renderDrives(await api("/api/editor/drives", { method: "POST", body: all ? { all: true } : { drives } }));
      toast(all ? "Tous les disques sont surveillés" : `Disques surveillés : ${drives.length ? drives.map((l) => l + ":").join(" ") : "aucun"}`);
      $("drives").hidden = true;
    } catch (e) { toast(e.message); }
  });

  // ------------------------------------------------------- profil automatique
  let autoRules = [];
  function tplOptions(sel, value, withNone) {
    sel.replaceChildren(...(withNone ? [h("option", { value: "", text: "(rester sur le profil du jeu)" })] : []),
      ...state.templates.map((t) => h("option", { value: t.id, text: t.name })));
    sel.value = value || "";
  }
  function renderAutoRules() {
    $("auto-rules").replaceChildren(...(autoRules.length ? autoRules.map((r, i) => {
      const sel = h("select");
      tplOptions(sel, r.template, false);
      sel.addEventListener("change", () => { r.template = sel.value; });
      const del = h("button", { type: "button", text: "Retirer" });
      del.addEventListener("click", () => { autoRules.splice(i, 1); renderAutoRules(); });
      return h("div.ed-ln-item", { style: { gridTemplateColumns: "minmax(0,1fr) minmax(0,1fr) auto" } }, h("strong", { text: r.process }), sel, del);
    }) : [h("p.muted.ed-help", { text: "Aucun jeu pour l'instant." })]));
  }
  async function openAuto() {
    try {
      const s = await api("/api/editor/autoprofile");
      autoRules = (s.rules || []).map((r) => Object.assign({}, r));
      $("auto-enabled").checked = !!s.enabled;
      tplOptions($("auto-fallback"), s.fallback, true);
      $("auto-procs").replaceChildren(...(s.processes || []).map((p) => h("option", { value: p })));
      renderAutoRules();
      $("auto").hidden = false;
    } catch (e) { toast(e.message); }
  }
  $("btn-auto").addEventListener("click", openAuto);
  $("auto-close").addEventListener("click", () => { $("auto").hidden = true; });
  $("auto-add").addEventListener("click", () => {
    let p = $("auto-proc").value.trim();
    if (!p) return;
    if (!/\.exe$/i.test(p)) p += ".exe";
    const gaming = state.templates.find((t) => /gaming/i.test(t.id)) || state.templates[0];
    autoRules.push({ process: p, template: gaming ? gaming.id : "" });
    $("auto-proc").value = "";
    renderAutoRules();
  });
  $("auto-save").addEventListener("click", async () => {
    try {
      await api("/api/editor/autoprofile", { method: "POST", body: { enabled: $("auto-enabled").checked, fallback: $("auto-fallback").value, rules: autoRules } });
      toast("Profil automatique enregistré");
      $("auto").hidden = true;
    } catch (e) { toast(e.message); }
  });

  // -------------------------------------------------------------------- OBS
  state.obs = null;
  function showObsStatus(s) {
    state.obs = s;
    const el = $("obs-status");
    el.className = "ed-help" + (s.enabled && !s.connected ? " err" : "");
    el.textContent = !s.enabled ? "Désactivé"
      : s.connected ? `Connecté — scène « ${s.scene || "?"} », ${(s.scenes || []).length} scène(s)` + (s.inputs ? `, ${s.inputs.length} source(s) audio` : "")
      : s.error || "Non connecté";
  }
  async function loadObs() {
    try { showObsStatus(await api("/api/editor/obs")); } catch (e) { toast(e.message); }
    return state.obs;
  }
  async function openObs() {
    $("obs-status").textContent = "Connexion à OBS…";
    $("obs").hidden = false;
    const s = await loadObs();
    if (!s) return;
    $("obs-enabled").checked = !!s.enabled;
    $("obs-port").value = s.port || 4455;
    $("obs-password").value = "";
    $("obs-password").placeholder = s.has_password ? "(enregistré — laisser vide pour le garder)" : "(aucun)";
  }
  $("btn-obs").addEventListener("click", openObs);
  $("obs-close").addEventListener("click", () => { $("obs").hidden = true; renderProps(); });
  $("obs-save").addEventListener("click", async () => {
    $("obs-status").className = "ed-help";
    $("obs-status").textContent = "Connexion à OBS…";
    try {
      showObsStatus(await api("/api/editor/obs", { method: "POST", body: { enabled: $("obs-enabled").checked, port: Number($("obs-port").value), password: $("obs-password").value } }));
      $("obs-password").value = "";
    } catch (e) { toast(e.message); }
  });
  $("obs-forget").addEventListener("click", async () => {
    try { showObsStatus(await api("/api/editor/obs", { method: "POST", body: { forget_password: true } })); } catch (e) { toast(e.message); }
  });

  // ------------------------------------------------------- applis lançables
  let startMenu = [], launcherDone = null;
  function renderLaunchers(list) {
    state.meta.launchers = list.map((l) => ({ id: l.id, name: l.name, target: l.target }));
    $("ln-list").replaceChildren(...(list.length ? list.map((l) => {
      const del = h("button", { type: "button", text: "Retirer" });
      del.addEventListener("click", async () => {
        if (!confirm(`Retirer « ${l.name} » ? Les boutons qui la lancent ne feront plus rien.`)) return;
        try { renderLaunchers((await api("/api/editor/launchers/remove", { method: "POST", body: { id: l.id } })).launchers); } catch (e) { toast(e.message); }
      });
      return h("div.ed-ln-item", null, h("div", null, h("strong", { text: l.name }), h("small", { text: l.target })), del);
    }) : [h("p.muted.ed-help", { text: "Aucune pour l'instant." })]));
  }
  function renderStartMenu() {
    const q = $("ln-search").value.trim().toLowerCase();
    const items = startMenu.filter((x) => !q || x.name.toLowerCase().includes(q)).slice(0, 80);
    $("ln-start").replaceChildren(...items.map((x) => {
      const add = h("button", { type: "button", text: "Ajouter" });
      add.addEventListener("click", () => addLauncher(x.name, x.target));
      return h("div.ed-ln-item", null, h("div", null, h("strong", { text: x.name })), add);
    }));
  }
  async function addLauncher(name, target) {
    try {
      const l = await api("/api/editor/launchers", { method: "POST", body: { name, target } });
      renderLaunchers((await api("/api/editor/launchers")).launchers);
      toast(`« ${l.name} » ajoutée`);
      if (launcherDone) { const cb = launcherDone; launcherDone = null; $("launchers").hidden = true; cb(l.id); }
    } catch (e) { toast(e.message); }
  }
  /** Ouvre la gestion des applis ; cb(id) reçoit l'appli ajoutée (pour la sélectionner dans le bouton). */
  async function openLaunchers(cb) {
    launcherDone = cb || null;
    try {
      const d = await api("/api/editor/launchers");
      startMenu = d.start_menu || [];
      renderLaunchers(d.launchers || []);
      $("ln-search").value = "";
      renderStartMenu();
      $("launchers").hidden = false;
      $("ln-search").focus();
    } catch (e) { toast(e.message); }
  }
  $("ln-search").addEventListener("input", renderStartMenu);
  $("ln-close").addEventListener("click", () => { $("launchers").hidden = true; launcherDone = null; renderProps(); });
  $("ln-browse").addEventListener("click", async () => {
    try {
      toast("Choisissez le programme dans la fenêtre ouverte sur le PC…");
      const r = await api("/api/editor/launchers/browse", { method: "POST", body: {} });
      if (r.path) await addLauncher("", r.path);
    } catch (e) { toast(e.message); }
  });
  $("ln-url-add").addEventListener("click", () => { const v = $("ln-url").value.trim(); if (v) addLauncher("", v).then(() => { $("ln-url").value = ""; }); });

  // ------------------------------------------------------------- profils
  function fillProfileForm() {
    const t = state.tpl, g = grid();
    $("tpl-name").value = t.name || "";
    $("tpl-cols").value = g.columns;
    $("tpl-rows").value = g.rows;
    const theme = $("tpl-theme");
    theme.replaceChildren(...state.meta.themes.map((k) => h("option", { value: k, text: THEME_LABELS[k] || k, selected: k === t.theme })));
    document.documentElement.dataset.theme = t.theme || "dark";
    const badge = $("tpl-badge");
    const isDefault = state.meta.active === state.id;
    const tags = [];
    if (t.builtin) tags.push(t.modified ? "livré · modifié" : "livré");
    if (isDefault) tags.push("par défaut");
    badge.textContent = tags.join(" · ");
    badge.hidden = !tags.length;
    $("btn-delete").textContent = t.builtin ? "Rétablir l'original" : "Supprimer";
    $("btn-delete").disabled = t.builtin && !t.modified;
    $("btn-default").disabled = isDefault;
  }

  function fillTemplateSelect() {
    const sel = $("tpl-select");
    sel.replaceChildren(...state.templates.map((t) => h("option", { value: t.id, text: t.name + (t.id === state.meta.active ? " ★" : ""), selected: t.id === state.id })));
    if (state.id && !state.templates.some((t) => t.id === state.id)) sel.appendChild(h("option", { value: state.id, text: (state.tpl.name || state.id) + " (non enregistré)", selected: true }));
  }

  async function refreshLists() {
    state.meta = await api("/api/editor/meta");
    state.meta.keys = (state.meta.keys || []).map((k) => k.toLowerCase());
    state.templates = state.meta.templates;
    // Lectures HWiNFO disponibles (liste vide si HWiNFO n'est pas lancé)
    try {
      const hw = await api("/api/editor/hwinfo");
      state.hw = hw.readings || [];
      state.hwError = hw.available ? null : hw.error;
      M.learnHw(state.hw);
    } catch (_) { state.hw = []; }
  }

  /** Métriques dynamiques proposées dans l'éditeur : disques présents et lectures HWiNFO. */
  function extraMetrics() {
    const out = [];
    const drives = (lastData.sensors && lastData.sensors.disk && lastData.sensors.disk.drives) || [];
    for (const d of drives) {
      const name = d.label ? ` (${d.label})` : "";
      out.push([`drive.${d.letter}.pct`, `Disque ${d.letter}:${name} utilisé (%)`]);
      out.push([`drive.${d.letter}.free`, `Disque ${d.letter}:${name} libre (Go)`]);
    }
    for (const r of state.hw || []) out.push([r.id, `HWiNFO · ${r.sensor} · ${r.label}${r.unit ? ` (${r.unit})` : ""}`]);
    return out;
  }

  async function loadTemplate(id) {
    const t = await api(`/api/templates/${encodeURIComponent(id)}`);
    state.id = id;
    state.tpl = t;
    state.tpl.widgets = (t.widgets || []).map((w) => Object.assign({ options: {} }, w));
    state.selected = null;
    setDirty(false);
    fillTemplateSelect();
    fillProfileForm();
    renderCanvas();
    renderProps();
  }

  function confirmDiscard() { return !state.dirty || confirm("Abandonner les modifications non enregistrées ?"); }

  function payload() {
    const t = clone(state.tpl);
    delete t.id; delete t.builtin; delete t.modified;
    return t;
  }

  async function save() {
    try {
      const saved = await api(`/api/editor/templates/${encodeURIComponent(state.id)}`, { method: "PUT", body: payload() });
      await refreshLists();
      state.tpl = saved;
      state.tpl.widgets = saved.widgets.map((w) => Object.assign({ options: {} }, w));
      setDirty(false);
      fillTemplateSelect();
      fillProfileForm();
      renderCanvas();
      renderProps();
      toast("Profil enregistré : les téléphones qui l'affichent se rechargent");
    } catch (e) {
      toast("Enregistrement refusé : " + e.message);
    }
  }

  function newTemplate(base) {
    if (!confirmDiscard()) return;
    const name = base ? `${base.name || "Profil"} (copie)` : "Nouveau profil";
    state.id = uniqueTemplateId(base ? `${state.id}-copie` : "nouveau-profil");
    state.tpl = base ? Object.assign(clone(base), { name, builtin: false, modified: false })
      : { name, theme: "dark", orientation: "landscape", grid: { columns: 12, rows: 6 }, widgets: [] };
    state.selected = null;
    setDirty(true);
    fillTemplateSelect();
    fillProfileForm();
    renderCanvas();
    renderProps();
    toast("Pensez à enregistrer le nouveau profil");
  }

  function exportTemplate() {
    const blob = new Blob([JSON.stringify(payload(), null, 2)], { type: "application/json" });
    const a = h("a", { href: URL.createObjectURL(blob), download: `${state.id}.json` });
    document.body.appendChild(a);
    a.click();
    setTimeout(() => { URL.revokeObjectURL(a.href); a.remove(); }, 1000);
  }

  async function importTemplate(file) {
    if (!file) return;
    if (file.size > 256 * 1024) { toast("Fichier trop volumineux (256 Ko max)"); return; }
    let data;
    try { data = JSON.parse(await file.text()); } catch (_) { toast("Fichier JSON invalide"); return; }
    if (!data || !Array.isArray(data.widgets)) { toast("Ce fichier n'est pas un profil PulseDeck"); return; }
    if (!confirmDiscard()) return;
    const id = uniqueTemplateId(data.name || file.name.replace(/\.json$/i, ""));
    try {
      // Le serveur valide et nettoie entièrement le contenu importé
      await api(`/api/editor/templates/${encodeURIComponent(id)}`, { method: "PUT", body: data });
      await refreshLists();
      await loadTemplate(id);
      toast(`Profil « ${state.tpl.name} » importé`);
    } catch (e) { toast("Import refusé : " + e.message); }
  }

  async function deleteTemplate() {
    const t = state.tpl;
    const msg = t.builtin ? "Rétablir la version d'origine de ce profil livré ?" : `Supprimer définitivement le profil « ${t.name} » ?`;
    if (!confirm(msg)) return;
    if (!state.templates.some((x) => x.id === state.id)) { await refreshLists(); await loadTemplate(state.meta.active); return; }
    try {
      await api(`/api/editor/templates/${encodeURIComponent(state.id)}`, { method: "DELETE" });
      await refreshLists();
      setDirty(false);
      await loadTemplate(t.builtin ? state.id : state.meta.active);
      toast(t.builtin ? "Profil d'origine rétabli" : "Profil supprimé");
    } catch (e) { toast(e.message); }
  }

  async function setDefault() {
    if (state.dirty) { toast("Enregistrez d'abord le profil"); return; }
    try {
      await api("/api/editor/active", { method: "POST", body: { template: state.id } });
      await refreshLists();
      fillTemplateSelect();
      fillProfileForm();
      toast("Profil affiché par défaut sur les téléphones");
    } catch (e) { toast(e.message); }
  }

  // --------------------------------------------------------------- données
  /** Collecteurs mesurés en permanence pendant que l'éditeur est ouvert : on connaît ainsi le coût
   *  d'un widget AVANT de l'ajouter (PresentMon exclu : il ne démarre qu'avec un widget FPS). */
  const MEASURE_TOPICS = ["selfmon", "sensors", "htop", "media", "audio", "clock", "net", "disk", "sys", "cores", "mixer"];

  /** Source PC d'une métrique (fps → PresentMon, net/disk → netdisk, sys → system, hw → HWiNFO). */
  function modulesForMetrics(keys) {
    const mods = new Set(["sensors"]);
    for (const k of keys) {
      const need = M.def(k).need || (String(k).startsWith("fps.") ? "fps" : null);
      if (need === "fps") mods.add("presentmon");
      else if (need === "net" || need === "disk") mods.add("netdisk");
      else if (need === "sys" || need === "cores") mods.add("system");
      else if (need === "hw") mods.add("hwinfo");
    }
    return [...mods];
  }

  /** Modules qu'un widget fait tourner sur le PC. */
  function modulesFor(type, options) {
    const o = options || {};
    switch (type) {
      case "gauge": case "value": return modulesForMetrics([o.metric || "cpu.load"]);
      case "chart": return modulesForMetrics(o.metrics || ["cpu.load", "gpu.load"]);
      case "card": return ["sensors"];
      case "cores": return ["sensors", "system"];
      case "mixer": return ["mixer"];
      case "obs": return ["obs"];
      case "fps": return ["sensors", "presentmon"];
      case "htop": return ["processes"];
      case "media": return ["media", "audio"];
      case "clock": return ["clock"];
      case "selfmon": return ["selfmon"];
      case "discord": return ["discord"];
      case "button": {
        const k = (o.action || {}).kind || "";
        return /^audio\.(mic|master_mute)/.test(k) ? ["audio"] : k.startsWith("discord.") ? ["discord"] : [];
      }
      default: return [];
    }
  }

  /** Coût mesuré d'un module, en ms de calcul par seconde (null si jamais mesuré). */
  function moduleCost(name) {
    const mods = (lastData.selfmon && lastData.selfmon.modules) || [];
    const m = mods.find((x) => x.name === name);
    if (!m || !m.cost || !m.cost.runs) return null;
    const perSec = 1000 / (m.interval_ms || 1000);
    return m.cost.avg_ms * perSec;
  }

  function costText(names) {
    if (!names.length) return "aucun coût (action à l'appui)";
    let total = 0, unknown = [];
    for (const n of names) {
      const c = moduleCost(n);
      if (c === null) unknown.push(n); else total += c;
    }
    const part = `≈ ${total < 0.1 ? total.toFixed(2) : total.toFixed(1)} ms/s`;
    return unknown.includes("presentmon") ? `${part} + PresentMon (processus séparé)` : unknown.length ? `${part} (mesure en cours…)` : part;
  }

  function renderCosts() {
    document.querySelectorAll("#palette button[data-type]").forEach((b) => {
      const label = b.querySelector(".ed-cost");
      if (label) label.textContent = costText(modulesFor(b.dataset.type, {}));
    });
    // Coût total du profil : chaque module compte une seule fois (partagé entre widgets)
    const names = new Set();
    state.tpl && state.tpl.widgets.forEach((w) => modulesFor(w.type, w.options).forEach((n) => names.add(n)));
    let total = 0;
    names.forEach((n) => { total += moduleCost(n) || 0; });
    const pct = total / 10; // ms par seconde -> % d'un cœur
    const el = $("profile-cost");
    if (el) el.textContent = `Coût du profil sur le PC : ≈ ${total.toFixed(1)} ms/s (${pct.toFixed(2)} % d'un cœur)` +
      (names.has("presentmon") ? " + PresentMon" : "") + " · 0 quand aucun écran ne l'affiche";
  }

  function syncSubscriptions() {
    if (!client) return;
    const topics = new Set(MEASURE_TOPICS);
    state.instances.forEach(({ inst }) => (inst.topics || []).forEach((t) => topics.add(t)));
    const wanted = [...topics];
    const current = [...client.topics];
    const removed = current.filter((t) => !topics.has(t));
    if (removed.length) client.unsubscribe(removed);
    const added = wanted.filter((t) => !client.topics.has(t));
    if (added.length) client.subscribe(added);
  }

  function startLiveData() {
    client = new PulseClient();
    client.onState((s) => {
      $("status-dot").className = "status-dot " + s;
      $("status").textContent = s === "open" ? "Aperçu avec les données en direct" : "Aperçu (données en attente…)";
    });
    for (const t of ["sensors", "history", "clock", "htop", "selfmon", "media", "audio", "discord", "mixer"]) {
      client.on(t, (d, topic) => {
        lastData[topic] = d;
        state.instances.forEach(({ inst }) => { if ((inst.topics || []).includes(topic)) safe(() => inst.onData(topic, d)); });
        if (topic === "selfmon") renderCosts();
      });
    }
    client.connect();
    syncSubscriptions();
  }

  // ------------------------------------------------------------ événements
  function bindUi() {
    const palette = $("palette");
    for (const type of state.meta.widget_types) {
      const info = Props.TYPE_INFO[type] || { label: type, icon: "box" };
      palette.appendChild(h("button", { type: "button", title: `Ajouter : ${info.label}`, dataset: { type }, onclick: () => addWidget(type) },
        Icons.el(info.icon, 16), h("span.ed-pal-text", null, info.label, h("span.ed-cost", { text: "mesure…" }))));
    }
    $("tpl-select").addEventListener("change", async (e) => {
      const id = e.target.value;
      if (!confirmDiscard()) { e.target.value = state.id; return; }
      await loadTemplate(id);
    });
    $("tpl-name").addEventListener("change", (e) => { state.tpl.name = e.target.value.trim() || "Sans titre"; setDirty(true); });
    const gridInput = (key) => (e) => {
      const v = Math.max(1, Math.min(state.meta.max_grid || 24, Math.round(Number(e.target.value) || 1)));
      const g = grid();
      const next = Object.assign({}, g, { [key]: v });
      const outside = state.tpl.widgets.filter((w) => w.x + w.w > next.columns || w.y + w.h > next.rows);
      if (outside.length) { e.target.value = g[key]; toast(`${outside.length} widget(s) dépasseraient : déplacez-les d'abord`); return; }
      g[key] = v;
      setDirty(true);
      renderCanvas();
      renderProps();
    };
    $("tpl-cols").addEventListener("change", gridInput("columns"));
    $("tpl-rows").addEventListener("change", gridInput("rows"));
    $("tpl-theme").addEventListener("change", (e) => {
      state.tpl.theme = e.target.value;
      document.documentElement.dataset.theme = e.target.value;
      applyThemeColors();
      setDirty(true);
    });
    $("btn-save").addEventListener("click", save);
    $("btn-phone").addEventListener("click", openPairing);
    $("btn-new").addEventListener("click", () => newTemplate(null));
    $("btn-dup").addEventListener("click", () => newTemplate(state.tpl));
    $("btn-export").addEventListener("click", exportTemplate);
    $("btn-import").addEventListener("click", () => $("file-import").click());
    $("file-import").addEventListener("change", (e) => { importTemplate(e.target.files[0]); e.target.value = ""; });
    $("btn-delete").addEventListener("click", deleteTemplate);
    $("btn-default").addEventListener("click", setDefault);
    $("canvas").addEventListener("pointerdown", (e) => {
      // Cliquer sur le canevas quitte le champ en cours de saisie : Suppr, flèches et Ctrl+D agissent sur le widget
      if (document.activeElement && document.activeElement !== document.body) document.activeElement.blur();
      if (e.target.closest(".ed-item") === null) select(null);
    });

    document.addEventListener("keydown", (e) => {
      const typing = /^(INPUT|SELECT|TEXTAREA)$/.test(document.activeElement.tagName);
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "s") { e.preventDefault(); save(); return; }
      if (typing) return;
      if (e.key === "Delete" && state.selected) { e.preventDefault(); removeSelected(); }
      if (e.key === "Escape") { $("icon-picker").hidden = true; select(null); }
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "d" && state.selected) { e.preventDefault(); duplicateSelected(); }
      // flèches : déplacement fin du widget sélectionné
      const arrows = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] };
      const w = state.tpl.widgets.find((x) => x.id === state.selected);
      if (w && arrows[e.key]) {
        e.preventDefault();
        const [dx, dy] = arrows[e.key];
        const cand = e.shiftKey ? { x: w.x, y: w.y, w: w.w + dx, h: w.h + dy } : { x: w.x + dx, y: w.y + dy, w: w.w, h: w.h };
        if (fits(cand, w.id)) { Object.assign(w, cand); setDirty(true); renderCanvas(); renderProps(); }
      }
    });
    window.addEventListener("beforeunload", (e) => { if (state.dirty) { e.preventDefault(); e.returnValue = ""; } });
  }

  // ---------------------------------------------------------------- départ
  (async function start() {
    try {
      await Icons.load();
      await refreshLists();
    } catch (e) {
      document.body.replaceChildren(h("section.center", null, h("div.card", null,
        h("h2", { text: "Éditeur indisponible" }),
        h("p", { text: "Ouvrez l'éditeur depuis l'icône PulseDeck de la barre des tâches (clic droit → Personnaliser le dashboard)." }),
        h("p.muted", { text: e.message }))));
      return;
    }
    bindUi();
    await loadTemplate(state.meta.active || (state.templates[0] && state.templates[0].id));
    startLiveData();
  })();
})();
