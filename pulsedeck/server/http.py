"""Application aiohttp : pages, API, fichiers statiques locaux, WebSocket."""

from __future__ import annotations

import logging
import time
from typing import Any

from aiohttp import web

from .. import __version__, paths
from . import netinfo
from .security import (
    PinGuard,
    is_authenticated,
    is_loopback,
    lan_guard,
    require_auth,
    require_local,
    set_auth_cookie,
    token_matches,
)

log = logging.getLogger(__name__)

routes = web.RouteTableDef()


def _ctx(request: web.Request) -> Any:
    return request.app["ctx"]


def _page(name: str) -> web.FileResponse:
    resp = web.FileResponse(paths.WEB_DIR / name / "index.html")
    resp.headers["Cache-Control"] = "no-cache"
    return resp


# ------------------------------------------------------------------ pages
@routes.get("/")
async def index(request: web.Request) -> web.StreamResponse:
    raise web.HTTPFound("/dashboard")


@routes.get("/dashboard")
async def dashboard(request: web.Request) -> web.StreamResponse:
    # La page est publique sur le LAN : sans token elle affiche l'écran PIN.
    return _page("dashboard")


@routes.get("/editor")
async def editor(request: web.Request) -> web.StreamResponse:
    require_local(request)
    if not is_authenticated(request):
        raise web.HTTPUnauthorized(text="ouvrez l'éditeur depuis l'icône de la barre des tâches")
    return _page("editor")


@routes.get("/auth")
async def auth_with_token(request: web.Request) -> web.StreamResponse:
    """Lien du QR Code : /auth?token=... -> cookie, puis redirection (token retiré de l'URL)."""
    token = request.query.get("token", "")
    if not token_matches(token, _ctx(request).config.token):
        raise web.HTTPUnauthorized(text="token invalide")
    target = request.query.get("next", "/dashboard")
    if target not in ("/dashboard", "/editor"):
        target = "/dashboard"
    resp = web.HTTPFound(target)
    set_auth_cookie(resp, token)
    raise resp


# -------------------------------------------------------------------- API
@routes.post("/api/login")
async def login(request: web.Request) -> web.Response:
    ctx = _ctx(request)
    guard: PinGuard = request.app["pin_guard"]
    ip = request.remote or "?"
    wait = guard.retry_after(ip)
    if wait:
        return web.json_response({"ok": False, "error": "trop d'essais", "retry_after": wait}, status=429)
    try:
        body = await request.json()
        pin = str(body.get("pin", ""))
    except (ValueError, AttributeError):
        return web.json_response({"ok": False, "error": "requête invalide"}, status=400)
    if not token_matches(pin, ctx.config.pin):
        guard.record_failure(ip)
        log.warning("PIN incorrect depuis %s", ip)
        return web.json_response({"ok": False, "error": "PIN incorrect"}, status=401)
    guard.reset(ip)
    resp = web.json_response({"ok": True, "token": ctx.config.token})
    set_auth_cookie(resp, ctx.config.token)
    return resp


@routes.get("/api/session")
async def session(request: web.Request) -> web.Response:
    return web.json_response(
        {"authenticated": is_authenticated(request), "local": is_loopback(request.remote)}
    )


@routes.get("/api/status")
async def status(request: web.Request) -> web.Response:
    require_auth(request)
    ctx = _ctx(request)
    return web.json_response(
        {
            "version": __version__,
            "uptime_s": round(time.monotonic() - ctx.started_at, 1),
            "paused": ctx.scheduler.paused,
            "sleeping": ctx.scheduler.sleeping,
            "clients": len(ctx.hub.clients),
            "active_topics": sorted(ctx.hub.active_topics()),
            "modules": ctx.scheduler.modules_info(),
        }
    )


@routes.post("/api/modules/{name}")
async def toggle_module(request: web.Request) -> web.Response:
    require_auth(request)
    ctx = _ctx(request)
    name = request.match_info["name"]
    try:
        body = await request.json()
        enabled = bool(body["enabled"])
    except (ValueError, KeyError, TypeError):
        raise web.HTTPBadRequest(text='attendu : {"enabled": true|false}')
    try:
        ctx.scheduler.set_module_enabled(name, enabled)
    except KeyError:
        raise web.HTTPNotFound(text=f"module inconnu : {name}")
    await ctx.hub.broadcast_modules()
    return web.json_response({"ok": True, "name": name, "enabled": enabled})


@routes.post("/api/pause")
async def pause(request: web.Request) -> web.Response:
    require_auth(request)
    ctx = _ctx(request)
    try:
        body = await request.json()
        paused = bool(body["paused"])
    except (ValueError, KeyError, TypeError):
        paused = not ctx.scheduler.paused
    ctx.scheduler.set_paused(paused)
    return web.json_response({"ok": True, "paused": paused})


@routes.get("/api/network")
async def network(request: web.Request) -> web.Response:
    require_auth(request)
    require_local(request)
    ctx = _ctx(request)
    port = ctx.config.get("server.port")
    ips = netinfo.private_ipv4_addresses()
    return web.json_response(
        {"port": port, "addresses": ips, "urls": [f"http://{ip}:{port}/dashboard" for ip in ips]}
    )


# ------------------------------------------------------------------ app
def create_app(ctx: Any) -> web.Application:
    app = web.Application(middlewares=[lan_guard], client_max_size=2 * 1024 * 1024)
    app["ctx"] = ctx
    app["pin_guard"] = PinGuard(
        max_attempts=int(ctx.config.get("security.pin_max_attempts", 5)),
        window_s=int(ctx.config.get("security.pin_lockout_seconds", 300)),
    )
    app.add_routes(routes)
    app.router.add_get("/ws", ctx.hub.handle)
    # Fichiers statiques 100 % locaux (aucun CDN)
    app.router.add_static("/static/", paths.WEB_DIR, show_index=False, follow_symlinks=False)
    return app
