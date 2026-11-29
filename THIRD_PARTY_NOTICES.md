# Avis de licences tierces

PulseDeck redistribue les composants tiers suivants. Leurs licences complètes sont fournies avec
les fichiers concernés.

## Lucide Icons — lucide-static 1.84.0

- **Fichiers** : `web/icons/lucide/icons.json` (228 icônes sélectionnées, converties en données
  JSON par `scripts/dev/build-icons.ps1`, sans modification des tracés)
- **Licence** : ISC — Copyright (c) 2026 Lucide Icons and Contributors
- **Texte complet** : [`web/icons/lucide/LICENSE`](web/icons/lucide/LICENSE)
- **Source** : https://lucide.dev — paquet npm `lucide-static@1.84.0` (empreinte SHA-512 vérifiée
  à l'intégration ; empreinte SHA-256 du bundle dans `web/icons/lucide/SHA256SUMS`)

Certaines icônes Lucide dérivent du projet **Feather** et sont aussi soumises à la licence MIT —
Copyright (c) 2013-present Cole Bemis. Le texte de cette licence et la liste des icônes concernées
figurent dans le même fichier `LICENSE`.

## Composants à venir

**Intel PresentMon 2.6.0** (MIT, Copyright (C) 2017-2024 Intel Corporation) n'est pas redistribué
dans le dépôt ni dans l'archive. `scripts/fps-setup.ps1` le télécharge à la demande depuis
https://github.com/GameTechDev/PresentMon/releases, vérifie son empreinte SHA-256 et sa signature
Intel, et place sa licence (`LICENSE.txt`) à côté de l'exécutable.

Le QR Code d'appairage est produit par un encodeur écrit pour PulseDeck (licence MIT du projet),
sans bibliothèque tierce.
