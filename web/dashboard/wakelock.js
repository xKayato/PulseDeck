/* PulseDeck — empêcher l'écran du téléphone de se mettre en veille.
 * 1) Screen Wake Lock API native (contextes sécurisés : HTTPS ou localhost).
 * 2) Repli en HTTP sur le réseau local : lecture en boucle d'une vidéo muette minuscule
 *    (/static/media/keepawake.webm|mp4, générée pour PulseDeck). Fonctionne sur Firefox Android,
 *    Chrome Android et Safari iOS, qui n'autorisent pas l'API native en HTTP.
 * Doit être activé par un geste de l'utilisateur (règle des navigateurs). */
(function (global) {
  "use strict";

  class WakeKeeper {
    constructor(onChange) {
      this.onChange = onChange || (() => {});
      this.sentinel = null;
      this.video = null;
      this.wanted = false;
      this.mode = "off"; // off | native | video
      document.addEventListener("visibilitychange", () => {
        if (document.hidden || !this.wanted) return;
        // Au retour : le verrou natif a été libéré et la vidéo mise en pause par le navigateur
        if (this.mode === "video" && this.video) this.video.play().catch(() => {});
        else this.enable();
      });
    }

    static nativeSupported() { return "wakeLock" in navigator && window.isSecureContext; }

    async enable() {
      this.wanted = true;
      if (WakeKeeper.nativeSupported()) {
        try {
          this.sentinel = await navigator.wakeLock.request("screen");
          this.sentinel.addEventListener("release", () => {
            if (this.mode === "native") this.setMode("off");
          });
          this.setMode("native");
          return this.mode;
        } catch (_) { /* refusé (batterie faible…) : repli vidéo */ }
      }
      await this.startVideo();
      return this.mode;
    }

    async startVideo() {
      if (!this.video) {
        const v = document.createElement("video");
        v.muted = true;
        v.defaultMuted = true;
        v.loop = true;
        v.playsInline = true;
        v.setAttribute("muted", "");
        v.setAttribute("playsinline", "");
        v.setAttribute("webkit-playsinline", "");
        v.setAttribute("aria-hidden", "true");
        v.setAttribute("tabindex", "-1");
        // Visible (sinon certains navigateurs suspendent la lecture) mais imperceptible
        Object.assign(v.style, {
          position: "fixed", width: "2px", height: "2px", opacity: "0.01",
          pointerEvents: "none", bottom: "0", right: "0", zIndex: "-1",
        });
        for (const [src, type] of [["/static/media/keepawake.webm", "video/webm"], ["/static/media/keepawake.mp4", "video/mp4"]]) {
          const s = document.createElement("source");
          s.src = src;
          s.type = type;
          v.appendChild(s);
        }
        // Boucle assurée même si l'attribut loop est ignoré (fichiers sans durée déclarée)
        v.addEventListener("ended", () => { v.currentTime = 0; v.play().catch(() => {}); });
        v.addEventListener("timeupdate", () => { if (v.duration && v.currentTime > v.duration - 0.3) v.currentTime = 0; });
        document.body.appendChild(v);
        this.video = v;
      }
      try {
        await this.video.play();
        this.setMode("video");
      } catch (_) {
        this.setMode("off");
      }
    }

    async disable() {
      this.wanted = false;
      if (this.sentinel) { try { await this.sentinel.release(); } catch (_) {} this.sentinel = null; }
      if (this.video) {
        this.video.pause();
        this.video.remove();
        this.video = null;
      }
      this.setMode("off");
    }

    setMode(m) { this.mode = m; this.onChange(m); }
  }

  global.WakeKeeper = WakeKeeper;
})(window);
