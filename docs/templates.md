# Templates de dashboard (JSON)

> La façon la plus simple de créer un profil est l'**éditeur HUD** : clic droit sur l'icône
> PulseDeck de la barre des tâches → *Personnaliser le dashboard…* (ou double-clic sur l'icône).
> Ce document décrit le format pour ceux qui préfèrent éditer ou partager le JSON.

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
| `media` | `label`, `showVolume` | `media`, `audio` |
| `button` | `label`, `labelActive`, `icon`, `color`, `action` | `audio` (si l'action concerne le micro ou la sourdine) |

## Boutons (Stream Deck)

```json
{ "id": "btn-mic", "type": "button", "x": 6, "y": 2, "w": 2, "h": 2,
  "options": { "label": "Micro", "icon": "mic", "color": "#2ecc9a",
               "action": { "kind": "audio.mic_toggle" } } }
```

Quand on touche un bouton, le téléphone envoie seulement `{template, widget}`. Le PC relit
l'action **dans le template enregistré sur le PC** : un appareil du réseau ne peut jamais lui
faire exécuter une action arbitraire. La liste des actions est **fermée** : aucune ne lance de
programme, de script ou de commande.

| `kind` | Paramètres | Effet |
|---|---|---|
| `keyboard.hotkey` | `keys` : 1 à 4 touches | Raccourci clavier (`SendInput`), voir la liste blanche ci-dessous |
| `media.play_pause` · `media.next` · `media.prev` | — | Contrôle de la lecture en cours (SMTC) |
| `media.seek` | `delta_s` (±600) | Avancer / reculer |
| `audio.mic_toggle` · `audio.mic_mute` · `audio.mic_unmute` | — | Micro par défaut (Core Audio) |
| `audio.master_mute` | — | Sourdine générale (bascule) |
| `audio.master_volume` | `level` (0-100) ou `delta` (±100) | Volume général |
| `audio.app_mute` | `process` (ex. `Discord.exe`) | Sourdine d'une application (bascule) |
| `audio.app_volume` | `process`, `level` ou `delta` | Volume d'une application |
| `ui.switch_theme` | `theme` (nom ou `next`) | Change le thème de l'écran |
| `ui.switch_template` | `template` | Change de profil |

Les actions `audio.*` et `media.*` passent par les API Windows, sans simuler de touche. Elles
fonctionnent donc même quand un jeu ou un anti-cheat bloque `SendInput`.

**Liste blanche des touches** : `ctrl`, `shift`, `alt`, `win` ; `f1` à `f24` ; `esc`, les flèches,
`home`, `end`, `pageup`, `pagedown`, `insert`, `delete`, `printscreen`, `pause`, `scrolllock` ;
les touches multimédia (`media_play_pause`, `media_next`, `media_prev`, `media_stop`,
`volume_up`, `volume_down`, `volume_mute`). Les lettres, les chiffres, `space`, `enter`, `tab` et
`backspace` ne sont acceptés **qu'avec Ctrl, Alt ou Win**, ce qui empêche toute saisie de texte.
Un raccourci comporte une seule touche principale.

> Windows bloque `SendInput` vers une application lancée en administrateur quand PulseDeck ne
> l'est pas (protection UIPI). PulseDeck ne demande jamais d'élévation. Dans ce cas, préférez les
> actions `audio.*` / `media.*`, ou F13-F24 configurées dans le logiciel visé.

## Icônes

228 icônes [Lucide](https://lucide.dev) (licence ISC) sont embarquées dans
`web/icons/lucide/icons.json`, sans aucune requête Internet. L'option `icon` prend leur nom, par
exemple `mic`, `gamepad-2`, `clapperboard` ou `volume-2`. La liste est dans
`scripts/dev/icons-selection.txt`.

Un widget absent du template ne coûte rien côté PC : seuls les topics des widgets affichés sont
abonnés (par exemple, le collecteur de processus ne tourne que si un widget `htop` est visible).
