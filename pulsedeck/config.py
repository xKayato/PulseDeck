"""Configuration : valeurs par défaut + surcharge locale %APPDATA%\\PulseDeck\\config.local.json.

Le fichier local contient le token et le PIN générés au premier lancement.
Il n'est jamais dans le dépôt Git.
"""

from __future__ import annotations

import copy
import json
import logging
import os
import secrets
import threading
from pathlib import Path
from typing import Any

from . import paths

log = logging.getLogger(__name__)

DEFAULTS: dict[str, Any] = {
    "server": {
        "port": 8787,
        # "auto" = 127.0.0.1 + toutes les IPv4 privées des interfaces actives.
        # "loopback" = 127.0.0.1 uniquement. Ou une liste explicite d'IP.
        "bind": "auto",
    },
    "security": {
        "token": "",   # généré au premier lancement
        "pin": "",     # généré au premier lancement (6 chiffres)
        "pin_max_attempts": 5,
        "pin_lockout_seconds": 300,
    },
    "modules": {
        # ON/OFF par module (pilotable depuis le widget d'auto-monitoring)
        "clock": True,
        "afterburner": True,
        "hwinfo": True,
        "nvml": True,
        "pdh_gpu": True,
        "cpu_ram": True,
        "processes": True,
        "media": True,
        "presentmon": False,
        "selfmon": True,
    },
    "sensors": {
        "gpu": "auto",            # "auto" (GPU dédié) ou "luid:0x..." choisi dans l'éditeur
        "history_seconds": 300,   # 120 / 300 / 900
    },
    "dashboard": {
        "template": "gaming-paysage",
        "theme": "dark",
    },
}


def _deep_merge(base: dict, override: dict) -> dict:
    out = copy.deepcopy(base)
    for key, value in override.items():
        if isinstance(value, dict) and isinstance(out.get(key), dict):
            out[key] = _deep_merge(out[key], value)
        else:
            out[key] = value
    return out


class Config:
    """Configuration thread-safe, persistée de façon atomique."""

    def __init__(self, path: Path | None = None) -> None:
        self._path = path or paths.config_file()
        self._lock = threading.RLock()
        self._data: dict[str, Any] = copy.deepcopy(DEFAULTS)
        self._load()
        self._ensure_secrets()

    # ------------------------------------------------------------------ I/O
    def _load(self) -> None:
        if not self._path.exists():
            return
        try:
            local = json.loads(self._path.read_text(encoding="utf-8"))
            if isinstance(local, dict):
                self._data = _deep_merge(DEFAULTS, local)
        except (OSError, ValueError) as exc:
            log.error("Config locale illisible (%s), valeurs par défaut utilisées", exc)

    def save(self) -> None:
        with self._lock:
            tmp = self._path.with_suffix(".tmp")
            tmp.write_text(json.dumps(self._data, indent=2, ensure_ascii=False), encoding="utf-8")
            os.replace(tmp, self._path)

    def _ensure_secrets(self) -> None:
        sec = self._data["security"]
        changed = False
        if not sec.get("token"):
            sec["token"] = secrets.token_urlsafe(32)
            changed = True
        if not sec.get("pin"):
            sec["pin"] = f"{secrets.randbelow(10**6):06d}"
            changed = True
        if changed or not self._path.exists():
            self.save()
            log.info("Secrets générés dans %s", self._path)

    # --------------------------------------------------------------- access
    def get(self, dotted: str, default: Any = None) -> Any:
        with self._lock:
            node: Any = self._data
            for part in dotted.split("."):
                if not isinstance(node, dict) or part not in node:
                    return default
                node = node[part]
            return copy.deepcopy(node)

    def set(self, dotted: str, value: Any, *, persist: bool = True) -> None:
        with self._lock:
            parts = dotted.split(".")
            node = self._data
            for part in parts[:-1]:
                node = node.setdefault(part, {})
            node[parts[-1]] = value
            if persist:
                self.save()

    def regenerate_secrets(self) -> None:
        with self._lock:
            self._data["security"]["token"] = ""
            self._data["security"]["pin"] = ""
            self._ensure_secrets()

    @property
    def token(self) -> str:
        return self._data["security"]["token"]

    @property
    def pin(self) -> str:
        return self._data["security"]["pin"]

    def public_view(self) -> dict[str, Any]:
        """Config sans secrets (pour l'API / l'éditeur)."""
        with self._lock:
            data = copy.deepcopy(self._data)
        data["security"] = {k: v for k, v in data["security"].items() if k not in ("token", "pin")}
        return data
