/* PulseDeck — personnalisation par widget : couleur d'accent, fond, sous-titre (composant mesuré). */
(function (global) {
  "use strict";
  const HEX = /^#[0-9a-fA-F]{6}$/;

  /** Couleur d'accent (jauges, courbes, icônes) et fond propres au widget. */
  function apply(el, o) {
    if (o.color && HEX.test(o.color)) {
      el.style.setProperty("--accent", o.color);
      el.style.setProperty("--c1", o.color);
      el.style.setProperty("--btn", o.color);
    }
    if (o.background && HEX.test(o.background)) el.style.setProperty("--surface", o.background);
  }

  /** Nom court du matériel : « AMD Ryzen 7 9800X3D 8-Core Processor » → « Ryzen 7 9800X3D ». */
  function shortName(name) {
    if (!name) return "";
    return name
      .replace(/\(R\)|\(TM\)|®|™/gi, "")
      .replace(/\b(AMD|NVIDIA|Intel|GeForce|Core|Processor|CPU|Graphics)\b/gi, (m) => (/^(Core)$/i.test(m) ? m : ""))
      .replace(/\b\d+-Core\b/gi, "")
      .replace(/@.*$/, "")
      .replace(/\s{2,}/g, " ")
      .trim() || name;
  }

  /** Texte du sous-titre selon la métrique : CPU, GPU, RAM ou jeu (FPS). */
  function deviceFor(frame, key, gpuId) {
    if (!frame || !key) return "";
    if (key.startsWith("cpu.")) return shortName(frame.cpu && frame.cpu.name);
    if (key.startsWith("gpu.") || key.startsWith("vram.")) {
      const g = global.Metrics.gpuOf(frame, gpuId);
      return g ? shortName(g.name) : "";
    }
    if (key.startsWith("ram.")) {
      const r = frame.ram || {};
      return r.total_gb ? `${Math.round(r.total_gb)} Go${r.speed_mts ? ` · ${r.speed_mts} MT/s` : ""}` : "";
    }
    if (key.startsWith("fps.")) return frame.fps && frame.fps.app ? frame.fps.app.replace(/\.exe$/i, "") : "";
    return "";
  }

  /**
   * Gère l'élément sous-titre d'un widget. options.subtitle : "auto" (défaut) = composant mesuré,
   * "none" = masqué, autre texte = texte libre.
   */
  function subtitle(el, o, key) {
    const mode = o.subtitle === undefined || o.subtitle === null || o.subtitle === "" ? "auto" : o.subtitle;
    if (mode === "none") { el.hidden = true; return () => {}; }
    if (mode !== "auto") { el.textContent = mode; return () => {}; }
    return (frame) => {
      const t = deviceFor(frame, key, o.gpu);
      if (el.textContent !== t) el.textContent = t;
      el.hidden = !t;
    };
  }

  global.WidgetStyle = { apply, shortName, deviceFor, subtitle };
})(window);
