/* PulseDeck — catalogue des métriques, extraction depuis le topic "sensors", seuils d'alerte. */
(function (global) {
  "use strict";

  function gpuOf(frame, gpuId) {
    if (!frame || !frame.gpus || !frame.gpus.length) return null;
    const id = gpuId && gpuId !== "auto" ? gpuId : frame.gpu;
    return frame.gpus.find((g) => g.id === id) || frame.gpus[0];
  }

  const pct = { unit: "%", min: 0, max: 100 };
  const temp = { unit: "°C", min: 0, max: 100, thresholds: { warn: 75, crit: 85 } };

  /** key -> définition. history = nom de la série côté serveur. */
  const METRICS = {
    "cpu.load":  { ...pct, label: "CPU", long: "Charge CPU", thresholds: { warn: 85, crit: 95 }, history: "cpu.load", get: (f) => f.cpu && f.cpu.load },
    "cpu.temp":  { ...temp, label: "CPU", long: "Température CPU", history: "cpu.temp", get: (f) => f.cpu && f.cpu.temp },
    "cpu.clock": { unit: "MHz", label: "CPU", long: "Fréquence CPU", get: (f) => f.cpu && f.cpu.clock_mhz },
    "cpu.power": { unit: "W", label: "CPU", long: "Conso CPU", get: (f) => f.cpu && f.cpu.power_w },
    "gpu.load":  { ...pct, label: "GPU", long: "Charge GPU", thresholds: { warn: 90, crit: 98 }, history: "gpu.load", get: (f, g) => g && g.load },
    "gpu.temp":  { ...temp, label: "GPU", long: "Température GPU", history: "gpu.temp", get: (f, g) => g && g.temp },
    "gpu.clock": { unit: "MHz", label: "GPU", long: "Fréquence GPU", get: (f, g) => g && g.clock_mhz },
    "gpu.power": { unit: "W", label: "GPU", long: "Conso GPU", get: (f, g) => g && g.power_w },
    "gpu.fan":   { ...pct, label: "Ventilo", long: "Ventilateur GPU", get: (f, g) => g && g.fan_pct },
    "gpu.fan_rpm": { unit: "tr/min", min: 0, max: 3500, label: "Ventilo", long: "Ventilateur GPU (tr/min)", get: (f, g) => g && g.fan_rpm },
    "vram.pct":  { ...pct, label: "VRAM", long: "VRAM utilisée", thresholds: { warn: 85, crit: 95 }, history: "vram.pct", get: (f, g) => g && g.vram_pct },
    "vram.used": { unit: "Go", label: "VRAM", long: "VRAM utilisée", get: (f, g) => g && g.vram_used_mb != null ? g.vram_used_mb / 1024 : null },
    "ram.pct":   { ...pct, label: "RAM", long: "RAM utilisée", thresholds: { warn: 80, crit: 90 }, history: "ram.pct", get: (f) => f.ram && f.ram.pct },
    "ram.used":  { unit: "Go", label: "RAM", long: "RAM utilisée", get: (f) => f.ram && f.ram.used_gb },
    "fps.avg":   { unit: "FPS", min: 0, max: 240, label: "FPS", long: "Images/s", history: "fps", get: (f) => f.fps && f.fps.avg },
    "fps.low1":  { unit: "FPS", min: 0, max: 240, label: "1% low", long: "FPS 1 % low", get: (f) => f.fps && f.fps.low1 },
    "fps.low01": { unit: "FPS", min: 0, max: 240, label: "0,1% low", long: "FPS 0,1 % low", need: "fps", get: (f) => f.fps && f.fps.low01 },
    "fps.frametime": { unit: "ms", min: 0, max: 50, label: "Frametime", long: "Temps de frame", digits: 1, need: "fps", get: (f) => f.fps && f.fps.frametime_ms },
    "gpu.memclock": { unit: "MHz", label: "VRAM", long: "Fréquence mémoire GPU", get: (f, g) => g && g.mem_clock_mhz },
    "ram.speed": { unit: "MT/s", label: "RAM", long: "Vitesse RAM", get: (f) => f.ram && f.ram.speed_mts },
    // Réseau / disques / système : lus sur le PC uniquement si un écran les affiche (topic « need »)
    "net.down":  { unit: "Mo/s", min: 0, label: "Réception", long: "Débit descendant", need: "net", history: "net.down", digits: "auto", get: (f) => f.net && f.net.down_bps != null ? f.net.down_bps / 1048576 : null },
    "net.up":    { unit: "Mo/s", min: 0, label: "Envoi", long: "Débit montant", need: "net", history: "net.up", digits: "auto", get: (f) => f.net && f.net.up_bps != null ? f.net.up_bps / 1048576 : null },
    "net.ping":  { unit: "ms", min: 0, max: 200, label: "Ping", long: "Ping", need: "net", thresholds: { warn: 60, crit: 120 }, get: (f) => f.net && f.net.ping_ms },
    "disk.read": { unit: "Mo/s", min: 0, label: "Lecture", long: "Lecture disques", need: "disk", digits: "auto", get: (f) => f.disk && f.disk.read_bps != null ? f.disk.read_bps / 1048576 : null },
    "disk.write": { unit: "Mo/s", min: 0, label: "Écriture", long: "Écriture disques", need: "disk", digits: "auto", get: (f) => f.disk && f.disk.write_bps != null ? f.disk.write_bps / 1048576 : null },
    "disk.active": { ...pct, label: "Disques", long: "Activité disques", need: "disk", history: "disk.active", get: (f) => f.disk && f.disk.active },
    "sys.uptime": { unit: "", label: "Uptime", long: "Allumé depuis", need: "sys", fmt: fmtDuration, get: (f) => f.sys && f.sys.uptime_s },
    "sys.battery": { ...pct, label: "Batterie", long: "Batterie du PC", need: "sys", thresholds: null, get: (f) => f.sys && f.sys.battery },
    "sys.processes": { unit: "", label: "Processus", long: "Nombre de processus", need: "sys", get: (f) => f.sys && f.sys.processes },
    "sys.threads": { unit: "", label: "Threads", long: "Nombre de threads", need: "sys", get: (f) => f.sys && f.sys.threads },
    "phone.battery": { ...pct, label: "Batterie", long: "Batterie de cet écran (téléphone)", local: true, get: () => phoneBattery() },
  };

  function fmtDuration(s) {
    if (s == null) return "--";
    const d = Math.floor(s / 86400), hh = Math.floor((s % 86400) / 3600), mm = Math.floor((s % 3600) / 60);
    return d > 0 ? `${d} j ${hh} h` : hh > 0 ? `${hh} h ${String(mm).padStart(2, "0")}` : `${mm} min`;
  }

  // Batterie de l'appareil qui affiche le dashboard (Chrome/Edge/Samsung Internet ; Firefox et Safari ne la donnent pas)
  let battery = null, batteryAsked = false;
  function phoneBattery() {
    if (!batteryAsked) {
      batteryAsked = true;
      if (navigator.getBattery) navigator.getBattery().then((b) => { battery = b; }).catch(() => {});
    }
    return battery ? Math.round(battery.level * 100) : null;
  }

  /** Clés dynamiques : disque par lettre (drive.C.pct / drive.C.free) et lectures HWiNFO (hw:xxxxxxxx). */
  const dynamic = new Map();
  function dyn(key) {
    if (dynamic.has(key)) return dynamic.get(key);
    let d = null, m;
    if ((m = /^drive\.([A-Z])\.(pct|free)$/.exec(key))) {
      const L = m[1];
      const drive = (f) => f.disk && (f.disk.drives || []).find((x) => x.letter === L);
      d = m[2] === "pct"
        ? { ...pct, label: `${L}:`, long: `Disque ${L}: utilisé`, need: "disk", thresholds: { warn: 85, crit: 95 }, get: (f) => { const x = drive(f); return x ? x.pct : null; } }
        : { unit: "Go", label: `${L}:`, long: `Disque ${L}: libre`, need: "disk", get: (f) => { const x = drive(f); return x ? x.free_gb : null; } };
    } else if (/^hw:[0-9a-f]{8}$/.test(key)) {
      const info = hwInfo.get(key) || {};
      d = { unit: info.unit || "", label: info.label || "HWiNFO", long: info.label ? `${info.label} (${info.sensor || "HWiNFO"})` : "Capteur HWiNFO", need: "hw",
        digits: "auto", history: null, get: (f) => (f.hw && f.hw[key] ? f.hw[key].v : null) };
    }
    if (d) dynamic.set(key, d);
    return d;
  }
  const hwInfo = new Map();
  /** L'éditeur ou le flux « sensors » font connaître le libellé et l'unité d'une lecture HWiNFO. */
  function learnHw(list) {
    for (const r of list || []) { hwInfo.set(r.id, r); dynamic.delete(r.id); }
  }

  function def(key) { return METRICS[key] || dyn(key) || { label: key, unit: "", get: () => null }; }

  /** Topics à demander au PC pour ces métriques (marqueurs : fps, net, disk, sys, cores, hw). */
  function topicsFor(keys) {
    const t = new Set(["sensors"]);
    for (const k of keys) {
      const d = def(k);
      if (d.need) t.add(d.need);
      else if (String(k).startsWith("fps.")) t.add("fps");
    }
    return [...t];
  }

  function value(frame, key, gpuId) {
    const d = def(key);
    if (!d || !d.get) return null;
    if (d.local) { const v = d.get(); return typeof v === "number" && isFinite(v) ? v : null; }
    if (!frame) return null;
    if (frame.hw) for (const [id, r] of Object.entries(frame.hw)) if (!hwInfo.has(id)) learnHw([{ id, label: r.label, unit: r.unit, sensor: r.sensor }]);
    const v = d.get(frame, gpuOf(frame, gpuId));
    return typeof v === "number" && isFinite(v) ? v : null;
  }

  /** Seuils : options du widget > défauts de la métrique. Renvoie "", "warn" ou "crit". */
  function state(v, key, options) {
    const th = (options && options.thresholds) || def(key).thresholds;
    if (v === null || v === undefined || !th) return "";
    if (th.crit !== undefined && v >= th.crit) return "crit";
    if (th.warn !== undefined && v >= th.warn) return "warn";
    return "";
  }

  function format(v, key, digits) {
    if (v === null || v === undefined) return "--";
    const d = def(key);
    if (d.fmt) return d.fmt(v);
    let n = digits !== undefined ? digits : d.digits !== undefined ? d.digits : d.unit === "Go" ? 1 : 0;
    if (n === "auto") n = Math.abs(v) < 10 ? 1 : 0;
    return v.toLocaleString("fr-FR", { minimumFractionDigits: n, maximumFractionDigits: n });
  }

  global.Metrics = { METRICS, def, value, state, format, gpuOf, topicsFor, learnHw, fmtDuration };
})(window);
