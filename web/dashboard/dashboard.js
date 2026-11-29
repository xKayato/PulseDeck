/* PulseDeck — dashboard (squelette jalon 1) */
(function () {
  "use strict";
  const { PulseClient, checkSession, loginWithPin } = window.PulseDeck;
  const $ = (id) => document.getElementById(id);

  const STATE_LABELS = { idle: "En veille", connecting: "Connexion…", open: "Connecté", closed: "Déconnecté" };

  function startDashboard() {
    $("login").hidden = true;
    $("app").hidden = false;
    const client = new PulseClient();
    client.onState((s) => {
      $("ws-dot").className = "status-dot " + s;
      $("ws-state").textContent = STATE_LABELS[s] || s;
    });
    client.on("clock", (d) => {
      const date = new Date(d.epoch_ms);
      $("clock").textContent = date.toLocaleTimeString("fr-FR");
      $("date").textContent = date.toLocaleDateString("fr-FR", { weekday: "long", day: "numeric", month: "long", year: "numeric" });
    });
    client.subscribe("clock");
    client.connect();
  }

  function showLogin() {
    $("app").hidden = true;
    $("login").hidden = false;
    $("pin").focus();
    $("login-form").addEventListener("submit", async (ev) => {
      ev.preventDefault();
      $("login-error").textContent = "";
      const res = await loginWithPin($("pin").value.trim());
      if (res.ok) startDashboard();
      else if (res.status === 429) $("login-error").textContent = `Trop d'essais. Réessayez dans ${res.retry_after} s.`;
      else $("login-error").textContent = res.error || "PIN incorrect";
    });
  }

  checkSession()
    .then((s) => (s.authenticated ? startDashboard() : showLogin()))
    .catch(showLogin);
})();
