# Crédits et mentions légales

## Auteur

PulseDeck est un projet open-source de **xKayato**, publié sous [licence MIT](LICENSE).

## Transparence sur l'usage de l'IA

Ce logiciel a été **développé avec l'assistance d'une intelligence artificielle** :

| Usage | Outil | Rôle |
|---|---|---|
| Conception, code, tests, documentation | **Claude** (Anthropic), via Claude Code | Génération du code sous la direction de l'auteur |
| Audit de sécurité | **Claude** (sous-agents, Claude Code) | Revue de code et tests dynamiques locaux ([rapport](docs/security-audit.md)) |

- Les commits produits avec l'IA portent la mention `Co-Authored-By: Claude …` dans l'historique Git.
- L'auteur humain définit les exigences, valide l'architecture, relit et teste les résultats, et
  reste responsable du logiciel publié.
- **PulseDeck ne contient aucune fonctionnalité d'IA.** Il ne génère pas de contenu, n'interagit
  pas avec un modèle et n'envoie aucune donnée à un service d'IA.

> Le règlement européen sur l'IA (UE 2024/1689, art. 50) impose des obligations de transparence
> aux *systèmes d'IA* (chatbots, contenus synthétiques…). PulseDeck n'en est pas un. Cette mention
> est une démarche volontaire de transparence sur la façon dont le code a été produit.

## Polices d'écriture

PulseDeck **n'embarque et ne redistribue aucun fichier de police**. L'interface utilise la pile de
polices système (`system-ui`) : Segoe UI sur Windows, San Francisco sur iOS, Roboto sur Android.
Ces polices sont déjà installées sur l'appareil qui affiche le dashboard, sous la licence de son
système. Aucune police n'est chargée depuis Internet (pas de Google Fonts, pas de CDN).

Si une police est ajoutée un jour, elle devra être sous **SIL Open Font License 1.1** (ou une
licence équivalente qui autorise la redistribution), embarquée localement, et sa licence sera
ajoutée dans `web/fonts/` et listée ci-dessous.

## Composants tiers

| Composant | Utilisation | Licence | Distribué avec PulseDeck |
|---|---|---|---|
| .NET Framework 4.8 (Microsoft) | Environnement d'exécution | Composant de Windows | Non (inclus dans Windows) |
| API Windows (DXGI, DXCore, PDH, SMBIOS, Core Audio, SMTC) | Capteurs, média | Composants de Windows | Non |
| NVIDIA Management Library (`nvml.dll`) | Capteurs GPU NVIDIA | Fournie avec le pilote NVIDIA | Non (chargée à l'exécution si présente) |
| Lucide Icons 1.84.0 (228 icônes) | Boutons, interface | ISC (+ MIT Feather pour une partie) | Oui, avec sa licence |
| Windows Runtime (SMTC, `Microsoft.Windows.SDK.Contracts`) | Contrôle média | Métadonnées de compilation Microsoft | Non (API de Windows) |
| Encodeur QR Code | Appairage | MIT (code propre à PulseDeck, écrit d'après la norme ISO/IEC 18004 et l'algorithme de référence publié par Project Nayuki) | Inclus dans l'exe |
| Intel PresentMon 2.6.0 | Module FPS optionnel | MIT — Copyright (C) 2017-2024 Intel Corporation | Non (téléchargé à la demande depuis les releases officielles, SHA-256 et signature Intel vérifiés, licence copiée à côté) |
| xUnit | Tests (développement uniquement) | Apache 2.0 | Non |

Les textes de licence des composants redistribués sont listés dans
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## Marques

MSI Afterburner, RivaTuner, HWiNFO, NVIDIA, GeForce, AMD, Radeon, Ryzen, Intel, Windows, Riot
Vanguard, Easy Anti-Cheat et BattlEye sont des marques de leurs propriétaires respectifs. Elles ne
sont citées que pour décrire la compatibilité. PulseDeck n'est affilié à aucun de ces éditeurs et
n'est approuvé par aucun d'eux. Les mémoires partagées d'Afterburner et de HWiNFO sont seulement
**lues** ; aucun de leurs fichiers n'est redistribué.

## Confidentialité (RGPD)

PulseDeck ne collecte aucune donnée personnelle, n'a pas de télémétrie, n'utilise pas de cookie
tiers et ne contacte aucun serveur externe. **Seule exception, et seulement si vous l'activez** :
le module Discord échange son jeton d'autorisation avec `discord.com` (OAuth). Votre secret et vos
jetons restent sur votre PC. Les informations vocales (salon, participants) sont lues localement
dans l'application Discord et ne transitent que vers vos propres écrans. Toutes les données restent sur le réseau local, entre
le PC et l'écran de l'utilisateur. Le seul cookie (`pd_token`) est un cookie technique
d'authentification, strictement nécessaire, valable sur le réseau local uniquement.
