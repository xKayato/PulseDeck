"""Heure & date du PC (le téléphone peut avoir une autre heure/fuseau)."""

from __future__ import annotations

import time
from datetime import datetime

from .base import Collector


class ClockCollector(Collector):
    name = "clock"
    label = "Horloge"
    topic = "clock"
    interval = 1.0

    def collect(self) -> dict:
        now = datetime.now().astimezone()
        return {
            "epoch_ms": int(time.time() * 1000),
            "iso": now.isoformat(timespec="seconds"),
            "tz_offset_min": int(now.utcoffset().total_seconds() // 60) if now.utcoffset() else 0,
        }
