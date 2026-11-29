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
    "vram.pct":  { ...pct, label: "VRAM", long: "VRAM utilisée", thresholds: { warn: 85, crit: 95 }, history: "vram.pct", get: (f, g) => g && g.vram_pct },
    "vram.used": { unit: "Go", label: "VRAM", long: "VRAM utilisée", get: (f, g) => g && g.vram_used_mb != null ? g.vram_used_mb / 1024 : null },
    "ram.pct":   { ...pct, label: "RAM", long: "RAM utilisée", thresholds: { warn: 80, crit: 90 }, history: "ram.pct", get: (f) => f.ram && f.ram.pct },
    "ram.used":  { unit: "Go", label: "RAM", long: "RAM utilisée", get: (f) => f.ram && f.ram.used_gb },
    "fps.avg":   { unit: "FPS", min: 0, max: 240, label: "FPS", long: "Images/s", history: "fps", get: (f) => f.fps && f.fps.avg },
    "fps.low1":  { unit: "FPS", min: 0, max: 240, label: "1% low", long: "FPS 1 % low", get: (f) => f.fps && f.fps.low1 },
  };

  function def(key) { return METRICS[key] || { label: key, unit: "", get: () => null }; }

  function value(frame, key, gpuId) {
    if (!frame) return null;
    const d = METRICS[key];
    if (!d) return null;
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
    const n = digits !== undefined ? digits : d.unit === "Go" ? 1 : 0;
    return v.toLocaleString("fr-FR", { minimumFractionDigits: n, maximumFractionDigits: n });
  }

  global.Metrics = { METRICS, def, value, state, format, gpuOf };
})(window);
