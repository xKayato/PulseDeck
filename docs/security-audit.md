# Audit de sécurité — PulseDeck 0.1.0

**Date :** 29 novembre 2026
**Méthode :** revue de code (boîte blanche) et tests dynamiques locaux par 5 sous-agents Claude, chacun
sur un périmètre et sur sa propre instance de test lancée en mode `--safe-actions` (requêtes validées,
aucune action réelle sur le PC). Chaque constat signalé a ensuite été vérifié et corrigé, puis couvert par
un test automatisé quand c'était possible.

Une revue indépendante par Gemini (Antigravity CLI) était prévue : les 5 demandes ont été refusées par le
filtre de sécurité de Gemini, et elles n'ont pas été reformulées pour le contourner.

## Bilan

| Périmètre | Critique | Haute | Moyenne | Basse | Info |
|---|---|---|---|---|---|
| Réseau, HTTP, authentification | 0 | 0 | 0 | 2 | 3 |
| WebSocket, limites, charge | 0 | 0 | 0 | 2 | 2 |
| Profils, actions, lanceurs | 0 | 0 | 1 | 4 | 6 |
| Frontend et isolation navigateur | 0 | 0 | 1 | 3 | 7 |
| Code système, secrets, scripts | 0 | 0 | 2 | 6 | 9 |
| **Total** | **0** | **0** | **4** | **17** | **27** |

Aucune faille critique ni haute. Depuis le réseau local, un téléphone ne peut que lire les données et
déclencher un bouton déjà enregistré dans un profil : aucun contournement n'a été trouvé.

## Failles moyennes (corrigées)

| # | Constat | Correctif |
|---|---|---|
| M1 | **Éditeur joignable par DNS rebinding** : l'éditeur ne vérifiait que l'IP de la connexion (127.0.0.1) ; un nom comme `evil.local` résolu en 127.0.0.1 était accepté comme `Host`. | L'éditeur exige aussi un `Host` en boucle locale (`127.0.0.1`, `localhost`, `[::1]`). Le `Host` général n'accepte plus que les IP, `localhost` et le nom de CE PC. |
| M2 | **Lanceurs : seule l'extension était vérifiée.** Un raccourci `.lnk` vers l'invite de commandes, un `.url` vers `file:///…cmd.exe`, ou `cmd.exe`/`powershell.exe` directement étaient acceptés (ajout possible seulement depuis l'éditeur local). | Le contenu des `.lnk` (cible) et `.url` (adresse) est vérifié ; interpréteurs et outils système refusés (cmd, PowerShell, mshta, rundll32, wscript…) ; `.appref-ms` retiré ; revalidation à chaque lancement conservée. |
| M3 | **Tube Discord usurpable** : quand Discord est fermé, un autre programme local pouvait créer `\\.\pipe\discord-ipc-0`, recevoir le jeton OAuth, usurper l'identité Windows de l'utilisateur, ou arrêter PulseDeck avec une trame invalide. | Connexion en niveau `Identification` (aucune usurpation possible) ; le serveur du tube doit être un processus Discord ; toute trame inattendue est ignorée sans exception. |
| M4 | **Écoute sur un réseau VPN en profil Public** (ZeroTier) : les pairs du VPN étaient traités comme des téléphones du réseau local. | Les interfaces en profil Public ne sont plus écoutées (message dans le journal ; passer le réseau en Privé puis redémarrer). |

## Failles basses (corrigées)

- **`Content-Length` en double** accepté (désynchronisation derrière un proxy) → refusé (400), comme `Host` et `Transfer-Encoding`.
- **Connexions : plafond global atteignable sans token** par un seul appareil → 16 connexions maximum par appareil.
- **Trames de contrôle WebSocket non conformes** (ping > 125 octets ou fragmenté) → connexion fermée (RFC 6455).
- **Chemins des lanceurs envoyés au téléphone** (`/api/dashboard`, révélant le nom du compte Windows) → réservés à l'éditeur local.
- **Fin de chaîne `$` des expressions régulières** (.NET accepte un `\n` final : erreurs 500, valeurs enregistrées avec un retour à la ligne) → `\z` partout.
- **Raccourcis clavier sensibles** acceptés (Win+R, Win+X, Ctrl+Alt+Suppr, Ctrl+Maj+Échap, Alt+F4, Maj+Suppr, Ctrl+Maj+Entrée) → refusés ; Suppr seul exige un modificateur ; touches uniquement sous forme de liste.
- **Partages réseau écrits avec `//`** et chemins de périphérique `\\?\` acceptés pour les lanceurs → refusés après normalisation ; flux NTFS refusés proprement (400 au lieu de 500).
- **Injection de lignes dans le journal** via un en-tête → retours à la ligne neutralisés, 2000 caractères maximum par entrée.
- **`--port` enregistré dans la configuration** (instance de test qui modifiait le port normal) → jamais enregistré ; fichier temporaire propre à chaque processus.
- **Miniature géante dans la fenêtre native** (mémoire, exception sur le fil d'interface) → dimensions bornées, copie réduite à 512 px.
- **Token dans l'historique du navigateur** (ouverture depuis la barre des tâches) → ticket à usage unique valable 60 s.
- **PresentMon et ressources cherchés dans les dossiers parents** → uniquement pour une compilation de développement.
- **CSP** : `object-src 'none'`, `form-action 'self'`, en-têtes `Cross-Origin-Opener-Policy` et `Cross-Origin-Resource-Policy` ajoutés ; réponses JSON en `Cache-Control: no-store`.

## Points informatifs traités

- Délais de macro `NaN` (bornes contournées) et nombres non finis → refusés.
- Icône nommée `constructor` qui faisait planter un bouton → seules les icônes du catalogue sont utilisées.
- Caractères bidirectionnels (U+202E…) et invisibles dans les libellés → retirés.
- Pochette au format SVG → seules les images PNG, JPEG, GIF, WebP et BMP sont servies.
- État des sources OBS borné (256 entrées).
- `uninstall.ps1 -InstallDir` : refuse un dossier sans `PulseDeck.exe` ou une racine de lecteur.
- DLL système chargées uniquement depuis System32.

## Risques acceptés (documentés)

- **HTTP en clair par défaut** sur le réseau local (le token peut être intercepté sur un Wi-Fi partagé).
  HTTPS est disponible sur le même port ; le cookie n'est pas marqué `Secure` pour rester utilisable en HTTP.
  Recommandation : n'utiliser PulseDeck que sur un réseau de confiance (voir `SECURITY.md`).
- **Un seul token** pour tous les écrans, sans révocation par appareil : « Nouveau PIN et token » déconnecte tout.
- **Secrets en clair** dans `%APPDATA%\PulseDeck` (protégés par les droits du compte Windows, pas par DPAPI).
- **Mot de passe OBS** : un faux serveur obs-websocket local pourrait tenter de le retrouver hors ligne
  (limite du protocole obs-websocket).
- **Scripts pare-feu** relancés en administrateur depuis le dossier d'installation (modifiable par l'utilisateur).
- Un client authentifié peut réveiller tous les collecteurs (coût mesuré : ~0,8 % d'un cœur).

## Contrôles qui ont résisté

Filtre d'IP privées, éditeur refusé depuis le réseau et le VPN (y compris en falsifiant `X-Forwarded-For` ou
`Host`), comparaison du token en temps constant, limitation des essais de PIN (5 → 429, par IP), anti-CSRF
`X-PulseDeck`, refus des origines étrangères sur le WebSocket, clickjacking bloqué (`frame-ancestors 'none'`,
`X-Frame-Options: DENY`), `Referrer-Policy: no-referrer`, confinement des fichiers statiques au dossier `web/`,
limites de taille (en-têtes, corps, messages, JSON), slowloris et handshakes TLS incomplets fermés, aucun
secret dans `/api/settings` ni dans le journal, rendu du frontend exclusivement en `textContent`, nettoyage des
profils, liste fermée des actions, vérification SHA-256 et signature Intel de PresentMon.

## Tests de non-régression ajoutés

176 tests automatisés (dont : `Host` de DNS rebinding refusés, éditeur limité au `Host` local, raccourcis
sensibles refusés, touches en liste, `NaN` refusé, lanceurs vers interpréteurs, scripts, `.url` vers
`file:`/`ms-msdt:`, partages `//`, chemins `\\?\`, flux NTFS, fausses adresses web).
