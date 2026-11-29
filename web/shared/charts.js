/* PulseDeck — courbe temps réel légère sur Canvas 2D (aucune dépendance).
 * Redessinée uniquement quand une donnée arrive (1 Hz) et si la page est visible. */
(function (global) {
  "use strict";

  class LineChart {
    /**
     * @param {HTMLCanvasElement} canvas
     * @param {{series: {key: string, color: string}[], window: number, min?: number, max?: number}} opts
     */
    constructor(canvas, opts) {
      this.canvas = canvas;
      this.ctx = canvas.getContext("2d");
      this.window = Math.max(10, opts.window || 120);
      this.series = opts.series.map((s) => ({ ...s, data: [] }));
      this.fixedMin = opts.min;
      this.fixedMax = opts.max;
      this.colors = {};
      this.resizeObserver = new ResizeObserver(() => this.resize());
      this.resizeObserver.observe(canvas);
      this.resize();
    }

    setColors(colors) { this.colors = colors; this.draw(); }

    /** Données initiales (historique serveur), du plus ancien au plus récent. */
    seed(key, values) {
      const s = this.series.find((x) => x.key === key);
      if (!s || !Array.isArray(values)) return;
      s.data = values.slice(-this.window).map((v) => (typeof v === "number" ? v : null));
    }

    push(values) {
      for (const s of this.series) {
        s.data.push(values[s.key] ?? null);
        if (s.data.length > this.window) s.data.splice(0, s.data.length - this.window);
      }
      this.draw();
    }

    resize() {
      const dpr = Math.min(window.devicePixelRatio || 1, 2);
      const r = this.canvas.getBoundingClientRect();
      const w = Math.max(1, Math.round(r.width * dpr)), h = Math.max(1, Math.round(r.height * dpr));
      if (this.canvas.width !== w || this.canvas.height !== h) {
        this.canvas.width = w;
        this.canvas.height = h;
      }
      this.dpr = dpr;
      this.draw();
    }

    range() {
      if (this.fixedMin !== undefined && this.fixedMax !== undefined) return [this.fixedMin, this.fixedMax];
      let max = -Infinity;
      for (const s of this.series) for (const v of s.data) if (v !== null && v > max) max = v;
      if (!isFinite(max)) max = 100;
      return [this.fixedMin ?? 0, Math.max(this.fixedMax ?? 0, Math.ceil(max * 1.15 / 10) * 10 || 10)];
    }

    draw() {
      if (document.hidden) return;
      const { ctx, canvas } = this;
      const W = canvas.width, H = canvas.height, dpr = this.dpr || 1;
      ctx.clearRect(0, 0, W, H);
      const pad = 4 * dpr;
      const [min, max] = this.range();
      const span = max - min || 1;
      const x = (i) => pad + (i / (this.window - 1)) * (W - 2 * pad);
      const y = (v) => H - pad - ((Math.min(max, Math.max(min, v)) - min) / span) * (H - 2 * pad);

      // grille : 25 / 50 / 75 %
      ctx.strokeStyle = this.colors.grid || "rgba(128,128,128,.15)";
      ctx.lineWidth = 1;
      ctx.setLineDash([2 * dpr, 4 * dpr]);
      for (const f of [0.25, 0.5, 0.75]) {
        const gy = Math.round(pad + f * (H - 2 * pad)) + 0.5;
        ctx.beginPath(); ctx.moveTo(pad, gy); ctx.lineTo(W - pad, gy); ctx.stroke();
      }
      ctx.setLineDash([]);

      this.series.forEach((s, idx) => {
        const offset = this.window - s.data.length;
        const color = this.colors[s.color] || (/^(#|rgb|hsl)/.test(s.color) ? s.color : "#888888");
        ctx.strokeStyle = color;
        ctx.lineWidth = 2 * dpr;
        ctx.lineJoin = "round";
        ctx.beginPath();
        let pen = false, firstX = null, lastX = null;
        s.data.forEach((v, i) => {
          if (v === null) { pen = false; return; }
          const px = x(i + offset), py = y(v);
          if (!pen) { ctx.moveTo(px, py); pen = true; if (firstX === null) firstX = px; }
          else ctx.lineTo(px, py);
          lastX = px;
        });
        ctx.stroke();
        // remplissage léger sous la première série
        if (idx === 0 && firstX !== null) {
          ctx.lineTo(lastX, H - pad);
          ctx.lineTo(firstX, H - pad);
          ctx.closePath();
          const grad = ctx.createLinearGradient(0, 0, 0, H);
          grad.addColorStop(0, withAlpha(color, 0.25));
          grad.addColorStop(1, withAlpha(color, 0));
          ctx.fillStyle = grad;
          ctx.fill();
        }
      });
    }

    destroy() { this.resizeObserver.disconnect(); }
  }

  function withAlpha(color, a) {
    const m = /^#([0-9a-f]{6})$/i.exec(color.trim());
    if (!m) return color;
    const n = parseInt(m[1], 16);
    return `rgba(${n >> 16},${(n >> 8) & 255},${n & 255},${a})`;
  }

  global.LineChart = LineChart;
})(window);
