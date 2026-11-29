"""Détection automatique des interfaces réseau locales (aucune IP codée en dur)."""

from __future__ import annotations

import socket

import psutil

from .security import is_loopback, is_private_ip


def primary_lan_ip() -> str | None:
    """IP de l'interface utilisée pour la route par défaut.

    Un `connect()` UDP n'envoie aucun paquet : il demande seulement à Windows
    quelle interface serait utilisée.
    """
    for probe in ("10.255.255.255", "192.168.255.255", "172.31.255.255"):
        try:
            with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
                s.connect((probe, 1))
                ip = s.getsockname()[0]
        except OSError:
            continue
        if is_private_ip(ip) and not is_loopback(ip):
            return ip
    return None


def private_ipv4_addresses() -> list[str]:
    """Toutes les IPv4 privées des interfaces actives (hors loopback)."""
    stats = psutil.net_if_stats()
    out: list[str] = []
    for iface, addrs in psutil.net_if_addrs().items():
        if iface in stats and not stats[iface].isup:
            continue
        for a in addrs:
            if a.family == socket.AF_INET and is_private_ip(a.address) and not is_loopback(a.address):
                out.append(a.address)
    primary = primary_lan_ip()
    if primary and primary in out:  # l'interface principale en premier (QR Code)
        out.remove(primary)
        out.insert(0, primary)
    return out


def bind_addresses(setting: str | list[str]) -> list[str]:
    if isinstance(setting, list):
        return [str(x) for x in setting]
    if setting == "loopback":
        return ["127.0.0.1"]
    if setting == "all":  # déconseillé : dépend uniquement du filtrage applicatif + pare-feu
        return ["0.0.0.0"]
    return ["127.0.0.1", *private_ipv4_addresses()]
