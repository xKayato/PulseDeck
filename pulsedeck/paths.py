"""Chemins de l'application (aucun chemin matériel ou utilisateur codé en dur)."""

from __future__ import annotations

import os
from pathlib import Path

from . import APP_NAME

# Racine du dépôt (ressources livrées : web/, templates/, vendor/)
ROOT = Path(__file__).resolve().parent.parent
WEB_DIR = ROOT / "web"
TEMPLATES_DIR = ROOT / "templates"
VENDOR_DIR = ROOT / "vendor"


def data_dir() -> Path:
    """%APPDATA%\\PulseDeck : config locale, secrets, logs (hors dépôt Git)."""
    base = os.environ.get("APPDATA") or str(Path.home() / "AppData" / "Roaming")
    path = Path(base) / APP_NAME
    path.mkdir(parents=True, exist_ok=True)
    return path


def config_file() -> Path:
    return data_dir() / "config.local.json"


def log_file() -> Path:
    return data_dir() / "pulsedeck.log"


def user_templates_dir() -> Path:
    """Templates créés/importés par l'utilisateur (les profils livrés restent dans templates/)."""
    path = data_dir() / "templates"
    path.mkdir(parents=True, exist_ok=True)
    return path
