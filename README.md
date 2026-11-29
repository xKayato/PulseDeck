# PulseDeck

**Monitoring PC + Stream Deck + contrôle média**, affichés sur n'importe quel téléphone ou
tablette via un simple navigateur (PWA plein écran). **Aucune appli mobile à installer.**

> 🚧 Projet en cours de développement. Ce README sera complété à chaque jalon.

## Principes

- **100 % user-mode** : aucun pilote kernel (pas de WinRing0, InpOut…), aucune injection DLL,
  aucun hook DirectX/Vulkan. Conçu pour cohabiter avec Riot Vanguard, EasyAntiCheat et BattlEye.
- **Ultra-léger** : Python + `aiohttp`, lancé via `pythonw.exe`, sans Electron.
  **Mode veille** : sans client connecté, aucun collecteur ne tourne (0 % CPU).
- **Universel** : CPU Intel/AMD, GPU NVIDIA/AMD/Intel, mono ou multi-GPU, tout est auto-détecté.
  Aucune IP ni aucun identifiant matériel n'est codé en dur.
- **Sécurisé sur le LAN** : uniquement les IP privées, token et PIN générés localement, QR Code
  d'appairage. Aucune commande shell n'est exposée.

## Fonctionnalités prévues

| Jalon | Contenu | État |
|---|---|---|
| 1 | Architecture, serveur aiohttp + WebSocket, sécurité LAN, mode veille | ✅ |
| 2 | Capteurs CPU/GPU/RAM (Afterburner, HWiNFO, NVML, PDH), historique, top processus, auto-monitoring | ⏳ |
| 3 | Dashboard mobile, 5 thèmes, courbes, alertes par seuils, Wake Lock, PWA | ⏳ |
| 4 | Contrôle média SMTC, boutons Stream Deck/macros, pack de 150+ icônes Lucide | ⏳ |
| 5 | Éditeur HUD drag & drop sur PC, templates JSON | ⏳ |
| 6 | PIN/QR Code, systray, installateur Windows, pare-feu, documentation | ⏳ |
| 7 | FPS et 1 % low via PresentMon (optionnel) | ⏳ |

## Démarrage rapide (développement)

Prérequis : Windows 10/11, Python 3.11+.

```powershell
py -3.12 -m venv "$env:LOCALAPPDATA\PulseDeck\venv"
& "$env:LOCALAPPDATA\PulseDeck\venv\Scripts\python.exe" -m pip install -r requirements.txt
& "$env:LOCALAPPDATA\PulseDeck\venv\Scripts\python.exe" -m pulsedeck --debug
```

Le venv est créé **hors du dépôt** (`%LOCALAPPDATA%`), pour ne pas être synchronisé par
OneDrive ou Dropbox.

Au premier lancement, un token et un PIN à 6 chiffres sont générés dans
`%APPDATA%\PulseDeck\config.local.json`. Ce fichier n'est **jamais** commité. Ouvrez ensuite
`http://<ip-du-pc>:8787/dashboard` sur le téléphone et saisissez le PIN.

Tests :

```powershell
& "$env:LOCALAPPDATA\PulseDeck\venv\Scripts\python.exe" -m unittest discover -s tests -t .
```

## Documentation

- [Protocole WebSocket & API](docs/protocol.md)

## Licence

[MIT](LICENSE)
