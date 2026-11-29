"""Orchestrateur des collecteurs + mode veille intelligente.

- Aucun client abonné => aucune tâche active => 0 % CPU.
- Chaque collecteur a sa propre tâche asyncio, démarrée/arrêtée à la volée
  selon les abonnements WebSocket, l'état ON/OFF du module et la pause globale.
- Le coût (ms) de chaque exécution est mesuré pour l'auto-monitoring.
"""

from __future__ import annotations

import asyncio
import logging
import time
from typing import Any, Awaitable, Callable

from .collectors.base import Collector

log = logging.getLogger(__name__)

Publish = Callable[[str, dict[str, Any]], Awaitable[None]]

RETRY_UNAVAILABLE_S = 30.0
MAX_CONSECUTIVE_ERRORS = 5


class Scheduler:
    def __init__(self, config: Any, publish: Publish) -> None:
        self.config = config
        self._publish = publish
        self.collectors: dict[str, Collector] = {}
        self._tasks: dict[str, asyncio.Task] = {}
        self._active_topics: set[str] = set()
        self._unavailable_since: dict[str, float] = {}
        self.paused = False
        #: dernière valeur publiée par topic (snapshot envoyé aux nouveaux abonnés)
        self.last: dict[str, dict[str, Any]] = {}

    # ---------------------------------------------------------- enregistrement
    def register(self, collector: Collector) -> None:
        self.collectors[collector.name] = collector

    def module_enabled(self, name: str) -> bool:
        return bool(self.config.get(f"modules.{name}", True))

    # ------------------------------------------------------------- contrôles
    def set_active_topics(self, topics: set[str]) -> None:
        self._active_topics = set(topics)
        self.reconcile()

    def set_paused(self, paused: bool) -> None:
        self.paused = paused
        log.info("Collecte %s", "en pause" if paused else "reprise")
        self.reconcile()

    def set_module_enabled(self, name: str, enabled: bool) -> None:
        if name not in self.collectors:
            raise KeyError(name)
        self.config.set(f"modules.{name}", bool(enabled))
        self._unavailable_since.pop(name, None)
        self.reconcile()

    @property
    def sleeping(self) -> bool:
        return not self._tasks

    # ------------------------------------------------------------ réconcilier
    def _should_run(self, c: Collector) -> bool:
        if self.paused or not self.module_enabled(c.name):
            return False
        if not any(t in self._active_topics for t in c.topics):
            return False
        since = self._unavailable_since.get(c.name)
        if since is not None and time.monotonic() - since < RETRY_UNAVAILABLE_S:
            return False
        return True

    def reconcile(self) -> None:
        for name, c in self.collectors.items():
            running = name in self._tasks and not self._tasks[name].done()
            want = self._should_run(c)
            if want and not running:
                self._tasks[name] = asyncio.get_running_loop().create_task(
                    self._run(c), name=f"collector:{name}"
                )
            elif not want and running:
                self._tasks[name].cancel()
            if not self.module_enabled(name):
                c.status = "disabled"
            elif not want and c.status == "running":
                c.status = "idle"
        # nettoyage des tâches terminées
        for name in [n for n, t in self._tasks.items() if t.done()]:
            del self._tasks[name]

    def _mark_unavailable(self, c: Collector, status: str) -> None:
        c.available = False
        c.status = status
        self._unavailable_since[c.name] = time.monotonic()
        # nouvel essai plus tard (timer unique, aucune boucle active)
        asyncio.get_running_loop().call_later(RETRY_UNAVAILABLE_S + 0.5, self.reconcile)

    async def stop_all(self) -> None:
        tasks = list(self._tasks.values())
        for t in tasks:
            t.cancel()
        await asyncio.gather(*tasks, return_exceptions=True)
        self._tasks.clear()

    # ----------------------------------------------------------------- boucle
    async def _call(self, c: Collector, fn: Callable[[], Any]) -> Any:
        if c.blocking:
            return await asyncio.to_thread(fn)
        return fn()

    async def _run(self, c: Collector) -> None:
        try:
            await self._call(c, c.start)
        except Exception as exc:  # source absente (ex. Afterburner fermé)
            c.stats.last_error = str(exc)
            self._mark_unavailable(c, "unavailable")
            log.info("Module %s indisponible : %s", c.name, exc)
            return

        c.available = True
        c.status = "running"
        self._unavailable_since.pop(c.name, None)
        consecutive_errors = 0
        log.debug("Module %s démarré", c.name)
        try:
            while True:
                t0 = time.perf_counter()
                try:
                    data = await self._call(c, c.collect)
                    consecutive_errors = 0
                except asyncio.CancelledError:
                    raise
                except Exception as exc:
                    consecutive_errors += 1
                    c.stats.errors += 1
                    c.stats.last_error = f"{type(exc).__name__}: {exc}"
                    log.warning("Module %s : erreur %s", c.name, c.stats.last_error)
                    data = None
                    if consecutive_errors >= MAX_CONSECUTIVE_ERRORS:
                        self._mark_unavailable(c, "error")
                        return
                elapsed = time.perf_counter() - t0
                c.stats.record(elapsed * 1000.0)
                if data is not None:
                    self.last[c.topic] = data
                    await self._publish(c.topic, data)
                await asyncio.sleep(max(0.05, c.interval - (time.perf_counter() - t0)))
        except asyncio.CancelledError:
            pass
        finally:
            try:
                await self._call(c, c.stop)
            except Exception:  # pragma: no cover - libération best-effort
                log.exception("Arrêt du module %s", c.name)
            if c.status == "running":
                c.status = "idle"
            if self._tasks.get(c.name) is asyncio.current_task():
                del self._tasks[c.name]
            log.debug("Module %s endormi", c.name)

    # ------------------------------------------------------------------- info
    def modules_info(self) -> list[dict[str, Any]]:
        out = []
        for c in self.collectors.values():
            info = c.info()
            info["enabled"] = self.module_enabled(c.name)
            out.append(info)
        return out
