/* PulseDeck — widgets Média (SMTC) et Boutons (Stream Deck). */
(function (global) {
  "use strict";
  const { h, setText } = global.Dom;
  const { api } = global.PulseDeck;
  const Icons = global.Icons;

  function shell(w, title) {
    const titleEl = h("div.w-title", { text: title || "" });
    const body = h("div.w-body");
    const el = h("section.w", { "aria-label": title || w.type }, titleEl, body);
    return { el, body, titleEl };
  }

  function haptic() { try { navigator.vibrate && navigator.vibrate(12); } catch (_) {} }

  function fmtTime(s) {
    if (!isFinite(s) || s < 0) return "--:--";
    s = Math.floor(s);
    const h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), sec = s % 60;
    const mm = h ? String(m).padStart(2, "0") : String(m);
    return (h ? h + ":" : "") + mm + ":" + String(sec).padStart(2, "0");
  }

  // ------------------------------------------------------------------- média
  function media(w, ctx) {
    const o = w.options || {};
    const { el, body, titleEl } = shell(w, o.label || "Lecture en cours");
    el.classList.add("w-media");
    const art = h("div.media-art", null, Icons.el("disc-3", 36, 1.5));
    const img = h("img", { alt: "", hidden: true, decoding: "async" });
    img.addEventListener("error", () => { img.hidden = true; });
    art.appendChild(img);
    const title = h("div.media-title", { text: "Aucune lecture" });
    const artist = h("div.media-artist", { text: "" });
    const cur = h("span.num", { text: "--:--" }), dur = h("span.num", { text: "--:--" });
    const fill = h("i");
    const bar = h("div.media-bar", { role: "progressbar", "aria-valuemin": 0, "aria-valuemax": 100 }, fill);
    const btn = (icon, label, fn, cls) => {
      const b = h("button.media-btn" + (cls ? "." + cls : ""), { type: "button", title: label, "aria-label": label }, Icons.el(icon, 22));
      b.addEventListener("click", () => { haptic(); fn(b); });
      return b;
    };
    const send = (cmd, extra) => api("/api/media", { method: "POST", body: Object.assign({ cmd }, extra || {}) }).catch(() => ctx.toast("Commande média refusée"));
    const playBtn = btn("play", "Lecture / pause", () => send("play_pause"), "primary");
    const prev = btn("skip-back", "Précédent", () => send("prev"));
    const next = btn("skip-forward", "Suivant", () => send("next"));
    const back = btn("rotate-ccw", "Reculer de 10 s", () => send("seek", { delta_s: -10 }));
    const fwd = btn("rotate-cw", "Avancer de 10 s", () => send("seek", { delta_s: 10 }));
    const controls = h("div.media-controls", null, prev, back, playBtn, fwd, next);

    // Volume général
    const volIcon = h("button.media-btn.small", { type: "button", title: "Sourdine", "aria-label": "Sourdine" }, Icons.el("volume-2", 18));
    volIcon.addEventListener("click", () => { haptic(); api("/api/audio", { method: "POST", body: { mute_toggle: true } }).catch(() => {}); });
    const vol = h("input.media-vol", { type: "range", min: 0, max: 100, step: 1, value: 50, "aria-label": "Volume général" });
    let volTimer = null, volBusy = false;
    vol.addEventListener("input", () => {
      volBusy = true;
      clearTimeout(volTimer);
      volTimer = setTimeout(() => {
        api("/api/audio", { method: "POST", body: { volume: Number(vol.value) } }).catch(() => {}).finally(() => { volBusy = false; });
      }, 120);
    });
    const volVal = h("span.num.media-vol-val", { text: "--" });
    const volume = o.showVolume === false ? null : h("div.media-volume", null, volIcon, vol, volVal);

    body.appendChild(h("div.media-top", null, art, h("div.media-info", null, title, artist, h("div.media-time", null, cur, bar, dur))));
    body.appendChild(controls);
    if (volume) body.appendChild(volume);
    body.style.justifyContent = "space-between";

    // Position interpolée localement entre deux messages du PC
    let state = null, base = 0, baseAt = 0, timer = null;
    function tick() {
      if (!state || !state.active) return;
      const playing = state.status === "playing";
      const pos = Math.min(state.duration_s || Infinity, base + (playing ? (performance.now() - baseAt) / 1000 : 0));
      setText(cur, fmtTime(pos));
      const known = state.duration_s > 0;
      bar.classList.toggle("unknown", !known && playing);
      bar.title = known ? "" : "Durée non fournie par l'application";
      const frac = known ? pos / state.duration_s : 0;
      fill.style.width = `${Math.max(0, Math.min(1, frac)) * 100}%`;
      bar.setAttribute("aria-valuenow", Math.round(frac * 100));
    }

    return {
      el, topics: ["media", "audio"],
      onData(topic, d) {
        if (topic === "audio") {
          if (!volume) return;
          if (!volBusy && d.volume !== null) vol.value = d.volume;
          setText(volVal, d.volume === null ? "--" : d.muted ? "muet" : `${d.volume}`);
          volIcon.replaceChildren(Icons.el(d.muted ? "volume-x" : d.volume > 50 ? "volume-2" : d.volume > 0 ? "volume-1" : "volume", 18));
          volIcon.classList.toggle("alert", !!d.muted);
          return;
        }
        state = d;
        if (!d.active) {
          setText(title, "Aucune lecture");
          setText(artist, "Lancez une musique ou une vidéo sur le PC");
          setText(titleEl, o.label || "Lecture en cours");
          img.hidden = true;
          setText(cur, "--:--"); setText(dur, "--:--");
          fill.style.width = "0%";
          bar.classList.remove("unknown");
          clearInterval(timer); timer = null;
          return;
        }
        setText(title, d.title || "Titre inconnu");
        setText(artist, [d.artist, d.album].filter(Boolean).join(" · "));
        setText(titleEl, d.app ? `${o.label || "Lecture"} · ${d.app}` : o.label || "Lecture en cours");
        if (d.thumb) {
          if (img.getAttribute("src") !== d.thumb) { img.hidden = false; img.src = d.thumb; }
        } else img.hidden = true;
        setText(dur, d.duration_s > 0 ? fmtTime(d.duration_s) : "--:--");
        const playing = d.status === "playing";
        playBtn.replaceChildren(Icons.el(playing ? "pause" : "play", 24));
        playBtn.title = playing ? "Pause" : "Lecture";
        prev.disabled = !d.can.prev; next.disabled = !d.can.next;
        back.disabled = fwd.disabled = !d.can.seek;
        base = d.position_s || 0;
        baseAt = performance.now();
        tick();
        clearInterval(timer);
        timer = playing ? setInterval(tick, 500) : null;
      },
      destroy() { clearInterval(timer); },
    };
  }

  // ------------------------------------------------------------------ bouton
  const STATEFUL = {
    "audio.mic_toggle": "mic", "audio.mic_mute": "mic", "audio.mic_unmute": "mic", "audio.master_mute": "master",
    "discord.toggle_mute": "discord-mute", "discord.toggle_deafen": "discord-deaf",
    "obs.stream_toggle": "obs-stream", "obs.record_toggle": "obs-rec", "obs.replay_toggle": "obs-replay",
    "obs.scene": "obs-scene", "obs.mute_toggle": "obs-mute", "obs.record_pause": "obs-pause",
  };

  function button(w, ctx) {
    const o = w.options || {};
    const action = o.action || {};
    const el = h("button.w.w-button", { type: "button", "aria-label": o.label || "Bouton" });
    if (o.color) el.style.setProperty("--btn", o.color);
    const iconBox = h("span.btn-icon", null, Icons.el(o.icon || "zap", 30));
    const label = h("span.btn-label", { text: o.label || "" });
    el.append(iconBox, label);
    const stateful = STATEFUL[action.kind];

    el.addEventListener("click", async () => {
      haptic();
      el.classList.add("pressed");
      setTimeout(() => el.classList.remove("pressed"), 180);
      // Actions d'interface exécutées localement
      if (action.kind === "ui.switch_theme") { ctx.setTheme(action.theme || "next"); return; }
      if (action.kind === "ui.switch_template") { ctx.switchTemplate(action.template); return; }
      try {
        const res = await api("/api/action", { method: "POST", body: { template: ctx.templateId, widget: w.id } });
        if (res && res.ok === false) ctx.toast(res.error || "Action impossible");
      } catch (e) {
        el.classList.add("failed");
        setTimeout(() => el.classList.remove("failed"), 900);
        ctx.toast(String(e.message || e).slice(0, 90));
      }
    });

    return {
      el, topics: stateful ? [stateful.startsWith("discord") ? "discord" : stateful.startsWith("obs") ? "obs" : "audio"] : [],
      onData(topic, d) {
        if (stateful && stateful.startsWith("obs")) {
          const on = stateful === "obs-stream" ? !!d.streaming
            : stateful === "obs-rec" ? !!d.recording
            : stateful === "obs-pause" ? !!d.record_paused
            : stateful === "obs-replay" ? !!d.replay
            : stateful === "obs-scene" ? d.scene === action.scene
            : stateful === "obs-mute" ? !!(d.inputs_muted || {})[action.input] : false;
          // Live / enregistrement / micro coupé = alerte (rouge) ; scène active = surlignée
          el.classList.toggle(stateful === "obs-scene" ? "active" : "active-alert", on);
          el.classList.toggle("disconnected", !d.connected);
          if (on && o.labelActive) setText(label, o.labelActive); else setText(label, o.label || "");
          return;
        }
        if (stateful === "discord-mute" || stateful === "discord-deaf") {
          const on = stateful === "discord-mute" ? !!d.self_mute : !!d.self_deaf;
          el.classList.toggle("active-alert", on);
          const icon = stateful === "discord-mute" ? (on ? "mic-off" : o.icon || "mic") : o.icon || "headphones";
          iconBox.replaceChildren(Icons.el(icon, 30));
          if (on && o.labelActive) setText(label, o.labelActive); else setText(label, o.label || "");
        } else if (stateful === "mic") {
          const muted = !!d.mic_muted;
          el.classList.toggle("active-alert", muted);
          iconBox.replaceChildren(Icons.el(muted ? "mic-off" : o.icon || "mic", 30));
          setText(label, muted ? (o.labelActive || "Micro coupé") : (o.label || "Micro"));
        } else if (stateful === "master") {
          el.classList.toggle("active-alert", !!d.muted);
          iconBox.replaceChildren(Icons.el(d.muted ? "volume-x" : o.icon || "volume-2", 30));
        }
      },
    };
  }

  // ----------------------------------------------------------------- Discord
  function discord(w, ctx) {
    const o = w.options || {};
    const { el, body, titleEl } = shell(w, o.label || "Discord");
    el.classList.add("w-discord");
    const channel = h("div.dc-channel", { text: "" });
    const list = h("ul.dc-members");
    const info = h("div.sub", { text: "" });
    const btn = (icon, label, action) => {
      const b = h("button.media-btn.dc-btn", { type: "button", title: label, "aria-label": label }, Icons.el(icon, 20));
      b.addEventListener("click", () => {
        haptic();
        api("/api/discord", { method: "POST", body: { action } }).catch((e) => ctx.toast(String(e.message || e).slice(0, 90)));
      });
      return b;
    };
    const micBtn = btn("mic", "Couper / rétablir mon micro Discord", "toggle_mute");
    const deafBtn = btn("headphones", "Couper / rétablir mon casque Discord", "toggle_deafen");
    body.appendChild(channel);
    if (o.showMembers !== false) body.appendChild(h("div.scroll", null, list));
    body.appendChild(info);
    if (o.showControls !== false) body.appendChild(h("div.dc-controls", null, micBtn, deafBtn));
    body.style.justifyContent = "flex-start";

    return {
      el, topics: ["discord"],
      onData(topic, d) {
        micBtn.classList.toggle("alert", !!d.self_mute);
        micBtn.replaceChildren(Icons.el(d.self_mute ? "mic-off" : "mic", 20));
        deafBtn.classList.toggle("alert", !!d.self_deaf);
        el.classList.toggle("state-warn", !!(d.self_mute || d.self_deaf));
        if (!d.configured || !d.authorized) {
          setText(channel, "Discord non configuré");
          setText(info, "Sur le PC : éditeur → Discord");
          list.replaceChildren();
          return;
        }
        if (!d.connected) {
          setText(channel, "Discord non lancé");
          setText(info, d.error || "");
          list.replaceChildren();
          return;
        }
        if (!d.channel) {
          setText(channel, "Pas en vocal");
          setText(info, d.user ? `Connecté : ${d.user}` : "");
          list.replaceChildren();
          return;
        }
        setText(channel, d.channel.name || "Salon vocal");
        setText(info, `${d.members.length} participant${d.members.length > 1 ? "s" : ""}`);
        list.replaceChildren(...d.members.map((m) => h("li" + (m.speaking ? ".speaking" : "") + (m.me ? ".me" : ""), null,
          h("span.dc-dot"),
          h("span.dc-name", { text: m.name }),
          m.deafened ? Icons.el("headphones", 14) : m.muted ? Icons.el("mic-off", 14) : null)));
      },
    };
  }

  // ---------------------------------------------------------------------- OBS
  function fmtObsErr(e) { return String((e && e.message) || e).slice(0, 90); }
  function obs(w, ctx) {
    const o = w.options || {};
    const { el, body } = shell(w, o.label || "OBS");
    el.classList.add("w-obs");
    const send = (cmd, extra) => { haptic(); api("/api/obs", { method: "POST", body: Object.assign({ cmd }, extra || {}) }).then((r) => { if (r && r.ok === false) ctx.toast(r.error); }).catch((e) => ctx.toast(fmtObsErr(e))); };
    const live = h("span.obs-badge.live", { text: "LIVE" });
    const rec = h("span.obs-badge.rec", { text: "REC" });
    const scene = h("div.obs-scene", { text: "" });
    const status = h("div.sub", { text: "" });
    const scenes = h("div.obs-scenes");
    const ctl = (icon, label, cmd) => {
      const b = h("button.media-btn.obs-ctl", { type: "button", title: label, "aria-label": label }, Icons.el(icon, 18), h("span", { text: label }));
      b.addEventListener("click", () => send(cmd));
      return b;
    };
    const bStream = ctl("radio", "Live", "stream_toggle");
    const bRec = ctl("circle-dot", "Enreg.", "record_toggle");
    const bReplay = ctl("clapperboard", "Replay", "replay_save");
    const controls = h("div.obs-controls", null, bStream, bRec, bReplay);
    body.append(h("div.obs-head", null, live, rec, scene), status);
    if (o.showScenes !== false) body.appendChild(scenes);
    if (o.showControls !== false) body.appendChild(controls);
    body.style.justifyContent = "flex-start";
    let sceneKey = "";
    return {
      el, topics: ["obs"],
      onData(topic, d) {
        live.classList.toggle("on", !!d.streaming);
        rec.classList.toggle("on", !!d.recording);
        rec.textContent = d.record_paused ? "PAUSE" : "REC";
        setText(scene, d.connected ? d.scene || "" : "");
        setText(status, d.connected ? "" : !d.enabled ? "OBS non configuré (éditeur du PC → OBS)" : d.error || "Connexion à OBS…");
        bStream.classList.toggle("active-alert", !!d.streaming);
        bRec.classList.toggle("active-alert", !!d.recording);
        bReplay.hidden = d.replay == null;
        const list = d.scenes || [];
        const key = list.join("\u0001");
        if (key !== sceneKey) {
          sceneKey = key;
          scenes.replaceChildren(...list.map((name) => {
            const b = h("button.obs-scene-btn", { type: "button", text: name, dataset: { scene: name } });
            b.addEventListener("click", () => send("scene", { scene: name }));
            return b;
          }));
        }
        scenes.querySelectorAll("button").forEach((b) => b.classList.toggle("active", b.dataset.scene === d.scene));
        el.classList.toggle("disconnected", !d.connected);
      },
    };
  }

  // --------------------------------------------------------------- mélangeur
  /** Volume par application + choix de la sortie audio. Le PC relit l'état toutes les 2 s ;
   *  pendant un réglage, la valeur locale est conservée (pas de saut du curseur). */
  function mixer(w, ctx) {
    const o = w.options || {};
    const { el, body } = shell(w, o.label || "Mélangeur");
    const outSel = h("select.mixer-out", { "aria-label": "Sortie audio" });
    outSel.addEventListener("change", () => {
      haptic();
      api("/api/audio", { method: "POST", body: { output: outSel.value } })
        .then(() => ctx.toast("Sortie audio changée"))
        .catch(() => ctx.toast("Sortie audio refusée"));
    });
    const list = h("div.mixer-list");
    const empty = h("div.sub", { text: "Aucune application ne joue de son" });
    if (o.showOutput !== false) body.appendChild(outSel);
    body.appendChild(list);
    body.style.justifyContent = "flex-start";
    const rows = new Map();
    const wanted = (o.apps || []).map((a) => a.toLowerCase().replace(/\.exe$/, ""));

    function row(app) {
      const name = h("span.mixer-name", { text: app.name });
      const mute = h("button.media-btn.small", { type: "button", "aria-label": `Sourdine ${app.name}` }, Icons.el("volume-2", 16));
      const slider = h("input.media-vol", { type: "range", min: 0, max: 100, step: 1, "aria-label": `Volume ${app.name}` });
      const val = h("span.num.media-vol-val", { text: "--" });
      const r = { el: h("div.mixer-row", null, mute, h("div.mixer-mid", null, name, slider), val), name, mute, slider, val, busyUntil: 0, timer: null };
      slider.addEventListener("input", () => {
        r.busyUntil = performance.now() + 2500;
        setText(val, slider.value);
        clearTimeout(r.timer);
        r.timer = setTimeout(() => api("/api/audio", { method: "POST", body: { app: app.process, app_volume: Number(slider.value) } })
          .catch((e) => ctx.toast(e.message || "Volume refusé")), 120);
      });
      mute.addEventListener("click", () => {
        haptic();
        r.busyUntil = performance.now() + 2500;
        r.el.classList.toggle("muted");
        api("/api/audio", { method: "POST", body: { app: app.process, app_mute_toggle: true } }).catch((e) => ctx.toast(e.message || "Sourdine refusée"));
      });
      return r;
    }

    return {
      el, topics: ["mixer"],
      onData(topic, d) {
        // Sorties : la sortie par défaut est sélectionnée
        const outs = d.outputs || [];
        if (outSel.options.length !== outs.length || [...outSel.options].some((op, i) => op.value !== outs[i].id)) {
          outSel.replaceChildren(...outs.map((x) => h("option", { value: x.id, text: x.name })));
        }
        const def = outs.find((x) => x.default);
        if (def && document.activeElement !== outSel) outSel.value = def.id;

        let apps = (d.apps || []).filter((a) => o.showSystem || a.process !== "#system");
        if (wanted.length) apps = apps.filter((a) => wanted.includes(a.process.toLowerCase()));
        else if (o.activeOnly) apps = apps.filter((a) => a.active);
        const keep = new Set(apps.map((a) => a.process));
        for (const [k, r] of rows) if (!keep.has(k)) { r.el.remove(); rows.delete(k); }
        apps.forEach((a, i) => {
          let r = rows.get(a.process);
          if (!r) { r = row(a); rows.set(a.process, r); }
          if (list.children[i] !== r.el) list.insertBefore(r.el, list.children[i] || null);
          setText(r.name, a.name);
          r.el.classList.toggle("idle", !a.active);
          if (performance.now() > r.busyUntil) {
            r.slider.value = a.volume;
            setText(r.val, a.muted ? "muet" : String(a.volume));
            r.el.classList.toggle("muted", !!a.muted);
            r.mute.replaceChildren(Icons.el(a.muted ? "volume-x" : "volume-2", 16));
          }
        });
        if (!apps.length) list.replaceChildren(empty); else if (empty.isConnected) empty.remove();
      },
    };
  }

  Object.assign(global.Widgets, { media, button, discord, mixer, obs });
})(window);
