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
| `media` | événements SMTC | 4 |
| `fps` | 1 Hz | 7 |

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
