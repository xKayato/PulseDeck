"""Bootstrap : config -> scheduler -> hub WebSocket -> serveur HTTP (-> systray au jalon 6)."""

from __future__ import annotations

import asyncio
import ctypes
import logging
import sys
import time
from dataclasses import dataclass, field
from logging.handlers import RotatingFileHandler
from typing import Any

from aiohttp import web

from . import APP_NAME, __version__, paths
from .collectors.clock import ClockCollector
from .config import Config
from .scheduler import Scheduler
from .server import netinfo
from .server.http import create_app
from .server.ws import Hub

log = logging.getLogger(APP_NAME)

ERROR_ALREADY_EXISTS = 183


@dataclass
class AppContext:
    config: Config
    scheduler: Scheduler = None  # type: ignore[assignment]
    hub: Hub = None  # type: ignore[assignment]
    started_at: float = field(default_factory=time.monotonic)
    stop_event: asyncio.Event | None = None
    extras: dict[str, Any] = field(default_factory=dict)

    def request_stop(self) -> None:
        if self.stop_event is not None:
            self.stop_event.set()


# ------------------------------------------------------------------ setup
def setup_logging(debug: bool = False) -> None:
    root = logging.getLogger()
    root.setLevel(logging.DEBUG if debug else logging.INFO)
    fmt = logging.Formatter("%(asctime)s %(levelname)-7s %(name)s: %(message)s")
    fh = RotatingFileHandler(paths.log_file(), maxBytes=512 * 1024, backupCount=2, encoding="utf-8")
    fh.setFormatter(fmt)
    root.addHandler(fh)
    if sys.stderr is not None:  # pythonw.exe : pas de console
        sh = logging.StreamHandler()
        sh.setFormatter(fmt)
        root.addHandler(sh)
    logging.getLogger("aiohttp.access").setLevel(logging.WARNING)


def acquire_single_instance() -> Any:
    """Mutex nommé Win32 : empêche deux instances d'écouter le même port."""
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel32.CreateMutexW.restype = ctypes.c_void_p
    handle = kernel32.CreateMutexW(None, False, f"Local\\{APP_NAME}_SingleInstance")
    if ctypes.get_last_error() == ERROR_ALREADY_EXISTS:
        return None
    return handle


def build_context() -> AppContext:
    ctx = AppContext(config=Config())
    ctx.hub = Hub(ctx)
    ctx.scheduler = Scheduler(ctx.config, ctx.hub.publish)
    for collector_cls in (ClockCollector,):
        ctx.scheduler.register(collector_cls(ctx))
    return ctx


# -------------------------------------------------------------------- run
async def serve(ctx: AppContext) -> None:
    ctx.stop_event = asyncio.Event()
    app = create_app(ctx)
    runner = web.AppRunner(app, access_log=None, handler_cancellation=True)
    await runner.setup()

    port = int(ctx.config.get("server.port", 8787))
    hosts = netinfo.bind_addresses(ctx.config.get("server.bind", "auto"))
    bound: list[str] = []
    for host in hosts:
        try:
            await web.TCPSite(runner, host, port, reuse_address=False).start()
            bound.append(host)
        except OSError as exc:
            log.warning("Impossible d'écouter sur %s:%d (%s)", host, port, exc)
    if not bound:
        await runner.cleanup()
        raise SystemExit(f"Aucune interface disponible sur le port {port}")

    log.info("%s %s en écoute sur %s (port %d)", APP_NAME, __version__, ", ".join(bound), port)
    lan = [h for h in bound if h != "127.0.0.1"]
    if lan:
        log.info("Dashboard téléphone : http://%s:%d/dashboard", lan[0], port)

    try:
        await ctx.stop_event.wait()
    finally:
        log.info("Arrêt en cours…")
        await ctx.scheduler.stop_all()
        await ctx.hub.close_all()
        await runner.cleanup()


def main(argv: list[str] | None = None) -> int:
    argv = sys.argv[1:] if argv is None else argv
    setup_logging(debug="--debug" in argv)

    mutex = acquire_single_instance()
    if mutex is None:
        log.error("%s est déjà en cours d'exécution.", APP_NAME)
        return 1

    ctx = build_context()
    try:
        asyncio.run(serve(ctx))
    except KeyboardInterrupt:
        pass
    log.info("%s arrêté.", APP_NAME)
    return 0
