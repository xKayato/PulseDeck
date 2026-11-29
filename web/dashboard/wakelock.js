/* PulseDeck — empêcher l'écran du téléphone de se mettre en veille.
 * 1) Screen Wake Lock API native (contextes sécurisés : HTTPS ou localhost).
 * 2) Repli en HTTP sur le réseau local : une vidéo muette générée localement (canvas.captureStream),
 *    lue en boucle, qui maintient l'écran allumé sur la plupart des navigateurs mobiles.
 * Doit être activé par un geste de l'utilisateur (règle des navigateurs). */
(function (global) {
  "use strict";

  class WakeKeeper {
    constructor(onChange) {
      this.onChange = onChange || (() => {});
      this.sentinel = null;
      this.video = null;
      this.timer = null;
      this.wanted = false;
      this.mode = "off"; // off | native | video
      document.addEventListener("visibilitychange", () => {
        // Le verrou natif est libéré quand la page est masquée : on le reprend au retour.
        if (!document.hidden && this.wanted && this.mode !== "video") this.enable();
      });
    }

    static nativeSupported() { return "wakeLock" in navigator && window.isSecureContext; }

    async enable() {
      this.wanted = true;
      if (WakeKeeper.nativeSupported()) {
        try {
          this.sentinel = await navigator.wakeLock.request("screen");
          this.sentinel.addEventListener("release", () => {
            if (this.mode === "native") { this.mode = "off"; this.onChange(this.mode); }
          });
          this.setMode("native");
          return this.mode;
        } catch (_) { /* refusé (batterie faible…) : repli vidéo */ }
      }
      this.startVideo();
      return this.mode;
    }

    startVideo() {
      if (this.video) { this.video.play().catch(() => {}); this.setMode("video"); return; }
      const canvas = document.createElement("canvas");
      canvas.width = canvas.height = 2;
      const ctx = canvas.getContext("2d");
      if (typeof canvas.captureStream !== "function") { this.setMode("off"); return; }
      let flip = false;
      const paint = () => { ctx.fillStyle = flip ? "#000" : "#010101"; ctx.fillRect(0, 0, 2, 2); flip = !flip; };
      paint();
      const video = document.createElement("video");
      video.muted = true;
      video.playsInline = true;
      video.setAttribute("playsinline", "");
      video.setAttribute("aria-hidden", "true");
      Object.assign(video.style, { position: "fixed", width: "1px", height: "1px", opacity: "0.01", pointerEvents: "none", bottom: "0", right: "0" });
      video.srcObject = canvas.captureStream(1);
      document.body.appendChild(video);
      this.video = video;
      this.timer = setInterval(paint, 1000);
      video.play().then(() => this.setMode("video")).catch(() => this.setMode("off"));
    }

    async disable() {
      this.wanted = false;
      if (this.sentinel) { try { await this.sentinel.release(); } catch (_) {} this.sentinel = null; }
      if (this.video) {
        clearInterval(this.timer);
        this.video.pause();
        this.video.srcObject = null;
        this.video.remove();
        this.video = null;
      }
      this.setMode("off");
    }

    setMode(m) { this.mode = m; this.onChange(m); }
  }

  global.WakeKeeper = WakeKeeper;
})(window);
