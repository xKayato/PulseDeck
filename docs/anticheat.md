# Compatibilité anti-cheat

PulseDeck est conçu pour tourner pendant que vous jouez à des jeux protégés par **Riot Vanguard**,
**Easy Anti-Cheat** ou **BattlEye**, sans risque d'écran bleu ni de bannissement.

## Ce que PulseDeck ne fait jamais

| Technique à risque | PulseDeck |
|---|---|
| Pilote kernel (WinRing0, InpOut, RTCore…) | **Aucun.** Rien n'est installé dans le noyau. |
| Injection DLL dans le jeu (RTSS, overlays) | **Aucune.** PulseDeck n'ouvre aucun processus de jeu. |
| Hook DirectX / Vulkan / OpenGL | **Aucun.** |
| Lecture de la mémoire du jeu | **Aucune.** |
| Élévation administrateur | **Jamais** (manifeste `asInvoker`). |

## Ce que PulseDeck utilise (API Windows publiques, user-mode)

- Compteurs de performance Windows (PDH), `GetSystemTimes`, `GlobalMemoryStatusEx`
- `NtQuerySystemInformation` (liste des processus, sans ouvrir de handle)
- DXGI / DXCore (liste des cartes graphiques)
- NVIDIA NVML (bibliothèque officielle du pilote)
- Table SMBIOS du firmware (vitesse RAM, lue une fois)
- **Lecture seule** des mémoires partagées publiées par MSI Afterburner et HWiNFO
- SMTC (contrôle média Windows) et Core Audio (volume, micro)
- `SendInput` pour les raccourcis clavier (liste blanche), uniquement quand vous touchez un bouton

## Points d'attention

- **Les outils tiers ont leurs propres pilotes.** PulseDeck lit seulement ce que MSI Afterburner ou
  HWiNFO publient. Pour lire les températures, ces logiciels chargent leur propre pilote. Certains
  anti-cheats (notamment Vanguard) ont déjà bloqué certaines versions de ces pilotes. Leur
  compatibilité dépend d'eux, pas de PulseDeck. Sans eux, PulseDeck fonctionne avec les seules API
  Windows (sans température CPU).
- **RTSS** (fourni avec Afterburner) injecte une DLL dans les jeux pour mesurer les FPS. PulseDeck
  affiche les FPS d'Afterburner seulement si RTSS est actif, et ne l'active jamais. Pour des FPS
  **sans injection**, utilisez le module PresentMon (ci-dessous).

## Module FPS : Intel PresentMon (optionnel)

PresentMon est l'outil officiel d'Intel (licence MIT, binaire signé par Intel). Il mesure les FPS en
lisant les **événements ETW** que Windows émet à chaque image présentée (DXGI, DxgKrnl). Il
n'injecte rien dans les jeux et ne lit pas leur mémoire : c'est la méthode employée par les outils
de mesure de performance grand public.

- Installation : `install.ps1 -Fps` ou `scripts\fps-setup.ps1`. Le script télécharge la version
  figée depuis GitHub, vérifie l'empreinte SHA-256 et la signature Intel, puis ajoute votre compte au
  groupe Windows « Utilisateurs du journal de performances ». C'est le droit nécessaire pour lire les
  événements ETW sans être administrateur. Il prend effet après une reconnexion à Windows.
- Module actif par défaut, mais lancé **uniquement** si PresentMon est installé, qu'un écran
  affiche un widget FPS et qu'Afterburner
  ne fournit pas déjà les FPS. Arrêté 5 secondes après la fermeture du widget (session ETW fermée
  proprement, processus lié à PulseDeck par un « job » Windows).
- Cible : l'application au premier plan si elle affiche des images, sinon la plus active.
- FPS moyen sur 1 s, 1 % low et 0,1 % low (99e et 99,9e centiles des temps d'image sur 10 s).
- Retirer le droit ETW : `Remove-LocalGroupMember -SID S-1-5-32-559 -Member $env:USERNAME`
  (PowerShell administrateur).
- **SendInput** : certains jeux en plein écran, ou lancés en administrateur, ignorent les touches
  simulées (protection UIPI de Windows). Les boutons micro, volume et média n'en dépendent pas : ils
  passent par les API audio et média de Windows.

> Aucun éditeur d'anti-cheat ne certifie de logiciel tiers. PulseDeck s'en tient strictement aux
> API publiques et documentées que les outils de monitoring grand public utilisent couramment.
