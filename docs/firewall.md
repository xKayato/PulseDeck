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

### Réseaux en profil Public

Windows classe souvent le réseau de la maison en *Public*. Par défaut, PulseDeck :

- écoute sur les **vraies cartes réseau** (Ethernet, Wi-Fi, selon `Get-NetAdapter -Physical`) même en profil
  Public, comme les applis de partage local ; jamais sur les VPN ni les cartes virtuelles (Hyper-V…) ;
- règle le pare-feu en conséquence : **« PulseDeck (réseau public autorisé) »**, profil Public, **ces cartes
  seulement**, **sous-réseau local** uniquement, port de PulseDeck ;
- garde l'authentification habituelle (QR Code ou PIN).

Si une ancienne règle bloque encore PulseDeck sur le profil Public, une notification propose de corriger le
pare-feu en un clic (confirmation administrateur). Menu : icône PulseDeck → **Réseaux en profil Public** :

- *Accepter automatiquement les vraies cartes* : décochez pour bloquer tous les réseaux publics ;
- une carte virtuelle (VPN…) peut être autorisée individuellement, avec avertissement.

En ligne de commande : `scripts\firewall-private.ps1` (par défaut), `-PublicInterfaces "Ethernet"` (liste
précise) ou `-BlockPublic` (blocage du profil Public).
