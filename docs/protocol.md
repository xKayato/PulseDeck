# Protocole WebSocket PulseDeck

Le serveur est un serveur HTTP/1.1 + WebSocket (RFC 6455) natif écrit sur `TcpListener` :
pas de http.sys, donc aucune réservation d'URL en admin. Les connexions venant d'une IP non
privée sont fermées avant la lecture du moindre octet.

Endpoint : `ws://<ip-du-pc>:<port>/ws` — **token obligatoire** (cookie `pd_token`, en-tête
`Authorization: Bearer …` ou `?token=…`). Les connexions venant d'IP non privées, avec un
`Host` non local ou une `Origin` différente sont refusées.

## Client → serveur

| Message | Effet |
|---|---|
| `{"op":"sub","topics":["sensors","clock"]}` | S'abonne. La dernière valeur connue est renvoyée immédiatement. |
| `{"op":"unsub","topics":["htop"]}` | Se désabonne. |
| `{"op":"ping"}` | Répond `{"t":"pong","ts":…}`. |

Les topics inconnus sont ignorés silencieusement.

## Serveur → client

| Message | Description |
|---|---|
| `{"t":"hello","version":"0.1.0","topics":[…]}` | Envoyé à la connexion. |
| `{"t":"pong","ts":…}` | Réponse à `ping`. |
| `{"t":"data","topic":"clock","d":{…}}` | Données d'un topic. |
| `{"t":"error","error":"…"}` | Message invalide. |

## Mode veille

Le serveur calcule l'union des topics abonnés par tous les clients. Un collecteur ne tourne
que si l'un de ses topics est abonné, que son module est activé et que l'application n'est pas
en pause. Aucun client → aucune tâche active → **0 % CPU**.

Le client web se déconnecte automatiquement quand la page est masquée (écran éteint,
onglet en arrière-plan) et se reconnecte au retour.

## Topics

| Topic | Fréquence | Jalon |
|---|---|---|
| `clock` | 1 Hz | 1 |
| `modules` | à chaque changement | 1 |
| `sensors`, `history` | 1 Hz | 2 |
| `htop` | 0,33 Hz | 2 |
| `selfmon` | 1 Hz | 2 |
| `media` | à chaque changement (+ 5 s en lecture) | 4 |
| `audio` | à chaque changement | 4 |
| `fps` | 1 Hz | 7 |

## Contenu des topics

**`sensors`** (1 Hz). Une valeur `null` signifie « inconnu » et s'affiche `--`. Chaque bloc `src`
indique la source qui a fourni chaque valeur.

```json
{
  "cpu": {"name": "AMD Ryzen 7 9800X3D", "cores": 8, "threads": 16, "load": 5.1, "temp": 44.5,
          "clock_mhz": 4700, "power_w": 37.3, "src": {"temp": "Afterburner", "load": "Windows"}},
  "ram": {"used_gb": 15.4, "total_gb": 31.1, "pct": 49.5, "speed_mts": 6000},
  "gpus": [{"id": "10de-2216-40611458-0", "name": "NVIDIA GeForce RTX 3080", "integrated": false,
            "load": 4, "temp": 32, "clock_mhz": 1800, "vram_used_mb": 1830, "vram_total_mb": 10051,
            "vram_pct": 18.2, "power_w": 105, "fan_pct": 0}],
  "gpu": "10de-2216-40611458-0",
  "fps": {"avg": null, "low1": null, "low01": null, "frametime_ms": null, "src": null}
}
```

L'identifiant GPU (`vendor-device-subsys-rang`) reste stable d'un redémarrage à l'autre,
contrairement au LUID Windows.

**`history`** : envoyé une fois à l'abonnement (`series` contient `cpu.load`, `cpu.temp`,
`gpu.load`, `gpu.temp`, `ram.pct`, `vram.pct` et `fps`, du plus ancien au plus récent). Le client
le complète ensuite avec le flux `sensors`. Comme les capteurs dorment sans client, l'historique ne
couvre que les périodes où un écran était connecté.

**`htop`** (toutes les 2,5 s) : `items` contient l'union des 30 premiers groupes d'exécutables
par CPU, par RAM (working set privé) et par disque. Le widget trie et tronque lui-même la liste.

**`selfmon`** (1 Hz) : CPU %, RAM privée et working set de PulseDeck, threads, handles, débit
WebSocket, et coût de chaque module et de chaque source.

## Sources de capteurs (ordre de priorité)

| Module | Fournit | Chargé si… |
|---|---|---|
| `cpu_ram` | charge et fréquence CPU, RAM | toujours (API Windows, quasi gratuit) |
| `afterburner` | températures CPU/GPU, GPU complet, FPS (si RTSS) | MSI Afterburner lancé |
| `hwinfo` | température et consommation CPU | une valeur CPU manque encore |
| `nvml` | GPU NVIDIA complet | le GPU affiché est NVIDIA et une valeur manque |
| `pdh_gpu` | charge et VRAM (tous fabricants) | charge ou VRAM du GPU affiché manquante |
| `d3dkmt` | température, fréquences GPU et mémoire, ventilateur (tr/min) de tout GPU, via Windows | valeur GPU manquante |

Une source n'est **jamais ouverte** si les sources précédentes ont tout fourni, et elle est
refermée après 30 s d'inutilité.

## API HTTP

| Route | Auth | Description |
|---|---|---|
| `GET /dashboard` | — | Page (écran PIN si non authentifié) |
| `GET /editor` | token + 127.0.0.1 | Éditeur HUD |
| `GET /auth?token=…` | token | Lien du QR Code → cookie → redirection |
| `POST /api/login` `{"pin":"123456"}` | — (5 essais / 5 min / IP, 20 au total) | Échange PIN → token |
| `GET /api/session` | — | `{authenticated, local}` |
| `GET /api/status` | token | État serveur et modules |
| `POST /api/modules/{name}` `{"enabled":bool}` | token | Module ON/OFF |
| `POST /api/pause` `{"paused":bool}` | token | Pause globale |
| `GET /api/network` | token + 127.0.0.1 | IP LAN détectées |
| `GET /api/gpus` | token | GPU détectés, réglage et GPU sélectionné |
| `GET /api/dashboard[?template=id]` | token | Template actif, thème par défaut, liste des profils |
| `POST /api/action` `{"template":id,"widget":id}` | token | Déclenche un bouton (action lue dans le template côté PC) |
| `POST /api/media` `{"cmd":"play_pause"\|"next"\|"prev"\|"seek","delta_s":10}` | token | Contrôle de la lecture (SMTC) |
| `POST /api/audio` `{"volume":0-100, "mute_toggle":true, "mic_toggle":true}` | token | Volume général, sourdine, micro |
| `GET /api/media/thumb?v=hash` | token | Pochette du média en cours |
| `GET /api/editor/meta` | token + 127.0.0.1 | Types de widgets, actions, touches autorisées, GPU, profils |
| `PUT /api/editor/templates/{id}` | token + 127.0.0.1 | Enregistre un profil (validé et nettoyé côté serveur) |
| `DELETE /api/editor/templates/{id}` | token + 127.0.0.1 | Supprime un profil utilisateur (un profil livré revient à l'original) |
| `POST /api/editor/active` `{"template":id}` | token + 127.0.0.1 | Profil affiché par défaut sur les téléphones |

**Anti-CSRF** : toute requête `POST`, `PUT` ou `DELETE` doit porter l'en-tête `X-PulseDeck: 1`.
Un site tiers ne peut pas l'ajouter sans pré-vérification CORS, et PulseDeck n'en accorde jamais.

Le topic **`templates`** est publié à chaque enregistrement (`{"changed": id}`) : les dashboards
qui affichent ce profil se rechargent automatiquement.
| `GET /api/templates` · `GET /api/templates/{id}` | token | Profils disponibles / un profil |
| `GET /api/settings` | token | Configuration (sans secrets) |
| `POST /api/settings` `{"sensors.gpu":"auto"\|id, "sensors.history_seconds":120\|300\|900}` | token | Réglages (liste blanche) |
