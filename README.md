# PulseDeck

**Monitoring PC + Stream Deck + contrôle média**, affichés sur n'importe quel téléphone ou
tablette via un simple navigateur (PWA plein écran). **Aucune appli mobile à installer.**

> 🚧 Projet en cours de développement. Ce README sera complété à chaque jalon.

## Principes

- **Un seul `PulseDeck.exe`, rien à installer** : il utilise le .NET Framework 4.8, déjà présent
  sur Windows 10 (1903+) et Windows 11. Pas de Python, pas d'Electron, pas de runtime.
- **100 % user-mode** : aucun pilote kernel (pas de WinRing0, InpOut…), aucune injection DLL,
  aucun hook DirectX/Vulkan. Conçu pour cohabiter avec Riot Vanguard, EasyAntiCheat et BattlEye.
- **Ultra-léger** : serveur HTTP/WebSocket natif. **Mode veille** : sans client connecté, aucun
  collecteur ne tourne (0 % CPU).
- **Universel** : CPU Intel/AMD, GPU NVIDIA/AMD/Intel, mono ou multi-GPU, tout est auto-détecté.
  Aucune IP ni aucun identifiant matériel n'est codé en dur.
- **Sécurisé sur le LAN** : uniquement les IP privées, token et PIN générés localement, QR Code
  d'appairage. Aucune commande shell n'est exposée.

## Feuille de route

| Jalon | Contenu | État |
|---|---|---|
| 1 | Architecture, serveur HTTP + WebSocket natif, sécurité LAN, mode veille, systray | ✅ |
| 2 | Capteurs CPU/GPU/RAM (Afterburner, HWiNFO, NVML, PDH), historique, top processus, auto-monitoring | ✅ |
| 3 | Dashboard mobile, 5 thèmes, courbes, alertes par seuils, Wake Lock, PWA | ✅ |
| 4 | Contrôle média SMTC, boutons Stream Deck/macros, pack de 150+ icônes Lucide | ✅ |
| 5 | Éditeur HUD drag & drop sur PC, templates JSON | ✅ |
| 6 | PIN/QR Code, menu systray complet, installateur, pare-feu, documentation | ⏳ |
| 7 | FPS et 1 % low via PresentMon (optionnel) | ⏳ |

## Compiler (développeurs)

Prérequis : Windows 10/11 et le [SDK .NET](https://dotnet.microsoft.com/download) (8 ou plus).
Le SDK sert uniquement à compiler : l'exe produit cible .NET Framework 4.8 et tourne sans lui.

```powershell
dotnet build src/PulseDeck/PulseDeck.csproj -c Release
.\src\PulseDeck\bin\Release\PulseDeck.exe --console --debug
```

Tests :

```powershell
dotnet test PulseDeck.slnx -c Release
```

Au premier lancement, un token et un PIN à 6 chiffres sont générés dans
`%APPDATA%\PulseDeck\config.local.json`. Ce fichier n'est **jamais** commité. Ouvrez ensuite
`http://<ip-du-pc>:8787/dashboard` sur le téléphone et saisissez le PIN.

Au premier lancement, Windows demande s'il faut autoriser PulseDeck sur le réseau : cochez
**uniquement « Réseaux privés »**.

## Personnaliser (éditeur HUD sur le PC)

Clic droit sur l'icône PulseDeck de la barre des tâches → **Personnaliser le dashboard…** (ou
double-clic sur l'icône). L'éditeur s'ouvre dans votre navigateur, **uniquement sur ce PC**
(`127.0.0.1`) :

- **grille** drag & drop : déplacer un widget, tirer le coin pour le redimensionner, flèches du
  clavier pour un placement fin (Maj + flèches pour la taille) ;
- **aperçu en direct** avec les vraies valeurs du PC et le thème choisi ;
- **propriétés** de chaque widget : métrique, seuils d'alerte, GPU, nombre et tri du top
  processus, durée des courbes, boutons (icône parmi 228, couleur, action, raccourci) ;
- **profils** : nouveau, dupliquer, importer et exporter en JSON, définir le profil par défaut ;
- `Ctrl+S` enregistre ; les téléphones qui affichent ce profil se rechargent tout seuls.

Fermé, l'éditeur ne consomme rien.

## Sur le téléphone

- **Plein écran** : bouton en haut à droite, ou *Ajouter à l'écran d'accueil* (iOS : Partager →
  Sur l'écran d'accueil). Le bouton ⌃ masque la barre ; un double-toucher la fait réapparaître.
- **Anti-veille** (icône soleil) : utilise l'API *Screen Wake Lock* quand le navigateur l'autorise.
  Cette API exige un contexte sécurisé (HTTPS), ce qui n'est pas le cas de l'adresse `http://` du
  réseau local. PulseDeck bascule alors sur un mode de compatibilité : une vidéo muette générée
  localement et lue en boucle. Si l'écran s'éteint quand même, allongez le délai de mise en veille
  du téléphone.
- **Thème** : propre à chaque écran (mémorisé sur l'appareil).
- **Profils** : liste déroulante en haut. Le format est décrit dans
  [docs/templates.md](docs/templates.md).

## Arborescence

```
src/PulseDeck/          Exe (.NET Framework 4.8, C#)
  Core/                 Config, JSON, journal, chemins, scheduler (mode veille)
  Net/                  Serveur HTTP/1.1 + WebSocket natifs, sécurité, routes, hub
  Collectors/           Collecteurs de données (un module = un collecteur)
  Tray/                 Icône de la barre des tâches
web/                    Frontend Vanilla HTML/CSS/JS (100 % local, aucun CDN)
templates/              Profils de dashboard JSON
tests/PulseDeck.Tests/  Tests xUnit
docs/                   Documentation technique
```

## Transparence IA

PulseDeck est **développé avec l'assistance de l'IA** (Claude d'Anthropic, via Claude Code ; audits
de sécurité avec Claude et Gemini). L'auteur définit, valide et teste le résultat. Le logiciel ne
contient lui-même **aucune fonctionnalité d'IA**. Détails dans [CREDITS.md](CREDITS.md).

## Confidentialité

Aucune télémétrie, aucune donnée personnelle collectée, aucune connexion à Internet. Tout reste
entre votre PC et votre écran, sur votre réseau local.

## Documentation

- [Protocole WebSocket & API](docs/protocol.md)
- [Templates de dashboard](docs/templates.md)
- [Politique de sécurité](SECURITY.md)
- [Crédits, polices, marques et composants tiers](CREDITS.md)

## Licence

[MIT](LICENSE)
