"""Classe de base des collecteurs.

Un collecteur ne tourne que si :
  - son module est activé dans la config,
  - au moins un client WebSocket est abonné à l'un de ses topics,
  - l'application n'est pas en pause.
Sinon sa tâche asyncio est arrêtée : 0 % CPU.
"""

from __future__ import annotations

import time
from dataclasses import dataclass, field
from typing import Any


@dataclass
class CostStats:
    """Coût mesuré d'un module (affiché dans le widget d'auto-monitoring)."""

    runs: int = 0
    last_ms: float = 0.0
    avg_ms: float = 0.0
    max_ms: float = 0.0
    errors: int = 0
    last_error: str = ""
    started_at: float = field(default_factory=time.monotonic)

    def record(self, ms: float) -> None:
        self.runs += 1
        self.last_ms = ms
        self.max_ms = max(self.max_ms, ms)
        # moyenne mobile exponentielle (lissage ~20 échantillons)
        self.avg_ms = ms if self.runs == 1 else self.avg_ms * 0.95 + ms * 0.05

    def as_dict(self) -> dict[str, Any]:
        return {
            "runs": self.runs,
            "last_ms": round(self.last_ms, 3),
            "avg_ms": round(self.avg_ms, 3),
            "max_ms": round(self.max_ms, 3),
            "errors": self.errors,
            "last_error": self.last_error,
        }


class Collector:
    """À sous-classer. `collect()` renvoie un dict publié sur `topic`."""

    #: identifiant du module (clé dans config["modules"])
    name: str = "base"
    #: libellé affiché
    label: str = "Base"
    #: topic WebSocket publié
    topic: str = "base"
    #: topics dont l'abonnement réveille ce collecteur (par défaut : son topic)
    wake_topics: tuple[str, ...] = ()
    #: période en secondes
    interval: float = 1.0
    #: True si collect() est bloquant (exécuté dans un thread)
    blocking: bool = False

    def __init__(self, ctx: Any) -> None:
        self.ctx = ctx
        self.stats = CostStats()
        self.available = True
        self.status = "idle"   # idle | running | unavailable | error | disabled

    @property
    def topics(self) -> tuple[str, ...]:
        return self.wake_topics or (self.topic,)

    # Hooks de cycle de vie -------------------------------------------------
    def start(self) -> None:
        """Ouvre les ressources (mémoire partagée, handles…). Appelé au réveil."""

    def stop(self) -> None:
        """Libère les ressources. Appelé à l'endormissement."""

    def collect(self) -> dict[str, Any] | None:
        raise NotImplementedError

    def info(self) -> dict[str, Any]:
        return {
            "name": self.name,
            "label": self.label,
            "topic": self.topic,
            "interval": self.interval,
            "status": self.status,
            "available": self.available,
            "cost": self.stats.as_dict(),
        }
