/* PulseDeck — pack d'icônes Lucide local (ISC). Chargé une fois depuis /static, aucun accès Internet.
 * Les icônes sont construites élément par élément (createElementNS) : jamais d'innerHTML. */
(function (global) {
  "use strict";
  const { s } = global.Dom;
  let bundle = null;
  let loading = null;

  function load() {
    if (bundle) return Promise.resolve(bundle);
    if (!loading) {
      loading = fetch("/static/icons/lucide/icons.json", { credentials: "same-origin" })
        .then((r) => (r.ok ? r.json() : { icons: {} }))
        .catch(() => ({ icons: {} }))
        .then((b) => (bundle = b));
    }
    return loading;
  }

  function names() { return bundle ? Object.keys(bundle.icons) : []; }

  function tags(name) { return (bundle && Object.prototype.hasOwnProperty.call(bundle.icons, name) && bundle.icons[name].t) || []; }

  /** <svg> de l'icône (ou un carré vide si inconnue). */
  function el(name, size, strokeWidth) {
    const svg = s("svg", {
      viewBox: "0 0 24 24", width: size || 24, height: size || 24, fill: "none", stroke: "currentColor",
      "stroke-width": strokeWidth || 2, "stroke-linecap": "round", "stroke-linejoin": "round", "aria-hidden": "true",
      class: "lucide",
    });
    const icon = bundle && Object.prototype.hasOwnProperty.call(bundle.icons, name) ? bundle.icons[name] : null;
    if (icon) for (const [tag, attrs] of icon.n) svg.appendChild(s(tag, attrs));
    return svg;
  }

  /** Recherche par nom et mots-clés (anglais, comme Lucide). */
  function search(query) {
    const q = (query || "").trim().toLowerCase();
    const all = names();
    if (!q) return all;
    return all.filter((n) => n.includes(q) || tags(n).some((t) => t.toLowerCase().includes(q)));
  }

  global.Icons = { load, el, names, search, tags };
})(window);
