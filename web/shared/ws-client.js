/* PulseDeck — client WebSocket partagé (dashboard + éditeur).
 * - Authentification : cookie HttpOnly, ou token mémorisé après saisie du PIN.
 * - Reconnexion automatique avec backoff.
 * - Page masquée => déconnexion : le serveur endort ses collecteurs (0 % CPU).
 */
(function (global) {
  "use strict";

  const TOKEN_KEY = "pulsedeck.token";

  function storedToken() {
    try { return localStorage.getItem(TOKEN_KEY) || ""; } catch (_) { return ""; }
  }
  function storeToken(token) {
    try { localStorage.setItem(TOKEN_KEY, token); } catch (_) { /* navigation privée */ }
  }

  async function checkSession() {
    const headers = {};
    const t = storedToken();
    if (t) headers.Authorization = "Bearer " + t;
    const r = await fetch("/api/session", { headers, credentials: "same-origin" });
    return r.json();
  }

  async function loginWithPin(pin) {
    const r = await fetch("/api/login", {
      method: "POST",
      headers: { "Content-Type": "application/json", "X-PulseDeck": "1" },
      credentials: "same-origin",
      body: JSON.stringify({ pin: String(pin) }),
    });
    const data = await r.json().catch(() => ({}));
    if (r.ok && data.token) storeToken(data.token);
    return { ok: r.ok, status: r.status, ...data };
  }

  /** Appel API authentifié (cookie + Bearer si présent). */
  async function api(path, options = {}) {
    const headers = Object.assign({ "X-PulseDeck": "1" }, options.headers || {});
    const t = storedToken();
    if (t) headers.Authorization = "Bearer " + t;
    if (options.body && typeof options.body !== "string") {
      headers["Content-Type"] = "application/json";
      options = Object.assign({}, options, { body: JSON.stringify(options.body) });
    }
    const r = await fetch(path, Object.assign({}, options, { headers, credentials: "same-origin" }));
    if (!r.ok) {
      let msg = await r.text();
      try { const j = JSON.parse(msg); msg = j.error || msg; } catch (_) { /* texte brut */ }
      const err = new Error(msg);
      err.status = r.status;
      throw err;
    }
    const type = r.headers.get("Content-Type") || "";
    return type.includes("json") ? r.json() : r.text();
  }

  class PulseClient {
    constructor() {
      this.ws = null;
      this.topics = new Set();
      this.handlers = new Map();   // topic -> Set<fn>
      this.stateHandlers = new Set();
      this.backoff = 500;
      this.timer = null;
      this.wanted = false;
      this.state = "idle";         // idle | connecting | open | closed
      document.addEventListener("visibilitychange", () => {
        if (document.hidden) this._suspend();
        else if (this.wanted) this.connect();
      });
    }

    on(topic, fn) {
      if (!this.handlers.has(topic)) this.handlers.set(topic, new Set());
      this.handlers.get(topic).add(fn);
      return () => this.handlers.get(topic).delete(fn);
    }

    onState(fn) { this.stateHandlers.add(fn); fn(this.state); }

    _setState(s) {
      this.state = s;
      this.stateHandlers.forEach((fn) => fn(s));
    }

    subscribe(...topics) {
      topics.flat().forEach((t) => this.topics.add(t));
      this._send({ op: "sub", topics: [...this.topics] });
    }

    unsubscribe(...topics) {
      const list = topics.flat();
      list.forEach((t) => this.topics.delete(t));
      this._send({ op: "unsub", topics: list });
    }

    _send(obj) {
      if (this.ws && this.ws.readyState === WebSocket.OPEN) this.ws.send(JSON.stringify(obj));
    }

    connect() {
      this.wanted = true;
      if (document.hidden) return;
      if (this.ws && (this.ws.readyState === WebSocket.OPEN || this.ws.readyState === WebSocket.CONNECTING)) return;
      clearTimeout(this.timer);
      const proto = location.protocol === "https:" ? "wss:" : "ws:";
      const t = storedToken();
      const url = `${proto}//${location.host}/ws` + (t ? `?token=${encodeURIComponent(t)}` : "");
      this._setState("connecting");
      const ws = new WebSocket(url);
      this.ws = ws;
      ws.onopen = () => {
        this.backoff = 500;
        this._setState("open");
        if (this.topics.size) this._send({ op: "sub", topics: [...this.topics] });
      };
      ws.onmessage = (ev) => {
        let msg;
        try { msg = JSON.parse(ev.data); } catch (_) { return; }
        if (msg.t === "data") {
          const hs = this.handlers.get(msg.topic);
          if (hs) hs.forEach((fn) => fn(msg.d, msg.topic));
        } else if (msg.t === "hello") {
          const hs = this.handlers.get("@hello");
          if (hs) hs.forEach((fn) => fn(msg));
        }
      };
      ws.onclose = () => {
        if (this.ws !== ws) return;
        this.ws = null;
        this._setState("closed");
        if (this.wanted && !document.hidden) {
          this.timer = setTimeout(() => this.connect(), this.backoff);
          this.backoff = Math.min(this.backoff * 2, 10000);
        }
      };
    }

    _suspend() {
      clearTimeout(this.timer);
      if (this.ws) { const ws = this.ws; this.ws = null; ws.close(); }
      this._setState("idle");
    }

    disconnect() { this.wanted = false; this._suspend(); }
  }

  global.PulseDeck = { PulseClient, checkSession, loginWithPin, api, storedToken, storeToken };
})(window);
