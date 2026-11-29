# PulseDeck

**Monitoring PC + Stream Deck + contrôle média**, affichés sur n'importe quel téléphone ou
tablette (Android, iOS, /e/OS…) via un simple navigateur, en plein écran. **Aucune appli mobile à
installer.**

```
 ┌──────────── PC Windows ────────────┐                ┌──── Téléphone / tablette ────┐
 │ PulseDeck.exe (barre des tâches)   │   Wi-Fi local  │ Navigateur (PWA plein écran) │
 │  • capteurs CPU/GPU/RAM/FPS        │ ◄────────────► │  • jauges, courbes, alertes  │
 │  • média Windows (SMTC)            │  HTTP + WS     │  • lecture en cours          │
 │  • audio, raccourcis clavier       │  token / PIN   │  • boutons Stream Deck       │
 │  • éditeur HUD (127.0.0.1)         │                │                              │
 └────────────────────────────────────┘                └──────────────────────────────┘
```

## Points forts

- **Un seul `PulseDeck.exe`, rien à installer** : il s'appuie sur le .NET Framework 4.8, déjà
  présent dans Windows 10 (1903+) et Windows 11. Pas de Python, pas d'Electron, aucun runtime.
- **Compatible anti-cheat** (Riot Vanguard, EasyAntiCheat, BattlEye) : 100 % user-mode, **aucun
  pilote kernel**, **aucune injection** dans les jeux, aucun hook DirectX/Vulkan. Voir
  [docs/anticheat.md](docs/anticheat.md).
- **Ultra-léger** : environ 6 Mo de working set en veille. Sans écran connecté, aucun collecteur ne
  tourne (0 % CPU), et une source de capteurs n'est chargée que si elle apporte une valeur manquante.
- **Universel** : CPU Intel/AMD, GPU NVIDIA/AMD/Intel, iGPU + dGPU, multi-GPU. Tout est auto-détecté
  et le GPU dédié est choisi par défaut. Aucune IP ni aucun matériel codé en dur.
- **Sécurisé** : IP privées uniquement, token de 256 bits et PIN, QR Code d'appairage, anti-CSRF,
  éditeur réservé au PC, actions en liste fermée (**aucune commande shell exposée**). Voir
  [SECURITY.md](SECURITY.md).

## Fonctionnalités

| | |
|---|---|
| **Capteurs** | CPU (charge, température, fréquence, conso, **charge par cœur**), GPU (charge, température, fréquence, fréquence mémoire, VRAM, conso, ventilateur), RAM (Go, %, MT/s), FPS, 1 % et 0,1 % low, temps de frame (Intel PresentMon sans injection, ou Afterburner/RTSS), **réseau** (débit, ping), **disques** (lecture/écriture, activité, espace par lecteur), **système** (uptime, batterie du PC, processus), **batterie du téléphone**, **n'importe quel capteur HWiNFO** (carte mère, ventilateurs, SSD…), heure PC |
| **Sources** | API Windows, MSI Afterburner (mémoire partagée), HWiNFO (mémoire partagée), NVIDIA NVML, compteurs GPU Windows, ACPI, avec repli automatique |
| **Courbes** | Historique 2 / 5 / 15 min à 1 Hz |
| **Top applis** | Façon htop : X premiers par CPU, RAM ou disque, regroupés par exécutable |
| **Auto-monitoring** | Consommation de PulseDeck et coût (ms) de chaque module, avec un interrupteur ON/OFF par module |
| **Média** | Titre, artiste, application, pochette, progression ; lecture/pause, piste, ±10 s, volume (tous navigateurs et lecteurs : Chrome, Firefox, Zen, Edge, Spotify, VLC…) |
| **Stream Deck** | Boutons avec 228 icônes : micro, sourdine, volume par application, média, raccourcis clavier en liste blanche, thème, profil, **macros** (jusqu'à 20 étapes avec pauses) |
| **Mélangeur** | Volume et sourdine de chaque application, sur toutes les sorties (compatible SteelSeries Sonar, Voicemeeter…), et choix de la sortie audio (casque / enceintes) |
| **Lanceurs** | Boutons qui ouvrent une application, un dossier ou un jeu (steam://…), depuis une liste blanche gardée sur le PC |
| **OBS Studio** | Scènes, live, enregistrement, pause, tampon de relecture et sources audio via obs-websocket (local), avec boutons à état (rouge pendant le live) |
| **Profil auto** | Bascule proposée vers le profil d'un jeu quand il passe au premier plan, retour au profil de base à sa fermeture ; chaque écran choisit : demander, toujours ou jamais |
| **Discord** | Statut vocal (salon, participants, qui parle, micro/casque coupés) et boutons micro/casque Discord via l'API locale officielle (configuration unique dans l'éditeur) |
| **Interface** | 5 thèmes (Sombre, Clair, OLED, Néon, Cyberpunk), couleur et sous-titre par widget, alertes par seuils (orange/rouge + pulsation), paysage et portrait, glisser gauche/droite pour changer de profil, plein écran, anti-veille |
| **2e écran** | Fenêtre native plein écran sur un autre moniteur du PC (dessin Windows, sans navigateur) |
| **Éditeur HUD** | Grille drag & drop jusqu'à 48 × 48 cases, propriétés, profils JSON (import/export), aperçu en direct, **coût mesuré de chaque widget avant de l'ajouter** |

## Installation

1. Téléchargez **`PulseDeck.zip`** depuis les
   [Releases](https://github.com/xKayato/PulseDeck/releases) et extrayez-le.
2. Double-cliquez sur **`install.bat`**. L'installateur :
   - copie PulseDeck dans `%LOCALAPPDATA%\Programs\PulseDeck` (aucun droit administrateur) ;
   - ajoute un raccourci au menu Démarrer ;
   - propose le **démarrage automatique** avec Windows ;
   - propose la **règle de pare-feu « réseaux privés uniquement »** (cette étape seule demande les
     droits administrateur) ;
   - propose le **module FPS** optionnel (Intel PresentMon), voir
     [docs/anticheat.md](docs/anticheat.md#module-fps--intel-presentmon-optionnel).
3. Une icône apparaît dans la barre des tâches. Cliquez sur la bulle, ou faites un clic droit →
   **Connecter un téléphone (QR Code)**, puis scannez le code avec le téléphone (même Wi-Fi).

C'est tout. Sur le téléphone, *Ajouter à l'écran d'accueil* donne une icône qui s'ouvre en plein
écran.

> Windows SmartScreen peut avertir au premier lancement : l'exécutable n'est pas signé (projet
> open-source, gratuit). Le code source et le workflow de compilation sont publics dans ce dépôt.

**Désinstaller** : `%LOCALAPPDATA%\Programs\PulseDeck\uninstall.ps1` (clic droit → Exécuter avec
PowerShell). Ajoutez `-RemoveData` pour effacer aussi la configuration, le PIN et les profils.

### Pare-feu Windows (réseaux privés uniquement)

PulseDeck ne doit être joignable que depuis **votre réseau domestique**. Le script
`scripts\firewall-private.ps1`, proposé par l'installateur :

- autorise PulseDeck.exe en TCP sur son port, **profil Privé**, **sous-réseau local** uniquement ;
- **bloque** explicitement PulseDeck sur le **profil Public** (Wi-Fi d'hôtel, de gare…) ;
- supprime les règles créées automatiquement par la fenêtre « Autoriser l'accès » de Windows.

Si votre Wi-Fi domestique est en profil *Public* : Paramètres → Réseau et Internet → votre
connexion → **Type de profil réseau : Privé**. Détails dans [docs/firewall.md](docs/firewall.md).

## Utilisation

### Barre des tâches

| Menu | Rôle |
|---|---|
| **Personnaliser le dashboard…** (ou double-clic) | Éditeur HUD dans le navigateur du PC |
| **Connecter un téléphone (QR Code)…** | QR Code, adresse et PIN |
| Ouvrir le dashboard sur ce PC | Aperçu local |
| Mettre en pause / Reprendre | Suspend toute collecte |
| Démarrer avec Windows | Raccourci dans le dossier Démarrage |
| Sécurité → Nouveau PIN et token… | Révoque tous les écrans appairés |
| À propos | Version, licence, transparence IA |

### Sur un 2e écran du PC (fenêtre native)

Clic droit sur l'icône → **Écran secondaire (fenêtre native)** → choisissez l'écran. PulseDeck
affiche le profil en plein écran sur ce moniteur, **dessiné directement par Windows (GDI+), sans
navigateur**. Environ 10 ms de dessin par seconde au maximum (moins de 1 % d'un cœur), aucun
processus supplémentaire, aucune connexion réseau : les données passent en interne.

- mêmes profils, thèmes, couleurs, seuils d'alerte et icônes que le dashboard web ;
- boutons, macros, commandes média et Discord cliquables (souris ou écran tactile) ;
- **← / →** ou glisser horizontalement pour changer de profil, **Échap** pour fermer ;
- clic droit : profil, thème, « toujours au premier plan » ;
- option **Rouvrir au démarrage** dans le menu de la barre des tâches.

### Sur le téléphone

- **Plein écran** : bouton en haut à droite, ou *Ajouter à l'écran d'accueil* (iOS : Partager →
  Sur l'écran d'accueil). Le bouton ⌃ masque la barre ; un double-toucher la fait réapparaître.
- **Anti-veille** (icône soleil) : utilise l'API *Screen Wake Lock*, que les navigateurs
  n'autorisent qu'en HTTPS. Depuis l'adresse `http://`, PulseDeck propose de rouvrir la page en
  `https://` (même port, certificat créé localement par le PC). La première fois, le navigateur
  affiche un avertissement : *Avancé* → *Accepter le risque et poursuivre*. Si vous refusez,
  un mode de compatibilité (vidéo muette lue en boucle) est tenté.
- **Thème** : propre à chaque écran (mémorisé sur l'appareil).
- **Profils** : liste déroulante en haut.

### Éditeur HUD (sur le PC)

Accessible **uniquement depuis le PC** (`127.0.0.1`) :

- **grille** drag & drop : déplacer un widget, tirer le coin pour le redimensionner, flèches du
  clavier pour un placement fin (Maj + flèches pour la taille) ;
- **aperçu en direct** avec les vraies valeurs et le thème choisi ;
- **propriétés** : métrique, seuils d'alerte, GPU, top X, courbes, boutons (icône, couleur, action,
  raccourci) ;
- **profils** : nouveau, dupliquer, importer et exporter en JSON, profil par défaut ;
- `Ctrl+S` enregistre ; les téléphones qui affichent ce profil se rechargent automatiquement.

Fermé, l'éditeur ne consomme rien. Format des profils : [docs/templates.md](docs/templates.md).

### Capteurs : quelles sources ?

Sans logiciel tiers, PulseDeck fournit la charge et la fréquence CPU, la RAM, ainsi que la charge
et la VRAM GPU (tous fabricants). Les **températures CPU** demandent l'accès à des registres
matériels, qui n'existe pas en user-mode : PulseDeck lit alors les valeurs que publie un outil déjà
installé, **sans rien y injecter** :

| Outil | Fournit | Réglage |
|---|---|---|
| **Intel PresentMon** (module FPS) | FPS, 1 % low, 0,1 % low, **sans injection** | `install.ps1 -Fps`, puis reconnexion à Windows |
| **MSI Afterburner** | Températures CPU/GPU, GPU complet, FPS (avec RTSS) | Rien : lu automatiquement |
| **HWiNFO** | Température et consommation CPU, et **n'importe quel capteur** à choisir dans l'éditeur (carte mère, ventilateurs, SSD, hotspot GPU…) | *Settings → Shared Memory Support* |
| Pilote NVIDIA | GPU NVIDIA complet (NVML) | Rien |

Le widget *Auto-monitoring* (profil **Diagnostic**) montre quelle source est utilisée et ce qu'elle
coûte. Les capteurs réseau, disques, système et par cœur ne sont lus que si un écran les affiche.
Le ping vise votre box par défaut ; pour mesurer un serveur Internet, renseignez
`"sensors": { "ping_host": "1.1.1.1" }` dans `config.local.json`.

## Compiler (développeurs)

Prérequis : Windows 10/11 et le [SDK .NET](https://dotnet.microsoft.com/download) (8 ou plus),
nécessaire uniquement pour compiler.

```powershell
dotnet build src/PulseDeck/PulseDeck.csproj -c Release
.\src\PulseDeck\bin\Release\PulseDeck.exe --console --debug
dotnet test PulseDeck.slnx -c Release
```

Le workflow GitHub Actions compile, teste et publie `PulseDeck.zip` à chaque tag `v*`.

```
src/PulseDeck/          Exe (.NET Framework 4.8, C#)
  Core/                 Config, JSON, journal, scheduler (mode veille), historique, templates
  Net/                  Serveur HTTP/1.1 + WebSocket natifs, sécurité, routes, hub
  Sensors/              GPU (DXGI/DXCore), Afterburner, HWiNFO, NVML, PDH, SMBIOS
  Collectors/           Capteurs, processus, média, audio, auto-monitoring
  Media/  Actions/      SMTC, Core Audio, SendInput (liste blanche), actions des boutons
  Pairing/  Tray/       QR Code, barre des tâches, démarrage automatique
web/                    Frontend Vanilla HTML/CSS/JS (100 % local, aucun CDN)
templates/              Profils livrés (JSON)
scripts/                Pare-feu ; scripts/dev : génération des icônes
tests/PulseDeck.Tests/  Tests xUnit
```

## Documentation

- [Compatibilité anti-cheat](docs/anticheat.md)
- [Pare-feu et réseau](docs/firewall.md)
- [Protocole WebSocket & API](docs/protocol.md)
- [Templates de dashboard](docs/templates.md)
- [Politique de sécurité](SECURITY.md)
- [Crédits, polices, marques et composants tiers](CREDITS.md)

## Transparence IA

PulseDeck est **développé avec l'assistance de l'IA** (Claude d'Anthropic, via Claude Code ; audits
de sécurité avec Claude et Gemini). L'auteur définit, valide et teste le résultat. Le logiciel ne
contient lui-même **aucune fonctionnalité d'IA**. Détails dans [CREDITS.md](CREDITS.md).

## Confidentialité

Aucune télémétrie, aucune donnée personnelle collectée. Tout reste entre votre PC et votre écran,
sur votre réseau local. Seule exception, optionnelle : le module Discord échange son jeton
d'autorisation avec discord.com (voir [CREDITS.md](CREDITS.md)).

## Feuille de route

| Jalon | Contenu | État |
|---|---|---|
| 1 | Architecture, serveur HTTP + WebSocket natif, sécurité LAN, mode veille | ✅ |
| 2 | Capteurs, historique, top processus, auto-monitoring | ✅ |
| 3 | Dashboard mobile, 5 thèmes, courbes, alertes, anti-veille, PWA | ✅ |
| 4 | Média SMTC, boutons Stream Deck, 228 icônes | ✅ |
| 5 | Éditeur HUD, templates JSON | ✅ |
| 6 | QR Code, barre des tâches, installateur, pare-feu, documentation | ✅ |
| 7 | FPS et 1 % low via PresentMon (optionnel) | ✅ |
| 8 | Fenêtre native, macros, Discord, HTTPS local, nouveaux capteurs, mélangeur, lanceurs, OBS, profil auto | ✅ |
| — | Audit de sécurité complet | ⏳ |

## Licence

[MIT](LICENSE)
