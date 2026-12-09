/* PulseDeck — widgets du dashboard.
 * Chaque fabrique renvoie { el, topics, onData(topic, data), onTheme?(colors), destroy?() }.
 * Seuls les topics des widgets affichés sont abonnés : un widget absent ne coûte rien au PC. */
(function (global) {
  "use strict";
  const { h, s, setText } = global.Dom;
  const M = global.Metrics;

  function shell(w, title) {
    const titleEl = h("div.w-title", { text: title || "" });
    const subEl = h("div.w-sub", { hidden: true });
    const body = h("div.w-body");
    const el = h("section.w", { "aria-label": title || w.type }, titleEl, subEl, body);
    if (compactObserver) compactObserver.observe(el);
    return { el, body, titleEl, subEl };
  }

  /** Case trop basse pour empiler titre, sous-titre et valeur : la valeur passe à droite du titre
   *  (sinon elle serait rognée, voire invisible). Un seul observateur pour tous les widgets. */
  const compactObserver = "ResizeObserver" in global ? new ResizeObserver((entries) => {
    for (const e of entries) {
      const el = e.target;
      if (!el.querySelector(".w-body > .big")) { el.classList.remove("compact"); continue; }
      el.classList.toggle("compact", e.contentRect.height < 64);
    }
  }) : null;

  /** Sous-titre « composant mesuré » (option subtitle : auto / none / texte libre). */
  const subtitle = (subEl, o, key) => global.WidgetStyle.subtitle(subEl, o, key);

  /** Le topic « fps » ne transporte rien : il signale au PC qu'un écran affiche des FPS
   *  (sinon le module PresentMon, coûteux, reste arrêté). */
  const withFps = (keys) => M.topicsFor(keys);

  function setState(el, state) {
    el.classList.toggle("state-warn", state === "warn");
    el.classList.toggle("state-crit", state === "crit");
  }

  // ------------------------------------------------------------------ jauge
  const ARC = 0.75, R = 48, C = 2 * Math.PI * R;
  function gauge(w) {
    const o = w.options || {};
    const key = o.metric || "cpu.load";
    const d = M.def(key);
    const min = o.min ?? d.min ?? 0, max = o.max ?? d.max ?? 100;
    const { el, body, subEl } = shell(w, o.label || d.label);
    const updSub = subtitle(subEl, o, key);
    const track = s("circle", { class: "track", cx: 60, cy: 60, r: R, fill: "none", "stroke-width": 9, "stroke-linecap": "round",
      "stroke-dasharray": `${C * ARC} ${C}`, transform: "rotate(135 60 60)" });
    const bar = s("circle", { class: "bar", cx: 60, cy: 60, r: R, fill: "none", "stroke-width": 9, "stroke-linecap": "round",
      "stroke-dasharray": `0 ${C}`, transform: "rotate(135 60 60)" });
    const val = s("text", { class: "g-value alert-value", x: 60, y: 64, "text-anchor": "middle" }, "--");
    const unit = s("text", { class: "g-unit", x: 60, y: 82, "text-anchor": "middle" }, o.unit || d.unit || "");
    const sub = s("text", { class: "g-sub", x: 60, y: 112, "text-anchor": "middle" }, d.long || "");
    body.appendChild(h("div.gauge", null, s("svg", { viewBox: "0 0 120 120", role: "img", "aria-label": d.long || key }, track, bar, val, unit, sub)));
    return {
      el, topics: withFps([key]),
      onData(topic, f) {
        const v = M.value(f, key, o.gpu);
        setText(val, M.format(v, key));
        const frac = v === null ? 0 : Math.max(0, Math.min(1, (v - min) / (max - min || 1)));
        bar.setAttribute("stroke-dasharray", `${C * ARC * frac} ${C}`);
        setState(el, M.state(v, key, o));
        updSub(f);
      },
    };
  }

  // ---------------------------------------------------------- valeur simple
  function value(w) {
    const o = w.options || {};
    const key = o.metric || "cpu.load";
    const d = M.def(key);
    const { el, body, subEl } = shell(w, o.label || d.long);
    const updSub = subtitle(subEl, o, key);
    const num = h("span.num.alert-value", { text: "--" });
    body.appendChild(h("div.big", null, num, h("span.unit", { text: o.unit || d.unit || "" })));
    return {
      el, topics: withFps([key]),
      onData(topic, f) {
        const v = M.value(f, key, o.gpu);
        setText(num, M.format(v, key, o.digits));
        setState(el, M.state(v, key, o));
        updSub(f);
      },
    };
  }

  // ------------------------------------------------------------------ cartes
  function row(label) {
    const fill = h("i");
    const v = h("span.v", { text: "--" });
    const r = h("div.row", null, h("span.k", { text: label }), h("div.meter", null, fill), v);
    return {
      r,
      set(text, frac, state) {
        setText(v, text);
        fill.style.width = frac === null || frac === undefined ? "0%" : `${Math.max(0, Math.min(1, frac)) * 100}%`;
        r.classList.toggle("state-warn", state === "warn");
        r.classList.toggle("state-crit", state === "crit");
      },
    };
  }
  const fmt = (v, unit, digits) => (v === null || v === undefined ? "--" : `${v.toLocaleString("fr-FR", { maximumFractionDigits: digits ?? 0, minimumFractionDigits: digits ?? 0 })} ${unit}`);

  function card(w) {
    const o = w.options || {};
    const kind = o.kind || "cpu";
    const titles = { cpu: "Processeur", gpu: "Carte graphique", ram: "Mémoire" };
    const { el, body } = shell(w, o.label || titles[kind]);
    const name = h("div.card-name", { text: "" });
    const rows = h("div.rows");
    if (o.subtitle === "none") name.hidden = true;
    else if (o.subtitle && o.subtitle !== "auto") { name.textContent = o.subtitle; }
    const customName = !!(o.subtitle && o.subtitle !== "auto");
    const setName = (t) => { if (!customName) setText(name, t); };
    body.appendChild(name);
    body.appendChild(rows);
    const R = {};
    const add = (k, label) => { R[k] = row(label); rows.appendChild(R[k].r); };
    if (kind === "cpu") { add("load", "Charge"); add("temp", "Temp"); add("clock", "Fréq"); add("power", "Conso"); }
    else if (kind === "gpu") { add("load", "Charge"); add("temp", "Temp"); add("vram", "VRAM"); add("clock", "Fréq"); add("power", "Conso"); add("fan", "Ventilo"); }
    else { add("pct", "Utilisée"); add("used", "Go"); add("speed", "Vitesse"); }

    return {
      el, topics: ["sensors"],
      onData(topic, f) {
        if (kind === "cpu" && f.cpu) {
          const c = f.cpu;
          setName(c.name ? `${c.name} · ${c.cores}C/${c.threads}T` : "");
          R.load.set(fmt(c.load, "%"), c.load / 100, M.state(c.load, "cpu.load", o));
          R.temp.set(fmt(c.temp, "°C"), c.temp / 100, M.state(c.temp, "cpu.temp", o));
          R.clock.set(fmt(c.clock_mhz, "MHz"), null);
          R.power.set(fmt(c.power_w, "W"), null);
          setState(el, worst([M.state(c.temp, "cpu.temp", o), M.state(c.load, "cpu.load", o)]));
        } else if (kind === "gpu") {
          const g = M.gpuOf(f, o.gpu);
          if (!g) { setName("Aucun GPU détecté"); return; }
          setName(g.name + (g.integrated ? " · intégré" : ""));
          R.load.set(fmt(g.load, "%"), g.load / 100, M.state(g.load, "gpu.load", o));
          R.temp.set(fmt(g.temp, "°C"), g.temp / 100, M.state(g.temp, "gpu.temp", o));
          const vt = g.vram_total_mb, vu = g.vram_used_mb;
          R.vram.set(vu === null ? "--" : `${(vu / 1024).toFixed(1)}/${(vt / 1024).toFixed(0)} Go`, vt ? vu / vt : null, M.state(g.vram_pct, "vram.pct", o));
          R.clock.set(fmt(g.clock_mhz, "MHz"), null);
          R.power.set(fmt(g.power_w, "W"), null);
          // % si la source le donne, sinon tours/minute (0 = ventilateurs arrêtés au repos)
          if (g.fan_pct == null && g.fan_rpm != null) R.fan.set(fmt(g.fan_rpm, "tr/min"), Math.min(1, g.fan_rpm / 3500));
          else R.fan.set(fmt(g.fan_pct, "%"), g.fan_pct == null ? null : g.fan_pct / 100);
          setState(el, worst([M.state(g.temp, "gpu.temp", o), M.state(g.vram_pct, "vram.pct", o)]));
        } else if (kind === "ram" && f.ram) {
          const r = f.ram;
          R.pct.set(fmt(r.pct, "%"), r.pct / 100, M.state(r.pct, "ram.pct", o));
          R.used.set(r.used_gb === null ? "--" : `${r.used_gb.toFixed(1)}/${r.total_gb.toFixed(0)} Go`, r.total_gb ? r.used_gb / r.total_gb : null);
          R.speed.set(fmt(r.speed_mts, "MT/s"), null);
          setName(r.speed_mts ? `${Math.round(r.total_gb)} Go @ ${r.speed_mts} MT/s` : "");
          setState(el, M.state(r.pct, "ram.pct", o));
        }
      },
    };
  }

  function worst(states) { return states.includes("crit") ? "crit" : states.includes("warn") ? "warn" : ""; }

  // ------------------------------------------------------------------ courbe
  const SERIES_COLORS = ["c1", "c2", "c3", "c4"];
  function chart(w) {
    const o = w.options || {};
    const keys = (o.metrics && o.metrics.length ? o.metrics : ["cpu.load", "gpu.load"]).slice(0, 4);
    const { el, body, subEl } = shell(w, o.label || "Historique");
    // Sous-titre : composant de la 1re courbe si toutes concernent le même (ex. CPU), sinon rien en auto
    const sameFamily = keys.every((k) => k.split(".")[0] === keys[0].split(".")[0]);
    const updSub = subtitle(subEl, o, sameFamily ? keys[0] : null);
    const canvas = h("canvas", { role: "img", "aria-label": o.label || "Historique" });
    const legendValues = {};
    const legend = h("div.legend", null, keys.map((k, i) => {
      const b = h("b", { text: "--" });
      legendValues[k] = b;
      return h("span", null, h("i", { dataset: { c: SERIES_COLORS[i] } }), M.def(k).long || k, " ", b);
    }));
    body.appendChild(h("div.chart", null, canvas));
    body.appendChild(legend);
    const allPct = keys.every((k) => M.def(k).max === 100);
    const lc = new global.LineChart(canvas, {
      window: o.window || 120,
      series: keys.map((k, i) => ({ key: k, color: SERIES_COLORS[i] })),
      min: 0, max: allPct ? 100 : undefined,
    });
    return {
      el, topics: withFps(keys).concat("history"),
      onData(topic, d) {
        if (topic === "history") {
          for (const k of keys) {
            const hk = M.def(k).history;
            if (hk && d.series && d.series[hk]) lc.seed(k, d.series[hk]);
          }
          lc.draw();
          return;
        }
        const vals = {};
        for (const k of keys) {
          vals[k] = M.value(d, k, o.gpu);
          setText(legendValues[k], vals[k] === null ? "--" : `${M.format(vals[k], k)}${M.def(k).unit === "%" ? "%" : ""}`);
        }
        lc.push(vals);
        updSub(d);
      },
      onTheme(colors) {
        // La couleur d'accent propre au widget (option « color ») remplace la 1re couleur du thème
        const own = el.isConnected ? getComputedStyle(el).getPropertyValue("--c1").trim() : "";
        const merged = Object.assign({}, colors, own ? { c1: own } : {});
        lc.setColors(merged);
        legend.querySelectorAll("i").forEach((i) => { i.style.background = merged[i.dataset.c]; });
      },
      destroy() { lc.destroy(); },
    };
  }

  // ----------------------------------------------------------------- horloge
  function clock(w) {
    const o = w.options || {};
    const { el, body } = shell(w, o.label || "");
    if (!o.label) el.querySelector(".w-title").hidden = true;
    const time = h("div.clock-time.num", { text: "--:--" });
    const date = h("div.clock-date", { text: "" });
    body.appendChild(time);
    if (o.date !== false) body.appendChild(date);
    body.style.alignItems = "center";
    return {
      el, topics: ["clock"],
      onData(topic, d) {
        const t = new Date(d.epoch_ms);
        setText(time, t.toLocaleTimeString("fr-FR", o.seconds ? undefined : { hour: "2-digit", minute: "2-digit" }));
        setText(date, t.toLocaleDateString("fr-FR", { weekday: "long", day: "numeric", month: "long" }));
      },
    };
  }

  // --------------------------------------------------------------------- FPS
  function fps(w) {
    const o = w.options || {};
    const { el, body, subEl } = shell(w, o.label || "FPS");
    const updSub = subtitle(subEl, o, "fps.avg");
    const main = h("span.num", { text: "--" });
    const low = h("b", { text: "--" });
    const src = h("div.sub", { text: "" });
    body.appendChild(h("div.fps-main", null, main));
    body.appendChild(h("div.fps-low", null, "1 % low ", low));
    body.appendChild(src);
    body.style.alignItems = "center";
    return {
      el, topics: ["sensors", "fps"],
      onData(topic, f) {
        if (topic !== "sensors") return;
        const p = f.fps || {};
        setText(main, p.avg == null ? "--" : Math.round(p.avg));
        setText(low, p.low1 == null ? "--" : Math.round(p.low1));
        setText(src, p.src ? `via ${p.src}` : "module FPS inactif");
        updSub(f);
      },
    };
  }

  // -------------------------------------------------------------------- htop
  const HTOP_COLS = [
    { key: "cpu", label: "CPU", fmt: (x) => `${x.cpu.toFixed(1)}%` },
    { key: "ram", label: "RAM", fmt: (x) => (x.ram_mb >= 1024 ? `${(x.ram_mb / 1024).toFixed(1)} Go` : `${Math.round(x.ram_mb)} Mo`) },
    { key: "disk", label: "Disque", fmt: (x) => (x.disk_kbps >= 1024 ? `${(x.disk_kbps / 1024).toFixed(1)} Mo/s` : `${Math.round(x.disk_kbps)} Ko/s`) },
  ];
  const SORT = { cpu: (x) => x.cpu, ram: (x) => x.ram_mb, disk: (x) => x.disk_kbps };
  function htop(w) {
    const o = w.options || {};
    let sortBy = SORT[o.sortBy] ? o.sortBy : "cpu";
    const count = Math.max(1, Math.min(30, o.count || 8));
    const { el, body } = shell(w, o.label || "Applications");
    const ths = {};
    const thead = h("tr", null, h("th", { text: "Nom", style: { width: "46%" } }),
      HTOP_COLS.map((c) => (ths[c.key] = h("th", { text: c.label, onclick: () => { sortBy = c.key; render(); } }))));
    const tbody = h("tbody");
    body.appendChild(h("div.scroll", null, h("table.table", null, h("thead", null, thead), tbody)));
    body.style.justifyContent = "flex-start";
    let last = null;
    function render() {
      for (const c of HTOP_COLS) ths[c.key].classList.toggle("sorted", c.key === sortBy);
      if (!last) return;
      const items = last.items.slice().sort((a, b) => SORT[sortBy](b) - SORT[sortBy](a)).slice(0, count);
      const rows = items.map((x) => h("tr", null,
        h("td", null, x.name.replace(/\.exe$/i, ""), x.count > 1 ? h("span.cnt", { text: `×${x.count}` }) : null),
        HTOP_COLS.map((c) => h("td", { text: c.fmt(x) }))));
      tbody.replaceChildren(...rows);
    }
    render();
    return { el, topics: ["htop"], onData(topic, d) { last = d; render(); } };
  }

  // ---------------------------------------------------------- auto-monitoring
  function selfmon(w, ctx) {
    const o = w.options || {};
    const { el, body } = shell(w, o.label || "PulseDeck · consommation");
    body.style.justifyContent = "flex-start";
    const kv = {};
    const kpi = (k, label) => h("div.kpi", null, h("div.k", { text: label }), (kv[k] = h("div.v", { text: "--" })));
    body.appendChild(h("div.kpis", null, kpi("cpu", "CPU"), kpi("ram", "RAM privée"), kpi("ws", "Working set"),
      kpi("threads", "Threads"), kpi("clients", "Écrans"), kpi("rate", "Débit")));
    const tbody = h("tbody");
    if (o.showModules !== false) {
      body.appendChild(h("div.scroll", null, h("table.table", null,
        h("thead", null, h("tr", null, h("th", { text: "Module", style: { width: "34%" } }), h("th", { text: "ms moy." }),
          h("th", { text: "Exéc." }), h("th", { text: "État", style: { width: "34%", textAlign: "left" } }), h("th", { text: "ON" }))),
        tbody)));
    }
    const switches = {};
    return {
      el, topics: ["selfmon"],
      onData(topic, d) {
        setText(kv.cpu, `${d.cpu_pct.toFixed(2)} %`);
        setText(kv.ram, `${d.private_mb} Mo`);
        setText(kv.ws, `${d.working_set_mb} Mo`);
        setText(kv.threads, d.threads);
        setText(kv.clients, d.websocket.clients);
        setText(kv.rate, `${d.websocket.kb_per_s} Ko/s`);
        if (o.showModules === false) return;
        const rows = d.modules.map((m) => {
          let sw = switches[m.name];
          if (!sw) {
            sw = h("input.switch", { type: "checkbox", "aria-label": `Activer ${m.label}` });
            sw.addEventListener("change", () => ctx.toggleModule(m.name, sw.checked, sw));
            switches[m.name] = sw;
          }
          if (document.activeElement !== sw) sw.checked = m.enabled;
          return h("tr", null,
            h("td", null, h("span", { class: `mod-status ${m.status}` }), m.parent ? `↳ ${m.label}` : m.label),
            h("td", { text: m.cost.avg_ms.toFixed(2) }),
            h("td", { text: m.cost.runs }),
            h("td.detail", { text: m.detail || m.source || m.status, title: m.detail || "" }),
            h("td", null, sw));
        });
        tbody.replaceChildren(...rows);
      },
    };
  }

  function unknown(w) {
    const { el, body } = shell(w, w.type);
    body.appendChild(h("div.sub", { text: `Widget « ${w.type} » disponible dans une prochaine version` }));
    return { el, topics: [], onData() {} };
  }

  // ------------------------------------------------------- charge par cœur
  function cores(w) {
    const o = w.options || {};
    const { el, body, subEl } = shell(w, o.label || "Cœurs CPU");
    const updSub = subtitle(subEl, o, "cpu.load");
    const grid = h("div.cores");
    body.appendChild(grid);
    let bars = [];
    return {
      el, topics: ["sensors", "cores"],
      onData(topic, f) {
        const loads = (f.cores && f.cores.load) || [];
        if (bars.length !== loads.length) {
          grid.replaceChildren();
          grid.style.setProperty("--n", loads.length);
          bars = loads.map((_, i) => {
            const fill = h("i");
            const cell = h("div.core", { title: `Cœur ${i}` }, h("div.core-bar", null, fill), o.numbers === false ? null : h("span.num", { text: "" }));
            grid.appendChild(cell);
            return { cell, fill, num: cell.querySelector(".num") };
          });
        }
        loads.forEach((v, i) => {
          const b = bars[i];
          b.fill.style.height = `${Math.max(0, Math.min(100, v))}%`;
          if (b.num) setText(b.num, String(Math.round(v)));
          const st = M.state(v, "cpu.load", o);
          b.cell.classList.toggle("state-warn", st === "warn");
          b.cell.classList.toggle("state-crit", st === "crit");
        });
        updSub(f);
      },
    };
  }

  global.Widgets = { gauge, value, card, chart, clock, fps, htop, selfmon, cores, unknown };
})(window);
