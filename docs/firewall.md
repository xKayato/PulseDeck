# Pare-feu et réseau

## Principe

PulseDeck écoute sur `127.0.0.1` et sur les adresses IPv4 **privées** de vos interfaces actives
(détectées automatiquement). Trois barrières se cumulent :

1. **Application** : toute connexion venant d'une IP non privée est fermée avant la lecture du
   moindre octet. L'en-tête `Host` est vérifié contre le DNS rebinding.
2. **Pare-feu Windows** : règle limitée au profil **Privé** et au **sous-réseau local**, et blocage
   explicite sur le profil **Public**.
3. **Authentification** : token de 256 bits (QR Code) ou PIN à 6 chiffres limité à 5 essais par
   5 minutes.

## Configurer le pare-feu

L'installateur le propose. Pour le faire à la main :

```powershell
powershell -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Programs\PulseDeck\scripts\firewall-private.ps1"
```

Le script demande les droits administrateur (UAC), puis crée :

| Règle | Profil | Effet |
|---|---|---|
| PulseDeck (réseaux privés) | Privé | Autorise TCP sur le port de PulseDeck, depuis le sous-réseau local uniquement |
| PulseDeck (bloqué sur réseaux publics) | Public | Bloque tout trafic entrant vers PulseDeck |

### Autoriser une carte réseau en profil Public

Si Windows classe votre réseau domestique en *Public* et que vous ne voulez pas le passer en *Privé*,
autorisez la carte depuis l'icône PulseDeck → **Réseaux en profil Public**. PulseDeck :

- écoute sur cette carte uniquement (les autres cartes publiques, VPN compris, restent ignorées) ;
- remplace la règle de blocage par **« PulseDeck (réseau public autorisé) »** : profil Public, **cette carte
  seulement** (`-InterfaceAlias`), **sous-réseau local** uniquement, port de PulseDeck ;
- garde l'authentification habituelle (QR Code ou PIN).

Équivalent en ligne de commande :
`powershell -ExecutionPolicy Bypass -File scripts\firewall-private.ps1 -PublicInterfaces "Ethernet"`.
Décocher l'option remet la règle de blocage.

Option `-DryRun` : affiche les règles sans rien modifier. Option `-Port` : port personnalisé.

Pour supprimer les règles :

```powershell
powershell -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Programs\PulseDeck\scripts\firewall-remove.ps1"
```

Sans le script, Windows affiche au premier lancement une fenêtre « Autoriser l'accès ». Cochez
**uniquement Réseaux privés**.

## Mon téléphone n'arrive pas à se connecter

1. Le téléphone et le PC sont-ils sur le **même réseau** ? Attention aux Wi-Fi « invité » isolés.
2. Votre réseau est-il en profil **Privé** ? Paramètres → Réseau et Internet → votre connexion →
   *Type de profil réseau*.
3. Le pare-feu est-il configuré ? Relancez `firewall-private.ps1`.
4. Plusieurs interfaces (VPN, ZeroTier, Hyper-V…) ? Dans la fenêtre du QR Code, choisissez
   l'adresse de votre réseau Wi-Fi/Ethernet.
5. Le port est-il libre ? Le journal (barre des tâches → Sécurité et fichiers → Ouvrir le journal)
   indique les adresses d'écoute.

## Changer le port

Dans `%APPDATA%\PulseDeck\config.local.json`, modifiez `"server": { "port": 8787 }`, redémarrez
PulseDeck, puis relancez `firewall-private.ps1 -Port <nouveau port>`.

## Limite connue : HTTP sans chiffrement

Le trafic local n'est pas chiffré (pas de certificat valide possible pour une adresse IP privée).
Quelqu'un qui écoute votre Wi-Fi pourrait intercepter le token. Utilisez PulseDeck sur un réseau de
confiance. En cas de doute, régénérez le PIN et le token depuis la barre des tâches.
