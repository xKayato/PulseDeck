# Politique de sécurité

## Signaler une vulnérabilité

Merci de **ne pas ouvrir d'issue publique** pour une faille. Utilisez le signalement privé de
GitHub : onglet *Security* → *Report a vulnerability* du dépôt. Indiquez la version, les étapes
de reproduction et l'impact. Une réponse est visée sous 7 jours.

## Modèle de menace

PulseDeck expose un serveur HTTP/WebSocket **sur le réseau local uniquement**.

| Attaquant | Protection |
|---|---|
| Internet | Seules les IP privées sont acceptées (`127.0.0.0/8`, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `::1`). Le socket est fermé avant toute lecture. Règle de pare-feu limitée au profil *Privé*. |
| Appareil du même Wi-Fi sans identifiants | Token aléatoire de 256 bits obligatoire pour le WebSocket et l'API. PIN à 6 chiffres limité à 5 essais / 5 min par IP et 20 au total. |
| Site web malveillant (CSRF, DNS rebinding) | En-tête `Host` restreint aux IP et noms locaux, `Origin` vérifié sur le WebSocket, cookie `HttpOnly` et `SameSite=Strict`, CSP `default-src 'self'`, `X-Frame-Options: DENY`. |
| Accès à l'éditeur depuis le réseau | `/editor`, l'API d'édition et le QR Code d'appairage sont réservés à `127.0.0.1`. |
| Requêtes forgées depuis un navigateur (CSRF) | En-tête `X-PulseDeck` obligatoire sur toute requête qui modifie quelque chose. |
| Boutons détournés | Le téléphone désigne un bouton ; l'action est relue dans le profil enregistré sur le PC, validée contre une liste fermée. |
| Exécution de code à distance | **Aucune** commande shell n'est exposée. Les actions (jalon 4) passent par une liste blanche fermée. |

## Principes

- **100 % user-mode** : aucun pilote kernel, aucune injection, aucune élévation (`asInvoker`).
- **Secrets** : générés localement (CSPRNG), stockés dans `%APPDATA%\PulseDeck\config.local.json`,
  jamais commités et jamais écrits dans les journaux.
- **Comparaisons** du token et du PIN en temps constant.
- **Limites** : 16 Ko d'en-têtes, 2 Mo de corps, 16 Ko par message WebSocket, 64 connexions
  simultanées, délais d'inactivité, profondeur JSON bornée.
- **Fichiers statiques** servis uniquement depuis `web/`, protégés contre la remontée de dossier.
- **Dépendances** : aucune dépendance NuGet à l'exécution.
- **Actions des boutons** : liste fermée. Le téléphone n'envoie jamais d'action : il désigne un bouton
  (profil + identifiant) et le PC exécute l'action enregistrée dans le profil.
- **Lancement d'applications** : seule action qui ouvre un programme. La cible (programme `.exe`,
  raccourci `.lnk`/`.url`, dossier, ou adresse `steam://`, `https://`… d'une liste de schémas autorisés)
  est choisie dans l'éditeur local et gardée dans la config du PC ; le bouton ne contient qu'un
  identifiant. Scripts (`.bat`, `.cmd`, `.ps1`, `.vbs`, `.js`…), partages réseau et schémas `file:`,
  `javascript:`… sont refusés ; la cible est revalidée à chaque lancement. Les chemins ne sont jamais
  renvoyés aux téléphones.
- **OBS** : connexion uniquement à `127.0.0.1` (obs-websocket), mot de passe gardé sur le PC.
- **Réseaux en profil Public** : les vraies cartes (Ethernet, Wi-Fi) sont acceptées automatiquement, car Windows
  classe souvent le réseau de la maison en Public ; les VPN et cartes virtuelles sont exclus (une carte virtuelle
  peut être autorisée individuellement, avec avertissement). Règle de pare-feu limitée à ces cartes et au
  sous-réseau local ; désactivable depuis la barre des tâches.
- **Profil automatique** : désactivé par défaut ; lit seulement le nom du programme au premier plan
  (aucun accès au jeu) et ne fait que proposer un profil, chaque écran décide.

## Limites connues

- Le trafic local est en HTTP clair par défaut. Le même port accepte aussi HTTPS, avec un certificat
  auto-signé généré sur le PC (`tls.pfx` dans le dossier de configuration, clé RSA 2048, jamais
  partagée) ; il sert surtout à l'anti-veille, que les navigateurs n'autorisent qu'en HTTPS. Un
  certificat auto-signé chiffre le trafic mais n'authentifie pas le PC : le navigateur affiche un
  avertissement la première fois. Sur un Wi-Fi partagé ou public, un attaquant qui écoute le réseau
  peut intercepter le token en HTTP. **N'utilisez PulseDeck que sur un réseau de confiance.** Le
  token et le PIN peuvent être régénérés depuis la barre des tâches (Sécurité → Nouveau PIN et
  token), ce qui déconnecte immédiatement tous les écrans. HTTPS peut être désactivé avec
  `"server": { "https": false }` dans `config.local.json`.
- Le QR Code d'appairage contient le token : ne le partagez pas et ne le publiez pas en capture
  d'écran.
- Un logiciel déjà exécuté sur le PC avec les droits de l'utilisateur peut lire le token. C'est
  hors du modèle de menace : il a de toute façon accès à toute la session.

## Audits

| Date | Version | Méthode | Résultat |
|---|---|---|---|
| 29/11/2026 | 0.1.0 | Revue de code et tests dynamiques locaux (5 sous-agents Claude, mode `--safe-actions`) | 0 critique, 0 haute, 4 moyennes et 17 basses corrigées — [rapport](docs/security-audit.md) |

Une revue par Gemini (Antigravity CLI) était prévue ; elle a été refusée par le filtre de Gemini.
