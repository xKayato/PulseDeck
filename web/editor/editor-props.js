/* PulseDeck — panneau de propriétés de l'éditeur (un formulaire par type de widget). */
(function (global) {
  "use strict";
  const { h } = global.Dom;
  const Icons = global.Icons;
  const M = global.Metrics;

  const TYPE_INFO = {
    gauge: { label: "Jauge", icon: "gauge", size: [2, 2] },
    value: { label: "Valeur", icon: "activity", size: [2, 1] },
    card: { label: "Carte CPU/GPU/RAM", icon: "cpu", size: [3, 3] },
    chart: { label: "Courbe", icon: "chart-line", size: [4, 3] },
    clock: { label: "Horloge", icon: "clock", size: [2, 1] },
    fps: { label: "FPS", icon: "gamepad-2", size: [2, 2] },
    htop: { label: "Top applis", icon: "list", size: [4, 3] },
    selfmon: { label: "Auto-monitoring", icon: "settings", size: [6, 4] },
    media: { label: "Média", icon: "eighth-notes", size: [5, 3] },
    button: { label: "Bouton", icon: "zap", size: [2, 2] },
    discord: { label: "Discord vocal", icon: "headphones", size: [3, 4] },
    cores: { label: "Cœurs CPU", icon: "cpu", size: [4, 2] },
    mixer: { label: "Mélangeur audio", icon: "sliders-horizontal", size: [4, 3] },
    obs: { label: "OBS Studio", icon: "radio", size: [4, 3] },
  };

  const ACTION_LABELS = {
    "keyboard.hotkey": "Raccourci clavier",
    "media.play_pause": "Média : lecture / pause",
    "media.next": "Média : suivant",
    "media.prev": "Média : précédent",
    "media.seek": "Média : avancer / reculer",
    "audio.mic_toggle": "Micro : couper / rétablir",
    "audio.mic_mute": "Micro : couper",
    "audio.mic_unmute": "Micro : rétablir",
    "audio.master_mute": "Sourdine générale",
    "audio.master_volume": "Volume général",
    "audio.app_mute": "Sourdine d'une application",
    "audio.app_volume": "Volume d'une application",
    "ui.switch_theme": "Changer de thème",
    "discord.toggle_mute": "Discord : couper / rétablir mon micro",
    "discord.toggle_deafen": "Discord : couper / rétablir mon casque",
    "ui.switch_template": "Changer de profil",
    "macro": "Macro (suite d'actions)",
    "app.launch": "Lancer une application",
    "obs.scene": "OBS : changer de scène",
    "obs.stream_toggle": "OBS : démarrer / arrêter le live",
    "obs.record_toggle": "OBS : démarrer / arrêter l'enregistrement",
    "obs.record_pause": "OBS : pause de l'enregistrement",
    "obs.replay_toggle": "OBS : activer / couper le tampon de relecture",
    "obs.replay_save": "OBS : sauvegarder le replay (clip)",
    "obs.mute_toggle": "OBS : couper / rétablir une source audio",
  };
  const THEME_LABELS = { dark: "Sombre", light: "Clair", oled: "OLED", neon: "Néon", cyberpunk: "Cyberpunk" };
  const MODIFIERS = ["ctrl", "shift", "alt", "win"];

  // ---------------------------------------------------------------- champs
  function field(label, input) { return h("label.ed-field", null, label, input); }
  function check(label, checked, onChange) {
    const i = h("input", { type: "checkbox" });
    i.checked = !!checked;
    i.addEventListener("change", () => onChange(i.checked));
    return h("label.ed-field.check", null, i, label);
  }
  function text(value, onChange, attrs) {
    const i = h("input", Object.assign({ value: value ?? "" }, attrs || {}));
    i.addEventListener("change", () => onChange(i.value.trim()));
    return i;
  }
  function number(value, onChange, attrs) {
    const i = h("input", Object.assign({ type: "number", value: value ?? "" }, attrs || {}));
    i.addEventListener("change", () => onChange(i.value === "" ? undefined : Number(i.value)));
    return i;
  }
  function select(options, value, onChange) {
    const s = h("select");
    for (const [v, label] of options) s.appendChild(h("option", { value: v, text: label, selected: v === value }));
    s.addEventListener("change", () => onChange(s.value));
    return s;
  }
  function setOpt(o, key, v) { if (v === undefined || v === "" || v === null) delete o[key]; else o[key] = v; }

  /** Couleur facultative : vide = couleur du thème. */
  function colorField(label, o, key, change) {
    const pick = h("input", { type: "color", value: o[key] || "#4f8cff" });
    const txt = h("input", { value: o[key] || "", placeholder: "thème", maxlength: 7 });
    pick.addEventListener("input", () => { txt.value = pick.value; o[key] = pick.value; change(); });
    txt.addEventListener("change", () => {
      const v = txt.value.trim();
      if (/^#[0-9a-fA-F]{6}$/.test(v)) { o[key] = v; pick.value = v; } else { delete o[key]; txt.value = ""; }
      change();
    });
    return field(label, h("div.ed-color", null, pick, txt));
  }

  /** Sous-titre : composant mesuré (auto), masqué, ou texte libre. */
  function subtitleField(o, change) {
    const mode = !o.subtitle || o.subtitle === "auto" ? "auto" : o.subtitle === "none" ? "none" : "text";
    const custom = h("input", { value: mode === "text" ? o.subtitle : "", maxlength: 40, placeholder: "ex. Ma RTX", hidden: mode !== "text" });
    custom.addEventListener("change", () => { setOpt(o, "subtitle", custom.value.trim() || undefined); change(); });
    const sel = select([["auto", "Composant mesuré (auto)"], ["none", "Aucun"], ["text", "Texte personnalisé"]], mode, (v) => {
      if (v === "auto") delete o.subtitle;
      else if (v === "none") o.subtitle = "none";
      else { custom.hidden = false; custom.focus(); return; }
      custom.hidden = true;
      change();
    });
    return field("Sous-titre", h("div", { style: { display: "grid", gap: "4px" } }, sel, custom));
  }

  let extraMetrics = () => [];
  function metricOptions(filter, current) {
    const list = Object.entries(M.METRICS).filter(([k]) => !filter || filter(k)).map(([k, d]) => [k, `${d.long} (${k})`]);
    for (const [k, label] of extraMetrics()) if (!filter || filter(k)) list.push([k, label]);
    // Métrique enregistrée mais absente (disque débranché, HWiNFO fermé) : on la garde sélectionnable
    if (current && !list.some(([k]) => k === current)) list.push([current, `${M.def(current).long || current} (indisponible)`]);
    return list;
  }

  // -------------------------------------------------------------- panneau
  /**
   * @param {HTMLElement} root
   * @param {object} w widget sélectionné (muté directement)
   * @param {object} env { meta, templates, grid, onChange(rebuild), onDelete, onDuplicate, pickIcon(current, cb) }
   */
  function render(root, w, env) {
    root.replaceChildren();
    if (!w) {
      root.appendChild(h("p.ed-empty", null,
        "Sélectionnez un widget pour le configurer, ou ajoutez-en un depuis la palette de gauche.", h("br"), h("br"),
        "Les modifications sont visibles tout de suite dans l'aperçu ; ",
        h("strong", { text: "Enregistrer" }), " les envoie aux téléphones, qui se rechargent automatiquement."));
      return;
    }
    extraMetrics = env.extraMetrics || (() => []);
    const o = (w.options = w.options || {});
    const info = TYPE_INFO[w.type] || { label: w.type, icon: "box" };
    // rebuild = true : le panneau est reconstruit (ex. type d'action changé => nouveaux réglages)
    const change = (rebuild) => env.onChange(rebuild === true);

    root.appendChild(h("div.ed-props-head", null, Icons.el(info.icon, 20), h("strong", { text: info.label }), h("span.muted", { text: `#${w.id}` })));
    if (env.costOf) root.appendChild(h("p.ed-help.muted", { text: `Coût sur le PC : ${env.costOf(w)} (partagé avec les widgets qui utilisent les mêmes données ; 0 quand aucun écran n'est connecté)` }));

    // Position / taille
    const g = env.grid;
    const pos = (k, max) => number(w[k], (v) => { w[k] = Math.max(k === "w" || k === "h" ? 1 : 0, Math.min(max, Math.round(v ?? 0))); change(); },
      { min: k === "w" || k === "h" ? 1 : 0, max });
    root.appendChild(h("h3", { text: "Position (cases)" }));
    root.appendChild(h("div.ed-row4", null,
      field("X", pos("x", g.columns - 1)), field("Y", pos("y", g.rows - 1)),
      field("Larg.", pos("w", g.columns)), field("Haut.", pos("h", g.rows))));

    root.appendChild(h("h3", { text: "Affichage" }));
    if (w.type !== "button") root.appendChild(field("Titre", text(o.label, (v) => { setOpt(o, "label", v); change(); }, { maxlength: 40, placeholder: "Titre par défaut" })));
    if (["gauge", "value", "card", "chart", "fps"].includes(w.type)) root.appendChild(subtitleField(o, change));
    root.appendChild(h("div.ed-row2", null,
      w.type === "button" ? h("span") : colorField("Couleur d'accent", o, "color", change),
      colorField("Fond", o, "background", change)));

    const gpuSelect = () => field("GPU", select([["", "GPU sélectionné (réglages)"]].concat((env.meta.gpus || []).map((x) => [x.id, x.name + (x.integrated ? " (intégré)" : "")])),
      o.gpu || "", (v) => { setOpt(o, "gpu", v); change(); }));
    const thresholds = (metricKey) => {
      const d = M.def(metricKey);
      const th = o.thresholds || {};
      const upd = (k) => (v) => {
        const t = Object.assign({}, o.thresholds || {});
        setOpt(t, k, v);
        if (Object.keys(t).length) o.thresholds = t; else delete o.thresholds;
        change();
      };
      return [
        h("h3", { text: "Seuils d'alerte" }),
        h("div.ed-row2", null,
          field("Avertissement (orange)", number(th.warn, upd("warn"), { placeholder: d.thresholds ? String(d.thresholds.warn) : "aucun" })),
          field("Critique (rouge)", number(th.crit, upd("crit"), { placeholder: d.thresholds ? String(d.thresholds.crit) : "aucun" }))),
        h("p.ed-help.muted", { text: "Vide = seuil par défaut de la métrique." }),
      ];
    };

    switch (w.type) {
      case "gauge":
      case "value":
        root.appendChild(field("Métrique", select(metricOptions(null, o.metric), o.metric || "cpu.load", (v) => { o.metric = v; change(true); })));
        if ((o.metric || "").startsWith("hw:") || env.hwError) root.appendChild(h("p.ed-help.muted", { text: env.hwError
          ? `Capteurs HWiNFO : ${env.hwError}. Lancez HWiNFO avec « Shared Memory Support » pour choisir n'importe quel capteur (carte mère, ventilateurs, SSD…).`
          : "Lecture HWiNFO : HWiNFO doit rester lancé (mémoire partagée activée)." }));
        if (/^(disk\.|drive\.)/.test(o.metric || "") && env.openDrives) {
          const b = h("button", { type: "button", text: "Choisir les disques surveillés…" });
          b.addEventListener("click", () => env.openDrives());
          root.appendChild(b);
        }
        if (o.metric === "net.ping") root.appendChild(h("p.ed-help.muted", { text: "Ping vers votre box par défaut. Pour un serveur Internet, renseignez « sensors.ping_host » dans config.local.json." }));
        if (o.metric === "phone.battery") root.appendChild(h("p.ed-help.muted", { text: "Batterie de l'écran qui affiche le dashboard. Fournie par Chrome, Edge et Samsung Internet ; Firefox et Safari ne la donnent pas." }));
        if ((o.metric || "").match(/^(gpu|vram)\./)) root.appendChild(gpuSelect());
        root.append(...thresholds(o.metric || "cpu.load"));
        break;
      case "card":
        root.appendChild(field("Type", select([["cpu", "Processeur"], ["gpu", "Carte graphique"], ["ram", "Mémoire"]], o.kind || "cpu", (v) => { o.kind = v; change(); })));
        if (o.kind === "gpu") root.appendChild(gpuSelect());
        root.append(...thresholds(o.kind === "gpu" ? "gpu.temp" : o.kind === "ram" ? "ram.pct" : "cpu.temp"));
        break;
      case "chart": {
        const sel = new Set(o.metrics || ["cpu.load", "gpu.load"]);
        const box = h("div.ed-checks");
        for (const [k, label] of metricOptions((k) => !M.def(k).fmt)) {
          const i = h("input", { type: "checkbox" });
          i.checked = sel.has(k);
          i.addEventListener("change", () => {
            if (i.checked) { if (sel.size >= 4) { i.checked = false; env.toast("4 courbes maximum"); return; } sel.add(k); } else sel.delete(k);
            o.metrics = [...sel];
            change();
          });
          box.appendChild(h("label", null, i, label.replace(/ \(.*\)$/, "")));
        }
        root.appendChild(h("h3", { text: "Courbes (4 max)" }));
        root.appendChild(box);
        root.appendChild(field("Fenêtre", select([["60", "1 minute"], ["120", "2 minutes"], ["300", "5 minutes"], ["900", "15 minutes"]], String(o.window || 120),
          (v) => { o.window = Number(v); change(); })));
        root.appendChild(h("p.ed-help.muted", { text: "L'historique serveur couvre la durée choisie dans les réglages (5 min par défaut)." }));
        if ([...sel].some((k) => /^(gpu|vram)\./.test(k))) root.appendChild(gpuSelect());
        break;
      }
      case "clock":
        root.appendChild(check("Afficher les secondes", o.seconds, (v) => { o.seconds = v; change(); }));
        root.appendChild(check("Afficher la date", o.date !== false, (v) => { o.date = v; change(); }));
        break;
      case "htop":
        root.appendChild(h("div.ed-row2", null,
          field("Nombre (X)", number(o.count || 8, (v) => { o.count = Math.max(1, Math.min(30, v || 8)); change(); }, { min: 1, max: 30 })),
          field("Tri", select([["cpu", "CPU %"], ["ram", "RAM"], ["disk", "Disque"]], o.sortBy || "cpu", (v) => { o.sortBy = v; change(); }))));
        root.appendChild(h("p.ed-help.muted", { text: "Rafraîchi toutes les 2,5 s, uniquement quand ce widget est affiché." }));
        break;
      case "obs":
        root.appendChild(check("Boutons des scènes", o.showScenes !== false, (v) => { o.showScenes = v; change(); }));
        root.appendChild(check("Boutons live / enregistrement / replay", o.showControls !== false, (v) => { o.showControls = v; change(); }));
        root.appendChild(h("p.ed-help.muted", { text: "Configurez la connexion avec le bouton « OBS » en haut de l'éditeur." }));
        break;
      case "mixer": {
        root.appendChild(check("Choix de la sortie audio (casque, enceintes…)", o.showOutput !== false, (v) => { o.showOutput = v; change(); }));
        root.appendChild(check("Uniquement les applis qui jouent du son", !!o.activeOnly, (v) => { o.activeOnly = v; change(); }));
        root.appendChild(check("Inclure les sons système", !!o.showSystem, (v) => { o.showSystem = v; change(); }));
        root.appendChild(field("Applications (optionnel)", text((o.apps || []).join(", "), (v) => {
          const list = v.split(",").map((x) => x.trim()).filter(Boolean).slice(0, 12);
          if (list.length) o.apps = list; else delete o.apps;
          change();
        }, { maxlength: 300, placeholder: "ex. Discord, Spotify, zen (vide = toutes)" })));
        root.appendChild(h("p.ed-help.muted", { text: "Noms d'exécutables sans .exe. Vide : toutes les applis qui ont du son, sur toutes les sorties." }));
        break;
      }
      case "cores":
        root.appendChild(check("Afficher le pourcentage sous chaque barre", o.numbers !== false, (v) => { o.numbers = v; change(); }));
        root.append(...thresholds("cpu.load"));
        break;
      case "selfmon":
        root.appendChild(check("Afficher les modules (avec interrupteurs)", o.showModules !== false, (v) => { o.showModules = v; change(); }));
        break;
      case "media":
        root.appendChild(check("Afficher le volume", o.showVolume !== false, (v) => { o.showVolume = v; change(); }));
        break;
      case "discord":
        root.appendChild(check("Afficher les participants (qui parle)", o.showMembers !== false, (v) => { o.showMembers = v; change(); }));
        root.appendChild(check("Boutons micro / casque", o.showControls !== false, (v) => { o.showControls = v; change(); }));
        root.appendChild(h("p.ed-help.muted", { text: "Nécessite la configuration Discord (bouton « Discord » en haut de l'éditeur)." }));
        break;
      case "button":
        renderButton(root, o, env, change);
        break;
    }

    root.appendChild(h("div.ed-props-actions", null,
      h("button", { type: "button", text: "Dupliquer", onclick: env.onDuplicate }),
      h("button.danger", { type: "button", text: "Supprimer", onclick: env.onDelete })));
  }

  // ---------------------------------------------------------------- bouton
  function renderButton(root, o, env, change) {
    root.appendChild(field("Libellé", text(o.label, (v) => { setOpt(o, "label", v); change(); }, { maxlength: 40 })));
    const iconBtn = h("button.ed-icon-btn", { type: "button" }, Icons.el(o.icon || "zap", 22), h("span", { text: o.icon || "zap" }), h("span.muted", { text: "— changer" }));
    iconBtn.addEventListener("click", () => env.pickIcon(o.icon, (name) => { o.icon = name; change(true); }));
    root.appendChild(field("Icône", iconBtn));
    const color = h("input", { type: "color", value: o.color || "#4f8cff" });
    const colorText = h("input", { value: o.color || "", placeholder: "couleur du thème", maxlength: 7 });
    color.addEventListener("input", () => { colorText.value = color.value; o.color = color.value; change(); });
    colorText.addEventListener("change", () => {
      const v = colorText.value.trim();
      if (/^#[0-9a-fA-F]{6}$/.test(v)) { o.color = v; color.value = v; } else { delete o.color; colorText.value = ""; }
      change();
    });
    root.appendChild(field("Couleur", h("div.ed-color", null, color, colorText)));

    root.appendChild(h("h3", { text: "Action" }));
    if (!o.action) o.action = { kind: "audio.mic_toggle" };
    actionEditor(root, o, "action", env, change, true);
  }

  /** Valeurs par défaut quand on choisit un type d'action. */
  function newAction(kind) {
    const a = { kind };
    if (kind === "keyboard.hotkey") a.keys = ["ctrl", "shift", "f13"];
    if (kind === "audio.app_mute" || kind === "audio.app_volume") a.process = "Discord.exe";
    if (kind === "audio.master_volume" || kind === "audio.app_volume") a.delta = 5;
    if (kind === "media.seek") a.delta_s = 10;
    if (kind === "ui.switch_theme") a.theme = "next";
    if (kind === "macro") a.steps = [{ kind: "keyboard.hotkey", keys: ["ctrl", "shift", "f13"] }, { delay_ms: 200 }, { kind: "audio.mic_toggle" }];
    return a;
  }

  /**
   * Sélecteur de type + réglages d'une action. holder[key] est l'action (objet muté).
   * topLevel = false pour une étape de macro (ni macro imbriquée, ni action d'interface).
   */
  function actionEditor(root, holder, key, env, change, topLevel) {
    const a = holder[key];
    const all = env.meta.action_kinds || Object.keys(ACTION_LABELS);
    const kinds = all.filter((k) => topLevel || (k !== "macro" && !k.startsWith("ui."))).map((k) => [k, ACTION_LABELS[k] || k]);
    root.appendChild(field(topLevel ? "Type d'action" : "Action", select(kinds, a.kind, (v) => { holder[key] = newAction(v); change(true); })));
    actionParams(root, a, env, change);
  }

  /** Constructeur de macro : étapes (actions / pauses) à ajouter, supprimer et réordonner. */
  function macroEditor(root, a, env, change) {
    const steps = (a.steps = a.steps || []);
    const list = h("div.ed-steps");
    steps.forEach((step, i) => {
      const box = h("div.ed-step");
      const move = (d) => {
        const j = i + d;
        if (j < 0 || j >= steps.length) return;
        [steps[i], steps[j]] = [steps[j], steps[i]];
        change(true);
      };
      box.appendChild(h("div.ed-step-head", null,
        h("strong", { text: `${i + 1}. ${step.delay_ms !== undefined ? "Pause" : "Action"}` }), h("span.ed-spacer"),
        h("button", { type: "button", title: "Monter", text: "↑", disabled: i === 0, onclick: () => move(-1) }),
        h("button", { type: "button", title: "Descendre", text: "↓", disabled: i === steps.length - 1, onclick: () => move(1) }),
        h("button.danger", { type: "button", title: "Supprimer l'étape", text: "✕", onclick: () => { steps.splice(i, 1); change(true); } })));
      if (step.delay_ms !== undefined) {
        box.appendChild(field("Durée (ms, 5000 max)", number(step.delay_ms, (v) => { step.delay_ms = Math.max(0, Math.min(5000, Math.round(v ?? 0))); change(); }, { min: 0, max: 5000, step: 50 })));
      } else {
        actionEditor(box, steps, i, env, change, false);
      }
      list.appendChild(box);
    });
    root.appendChild(list);
    const full = steps.length >= 20;
    root.appendChild(h("div.ed-props-actions", null,
      h("button", { type: "button", text: "+ Action", disabled: full, onclick: () => { steps.push(newAction("keyboard.hotkey")); change(true); } }),
      h("button", { type: "button", text: "+ Pause", disabled: full, onclick: () => { steps.push({ delay_ms: 200 }); change(true); } })));
    root.appendChild(h("p.ed-help.muted", { text: "20 étapes maximum, 15 s de pauses au total. Les étapes suivent la même liste blanche que les boutons : aucune saisie de texte." }));
  }

  function actionParams(root, a, env, change) {
    switch (a.kind) {
      case "macro":
        macroEditor(root, a, env, change);
        break;
      case "keyboard.hotkey": {
        const keys = (a.keys || []).map((k) => k.toLowerCase());
        const mods = new Set(keys.filter((k) => MODIFIERS.includes(k)));
        let main = keys.find((k) => !MODIFIERS.includes(k)) || "";
        const update = () => { a.keys = [...MODIFIERS.filter((m) => mods.has(m)), ...(main ? [main] : [])]; change(); };
        const box = h("div.ed-checks");
        for (const m of MODIFIERS) {
          const i = h("input", { type: "checkbox" });
          i.checked = mods.has(m);
          i.addEventListener("change", () => { if (i.checked) mods.add(m); else mods.delete(m); update(); });
          box.appendChild(h("label", null, i, m === "win" ? "Win" : m[0].toUpperCase() + m.slice(1)));
        }
        root.appendChild(box);
        const others = (env.meta.keys || []).filter((k) => !MODIFIERS.includes(k)).sort(keySort);
        root.appendChild(field("Touche", select([["", "(aucune)"]].concat(others.map((k) => [k, keyLabel(k)])), main, (v) => { main = v; update(); })));
        root.appendChild(h("p.ed-help.muted", null, "Liste blanche : lettres et chiffres uniquement avec Ctrl, Alt ou Win. ",
          "F13 à F24 sont idéales : aucun conflit avec les jeux. ",
          "Si un jeu tourne en administrateur, Windows bloque les touches simulées : préférez une action audio/média."));
        break;
      }
      case "obs.scene":
      case "obs.mute_toggle": {
        const key = a.kind === "obs.scene" ? "scene" : "input";
        const st = env.obs ? env.obs() : null;
        const names = (st && (key === "scene" ? st.scenes : st.inputs)) || [];
        const listId = "obs-names-" + key;
        const dl = h("datalist", { id: listId }, names.map((n) => h("option", { value: n })));
        root.appendChild(field(key === "scene" ? "Scène OBS" : "Source audio OBS", text(a[key], (v) => { a[key] = v || undefined; change(); }, { maxlength: 64, list: listId, placeholder: names[0] || "" })));
        root.appendChild(dl);
        const refresh = h("button", { type: "button", text: st && st.connected ? "Actualiser la liste d'OBS" : "Charger la liste depuis OBS" });
        refresh.addEventListener("click", () => env.loadObs && env.loadObs());
        root.appendChild(refresh);
        if (st && !st.connected) root.appendChild(h("p.ed-help.muted", { text: st.enabled ? (st.error || "OBS non connecté") : "Configurez OBS avec le bouton « OBS » en haut." }));
        break;
      }
      case "app.launch": {
        const list = env.meta.launchers || [];
        root.appendChild(field("Application", select([["", list.length ? "(choisir)" : "(aucune : ajoutez-en une)"]].concat(list.map((l) => [l.id, l.name])),
          a.launcher || "", (v) => { a.launcher = v || undefined; change(); })));
        const manage = h("button", { type: "button", text: "Gérer les applications…" });
        manage.addEventListener("click", () => env.openLaunchers && env.openLaunchers((id) => { a.launcher = id; change(true); }));
        root.appendChild(manage);
        root.appendChild(h("p.ed-help.muted", { text: "La liste reste sur ce PC : le téléphone envoie seulement « lancer telle appli »." }));
        break;
      }
      case "audio.app_mute":
      case "audio.app_volume":
        root.appendChild(field("Exécutable (ex. Discord.exe)", text(a.process, (v) => { a.process = v; change(); }, { maxlength: 64 })));
        if (a.kind === "audio.app_volume") volumeFields(root, a, change);
        break;
      case "audio.master_volume":
        volumeFields(root, a, change);
        break;
      case "media.seek":
        root.appendChild(field("Décalage (secondes, négatif = reculer)", number(a.delta_s ?? 10, (v) => { a.delta_s = v ?? 10; change(); }, { min: -600, max: 600 })));
        break;
      case "ui.switch_theme":
        root.appendChild(field("Thème", select([["next", "Thème suivant"]].concat(Object.entries(THEME_LABELS)), a.theme || "next", (v) => { a.theme = v; change(); })));
        break;
      case "ui.switch_template":
        root.appendChild(field("Profil", select(env.templates.map((t) => [t.id, t.name]), a.template || "", (v) => { a.template = v; change(); })));
        break;
    }
  }

  function volumeFields(root, a, change) {
    const mode = a.level !== undefined ? "level" : "delta";
    root.appendChild(h("div.ed-row2", null,
      field("Mode", select([["delta", "Ajuster (±)"], ["level", "Fixer (%)"]], mode, (v) => {
        const val = a.level ?? a.delta ?? 5;
        delete a.level; delete a.delta;
        a[v] = v === "level" ? Math.max(0, val) : val;
        change(true);
      })),
      field(mode === "level" ? "Niveau %" : "Pas (%)", number(a[mode] ?? 5, (v) => { a[mode] = v ?? 0; change(); }, { min: mode === "level" ? 0 : -100, max: 100 }))));
  }

  function keySort(a, b) {
    const rank = (k) => (/^f\d+$/.test(k) ? 0 : /^[a-z]$/.test(k) ? 1 : /^\d$/.test(k) ? 2 : k.startsWith("media") || k.startsWith("volume") ? 4 : 3);
    const r = rank(a) - rank(b);
    if (r) return r;
    const na = parseInt(a.slice(1), 10), nb = parseInt(b.slice(1), 10);
    return /^f\d+$/.test(a) && /^f\d+$/.test(b) ? na - nb : a.localeCompare(b);
  }
  function keyLabel(k) { return /^[a-z]$/.test(k) ? k.toUpperCase() : /^f\d+$/.test(k) ? k.toUpperCase() : k; }

  global.EditorProps = { render, TYPE_INFO };
})(window);
