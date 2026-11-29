# Templates de dashboard (JSON)

Les profils livrés sont dans `templates/*.json`. Les profils créés ou importés par l'utilisateur
sont dans `%APPDATA%\PulseDeck\templates\` et priment sur les profils livrés de même identifiant.
L'identifiant est le nom du fichier (`[a-z0-9_-]`, 64 caractères maximum).

```json
{
  "$schema": "pulsedeck/template-v1",
  "name": "Gaming Paysage",
  "version": 1,
  "theme": "cyberpunk",
  "orientation": "landscape",
  "grid": { "columns": 12, "rows": 6 },
  "widgets": [
    { "id": "gpu-temp", "type": "gauge", "x": 0, "y": 0, "w": 2, "h": 3,
      "options": { "metric": "gpu.temp", "label": "GPU", "thresholds": { "warn": 75, "crit": 85 } } }
  ]
}
```

- **`theme`** : thème par défaut (`dark`, `light`, `oled`, `neon`, `cyberpunk`). Chaque écran peut
  choisir son propre thème, mémorisé localement sur l'appareil.
- **`grid`** : en paysage, la grille remplit l'écran (`columns` × `rows`). En portrait, les widgets
  s'empilent sur 4 colonnes et la page défile.
- **`x`, `y`, `w`, `h`** : position et taille en cases (origine en haut à gauche).
- **`thresholds`** : seuils d'alerte. Au-delà de `warn`, le widget passe en orange ; au-delà de
  `crit`, en rouge avec une pulsation douce. Sans seuils explicites, ceux de la métrique
  s'appliquent : 75/85 °C pour les températures, 80/90 % pour la RAM, 85/95 % pour la VRAM.

## Métriques

`cpu.load`, `cpu.temp`, `cpu.clock`, `cpu.power`, `gpu.load`, `gpu.temp`, `gpu.clock`,
`gpu.power`, `gpu.fan`, `vram.pct`, `vram.used`, `ram.pct`, `ram.used`, `fps.avg`, `fps.low1`.

Les métriques `gpu.*` et `vram.*` portent sur le GPU sélectionné dans les réglages, sauf si le
widget précise `"gpu": "<identifiant>"` (voir `GET /api/gpus`).

## Widgets

| Type | Options | Topics abonnés |
|---|---|---|
| `gauge` | `metric`, `label`, `min`, `max`, `unit`, `thresholds`, `gpu` | `sensors` |
| `value` | `metric`, `label`, `unit`, `digits`, `thresholds`, `gpu` | `sensors` |
| `card` | `kind` (`cpu` \| `gpu` \| `ram`), `thresholds`, `gpu` | `sensors` |
| `chart` | `metrics` (4 max), `window` (s), `label`, `gpu` | `sensors`, `history` |
| `clock` | `seconds`, `date`, `label` | `clock` |
| `fps` | `label` | `sensors` |
| `htop` | `count` (1-30), `sortBy` (`cpu` \| `ram` \| `disk`) | `htop` |
| `selfmon` | `showModules` | `selfmon` |

Un widget absent du template ne coûte rien côté PC : seuls les topics des widgets affichés sont
abonnés (par exemple, le collecteur de processus ne tourne que si un widget `htop` est visible).
