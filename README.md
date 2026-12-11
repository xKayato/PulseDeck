<p align="center">
  <img src="docs/images/banner.svg" alt="PulseDeck — monitoring PC et Stream Deck sur votre téléphone" width="100%">
</p>

<p align="center">
  <a href="https://github.com/xKayato/PulseDeck/releases/latest"><img alt="Dernière version" src="https://img.shields.io/github/v/release/xKayato/PulseDeck?label=version&color=4f8cff"></a>
  <img alt="Windows 10 et 11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-2ecc9a">
  <img alt="100 % user-mode" src="https://img.shields.io/badge/user--mode-100%25-ffb547">
  <a href="LICENSE"><img alt="Licence MIT" src="https://img.shields.io/badge/licence-MIT-b06bff"></a>
  <a href="docs/security-audit.md"><img alt="Audit de sécurité" src="https://img.shields.io/badge/audit%20s%C3%A9curit%C3%A9-0%20critique-2ecc9a"></a>
</p>

<p align="center">
  <b>Transformez n'importe quel téléphone ou tablette en tableau de bord pour votre PC :</b><br>
  températures, FPS, courbes, boutons « Stream Deck », lecteur multimédia, mélangeur audio, OBS, Discord…<br>
  Dans un simple navigateur, <b>sans application mobile</b>, et sans rien injecter dans vos jeux.
</p>

<p align="center">
  <a href="https://github.com/xKayato/PulseDeck/releases/latest/download/PulseDeck-Setup.exe"><b>⬇️ Télécharger PulseDeck-Setup.exe</b></a>
  &nbsp;·&nbsp; <a href="#installation">Installation</a>
  &nbsp;·&nbsp; <a href="#fonctionnalités">Fonctionnalités</a>
  &nbsp;·&nbsp; <a href="SECURITY.md">Sécurité</a>
</p>

---

<p align="center">
  <img src="docs/images/dashboard-gaming.png" alt="Profil Gaming : jauges de température et de charge, FPS, horloge, courbes et cartes GPU et mémoire" width="100%">
</p>

<table>
  <tr>
    <td width="34%" align="center"><img src="docs/images/dashboard-portrait.png" alt="Profil Gaming portrait sur un téléphone" width="100%"><br><sub>Téléphone debout à côté du clavier</sub></td>
    <td width="66%" align="center">
      <img src="docs/images/dashboard-streamdeck.png" alt="Profil Stream Deck à 15 touches" width="100%"><br><sub>Stream Deck : 15 touches, 228 icônes, macros</sub><br><br>
      <img src="docs/images/dashboard-temperatures.png" alt="Profil Températures et overclocking avec charge par cœur" width="100%"><br><sub>Températures, fréquences et charge par cœur</sub>
    </td>
  </tr>
</table>

<p align="center">
  <img src="docs/images/editor.png" alt="Éditeur HUD sur le PC : palette de widgets, aperçu en direct, coût de chaque widget" width="100%"><br>
  <sub>L'éditeur sur le PC : glisser-déposer, aperçu en direct et coût de chaque widget avant de l'ajouter</sub>
</p>

## Pourquoi PulseDeck ?

- **Aucune appli à installer sur le téléphone.** Un QR Code, et le navigateur affiche votre tableau de
  bord en plein écran (Android, iPhone, tablette, vieux téléphone…).
- **Compatible anti-cheat** (Riot Vanguard, EasyAntiCheat, BattlEye) : 100 % user-mode, **aucun pilote**,
  **aucune injection** dans les jeux, aucun hook DirectX/Vulkan. Voir [docs/anticheat.md](docs/anticheat.md).
- **Ultra-léger** : environ 6 Mo de mémoire en veille et **0 % de CPU quand aucun écran n'est connecté**.
  Chaque source de données ne tourne que si un écran l'affiche, et l'éditeur indique le coût de chaque
  widget avant de l'ajouter.
- **Universel** : CPU Intel/AMD, GPU NVIDIA/AMD/Intel, iGPU + dGPU, multi-GPU, tout est détecté automatiquement.
- **Sécurisé** : réseau local uniquement, token de 256 bits et PIN, éditeur réservé au PC, actions en liste
  fermée. [Audit de sécurité](docs/security-audit.md) : 0 faille critique ou haute.
- **Libre et sans pistage** : licence MIT, aucune télémétrie, rien ne quitte votre réseau.

## Fonctionnalités

| | |
|---|---|
| 🌡️ **Capteurs** | CPU (charge, température, fréquence, conso, charge par cœur), GPU (charge, température, fréquences, VRAM, conso, ventilateur), RAM, **FPS, 1 % et 0,1 % low, temps de frame**, réseau (débit, ping), disques (activité, espace), système (uptime, batterie), batterie du téléphone, et **n'importe quel capteur HWiNFO** (carte mère, ventilateurs, SSD…) |
| 📈 **Courbes et alertes** | Historique jusqu'à 15 min, seuils orange/rouge par widget, top des applications façon *htop* |
| 🎛️ **Stream Deck** | Boutons avec 228 icônes : micro, sourdine, volume, média, raccourcis clavier (liste blanche), **macros**, **lancement d'applications et de jeux** (`steam://…`), changement de profil ou de thème |
| 🎵 **Média** | Titre, artiste, pochette et progression de ce qui joue sur le PC (Spotify, navigateurs, VLC…), avec lecture/pause, piste suivante, ±10 s |
| 🔊 **Mélangeur audio** | Volume et sourdine **par application**, choix de la sortie (casque / enceintes), compatible SteelSeries Sonar et Voicemeeter |
| 🔴 **OBS Studio** | Scènes, live, enregistrement, replay, sources audio, avec boutons à état (rouge pendant le live) |
| 🎧 **Discord** | Salon vocal, qui parle, micro et casque coupés, boutons micro/casque (API locale officielle) |
| 🎮 **Profil auto** | Propose le profil d'un jeu quand il passe au premier plan, puis revient au profil de base à sa fermeture |
| 🖥️ **2e écran du PC** | Fenêtre native plein écran ou flottante, dessinée par Windows **sans navigateur** |
| 🎨 **Interface** | 5 thèmes (Sombre, Clair, OLED, Néon, Cyberpunk), couleur par widget, paysage et portrait, glisser pour changer de profil, anti-veille |
| ✏️ **Éditeur** | Grille glisser-déposer jusqu'à 48 × 48 cases, aperçu en direct, profils JSON (import/export), **14 profils prêts à l'emploi** |

## Installation

1. Téléchargez **[PulseDeck-Setup.exe](https://github.com/xKayato/PulseDeck/releases/latest/download/PulseDeck-Setup.exe)**
   (Windows 10 ou 11, rien d'autre à installer).
2. Lancez-le et cliquez sur **Installer**. Installation pour votre compte, **sans droits administrateur**,
   dans `%LOCALAPPDATA%\Programs\PulseDeck`. Options : démarrage avec Windows, raccourcis, pare-feu.
3. Une icône apparaît dans la barre des tâches : clic droit → **Connecter un téléphone (QR Code)**, puis
   scannez le code avec le téléphone, connecté au **même Wi-Fi**.

Sur le téléphone, *Ajouter à l'écran d'accueil* donne une icône qui s'ouvre en plein écran.

> **Avertissement Windows SmartScreen** : l'installateur n'est pas signé (projet libre et gratuit). Cliquez
> sur *Informations complémentaires* → *Exécuter quand même*. Le code source et la compilation sont publics
> dans ce dépôt.

<details>
<summary><b>Autres méthodes : archive ZIP, installation silencieuse, désinstallation</b></summary>

- **Archive** : téléchargez `PulseDeck.zip` depuis les [Releases](https://github.com/xKayato/PulseDeck/releases),
  extrayez-le et lancez `install.bat`.
- **Installation silencieuse** : `PulseDeck-Setup.exe /silent` (options : `/nostartup`, `/nolaunch`).
- **Désinstaller** : *Paramètres → Applications installées → PulseDeck*, ou
  `%LOCALAPPDATA%\Programs\PulseDeck\uninstall.ps1`. Ajoutez `-RemoveData` pour effacer aussi la
  configuration, le PIN et vos profils.
- **Module FPS** (optionnel, Intel PresentMon, sans injection) : `scripts\fps-setup.ps1` dans le dossier
  d'installation, voir [docs/anticheat.md](docs/anticheat.md#module-fps--intel-presentmon-optionnel).

</details>

### Le téléphone n'arrive pas à se connecter ?

- **Même Wi-Fi** : le téléphone doit être sur le même réseau que le PC.
- **Réseau « Public »** : Windows classe souvent le réseau de la maison en *Public*. PulseDeck accepte
  automatiquement les vraies cartes réseau (Ethernet, Wi-Fi) même dans ce cas, comme les applis de partage
  local ; les VPN et cartes virtuelles restent exclus. Si le pare-feu bloque encore, PulseDeck affiche une
  notification : cliquez dessus pour l'autoriser (confirmation administrateur). Réglage : icône PulseDeck →
  **Réseaux en profil Public**.
- Au premier lancement, Windows peut demander d'autoriser PulseDeck : cochez les réseaux proposés.

Détails dans [docs/firewall.md](docs/firewall.md).

## Utilisation

<details open>
<summary><b>Barre des tâches</b></summary>

| Menu | Rôle |
|---|---|
| **Personnaliser le dashboard…** (ou double-clic) | Éditeur sur le PC |
| **Connecter un téléphone (QR Code)…** | QR Code, adresse et PIN |
| Écran secondaire (fenêtre native) | Plein écran sur un autre moniteur, ou fenêtre flottante (F11) |
| Mettre en pause / Reprendre | Suspend toute collecte |
| Démarrer avec Windows | Lancement automatique, discret |
| Sécurité → Nouveau PIN et token… | Déconnecte tous les écrans appairés |

</details>

<details>
<summary><b>Sur le téléphone</b></summary>

- **Plein écran** : bouton en haut à droite. Le bouton ⌃ masque la barre ; un double-toucher la fait revenir.
- **Changer de profil** : liste en haut, ou glisser vers la gauche ou la droite.
- **Anti-veille** (icône soleil) : les navigateurs ne l'autorisent qu'en HTTPS. PulseDeck propose de rouvrir la
  page en `https://` (même port, certificat créé par votre PC). La première fois : *Avancé* → *Accepter le risque*.
- **Thème** : propre à chaque écran.

</details>

<details>
<summary><b>Éditeur (sur le PC uniquement)</b></summary>

- grille glisser-déposer, coin pour redimensionner, flèches pour un placement fin, **Suppr** pour retirer ;
- aperçu en direct avec les vraies valeurs, et **coût de chaque widget** sur le PC ;
- propriétés : métrique, seuils d'alerte, couleur, sous-titre, actions des boutons, macros ;
- boutons en haut : **OBS**, **Discord**, **Profil auto**, gestion des **applications lançables** ;
- profils : nouveau, dupliquer, importer et exporter en JSON (format : [docs/templates.md](docs/templates.md)) ;
- `Ctrl+S` enregistre ; les téléphones se mettent à jour tout seuls.

</details>

<details>
<summary><b>Les 14 profils fournis</b></summary>

Gaming paysage · Gaming compact · Gaming portrait · Monitoring complet · Diagnostic · Bureau & Média ·
Streamer (OBS) · Réseau & disques · Stream Deck 15 touches · Horloge de chevet · Tablette complète ·
Bandeau 2e écran · Températures & OC · Musique & audio.

</details>

### Capteurs : quelles sources ?

Sans logiciel tiers, PulseDeck lit la charge et la fréquence CPU, la RAM, le réseau, les disques et, pour
**tout GPU (AMD, NVIDIA, Intel)**, la charge, la VRAM, la **température**, les **fréquences** et le
**ventilateur**, via les mêmes données Windows que le Gestionnaire des tâches. La **température et la
consommation du CPU** demandent un accès matériel impossible en user-mode : PulseDeck les lit alors dans un
outil déjà installé, **sans rien y injecter** (sinon il affiche « -- » plutôt qu'une valeur approximative) :

| Outil | Fournit | Réglage |
|---|---|---|
| **MSI Afterburner** | Températures CPU/GPU, GPU complet, FPS (avec RTSS) | Rien : lu automatiquement |
| **HWiNFO** | Température et conso CPU, et n'importe quel capteur au choix | *Settings → Shared Memory Support* |
| **Intel PresentMon** | FPS, 1 % et 0,1 % low, temps de frame, sans injection | Module FPS optionnel |
| Pilote NVIDIA | GPU NVIDIA complet, dont la consommation en watts (NVML) | Rien |
| Windows (WDDM) | Température, fréquences et ventilateur de tout GPU | Rien |

Le profil **Diagnostic** montre quelle source est utilisée et ce qu'elle coûte.
Les disques surveillés se choisissent depuis l'icône PulseDeck → **Disques surveillés…** (ou le bouton
**Disques** de l'éditeur) : un disque décoché n'est jamais interrogé, ce qui laisse un disque dur se mettre en veille.

## Sécurité et vie privée

- Accessible **uniquement depuis votre réseau local** (IP privées, réseaux en profil Privé).
- Appairage par **QR Code** (token de 256 bits) ou **PIN** à 6 chiffres limité contre les essais répétés.
- **Éditeur réservé au PC** : un téléphone peut seulement lire les données et appuyer sur les boutons
  enregistrés, jamais exécuter une commande.
- **Aucune télémétrie.** Seule connexion Internet, optionnelle : l'autorisation Discord avec discord.com.
- [Politique de sécurité](SECURITY.md) · [Rapport d'audit](docs/security-audit.md)

## Compiler (développeurs)

Prérequis : Windows 10/11 et le [SDK .NET](https://dotnet.microsoft.com/download) 8 ou plus (pour compiler uniquement).

```powershell
dotnet test PulseDeck.slnx -c Release
dotnet build src/PulseDeck.Setup -c Release   # PulseDeck.exe + PulseDeck-Setup.exe
.\src\PulseDeck\bin\Release\PulseDeck.exe --console --debug
```

`--port N` lance une instance de test à côté de la vraie ; `--safe-actions` valide les actions sans les exécuter.

```
src/PulseDeck/          Application (.NET Framework 4.8, C#) : serveur HTTP/WebSocket, capteurs, actions
src/PulseDeck.Setup/    Installateur autonome (PulseDeck-Setup.exe)
web/                    Interface Vanilla HTML/CSS/JS (100 % locale, aucun CDN)
templates/              Profils livrés (JSON)
tests/PulseDeck.Tests/  Tests xUnit
```

Documentation : [anti-cheat](docs/anticheat.md) · [pare-feu](docs/firewall.md) ·
[protocole et API](docs/protocol.md) · [profils](docs/templates.md) · [crédits](CREDITS.md)

## Transparence IA

PulseDeck est **développé avec l'assistance de l'IA** (Claude d'Anthropic, via Claude Code, y compris pour
l'audit de sécurité). L'auteur définit, valide et teste le résultat. Le logiciel ne contient lui-même
**aucune fonctionnalité d'IA**. Détails dans [CREDITS.md](CREDITS.md).

## Licence

[MIT](LICENSE) — icônes [Lucide](https://lucide.dev) (ISC). Les marques citées appartiennent à leurs propriétaires.
