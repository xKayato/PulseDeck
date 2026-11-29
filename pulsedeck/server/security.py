"""Sécurité LAN : filtrage IP privées, anti DNS-rebinding, token, PIN anti-bruteforce.

Règles :
  - Toute requête dont l'IP source n'est pas loopback/privée est rejetée (403).
  - L'en-tête Host doit être une IP, `localhost` ou un nom local (pas de domaine public).
  - WebSocket + routes d'action/édition : token obligatoire (cookie, Bearer ou ?token=).
  - /editor et l'API d'édition : en plus, uniquement depuis 127.0.0.1 / ::1.
  - Aucune route n'exécute de commande shell.
"""

from __future__ import annotations

import hmac
import ipaddress
import logging
import time
from collections import defaultdict, deque
from typing import Awaitable, Callable

from aiohttp import web

log = logging.getLogger(__name__)

COOKIE_NAME = "pd_token"
COOKIE_MAX_AGE = 365 * 24 * 3600

PRIVATE_NETWORKS = tuple(
    ipaddress.ip_network(n)
    for n in (
        "127.0.0.0/8",
        "10.0.0.0/8",
        "172.16.0.0/12",
        "192.168.0.0/16",
        "::1/128",
    )
)
LOCAL_HOST_SUFFIXES = (".local", ".lan", ".home", ".home.arpa", ".localdomain")


# --------------------------------------------------------------------- IP
def _parse_ip(raw: str | None) -> ipaddress.IPv4Address | ipaddress.IPv6Address | None:
    if not raw:
        return None
    try:
        ip = ipaddress.ip_address(raw.split("%", 1)[0])
    except ValueError:
        return None
    if isinstance(ip, ipaddress.IPv6Address) and ip.ipv4_mapped:
        return ip.ipv4_mapped
    return ip


def is_private_ip(raw: str | None) -> bool:
    ip = _parse_ip(raw)
    return ip is not None and any(ip in net for net in PRIVATE_NETWORKS)


def is_loopback(raw: str | None) -> bool:
    ip = _parse_ip(raw)
    return ip is not None and ip.is_loopback


def is_local_host_header(host: str | None) -> bool:
    """Protection DNS-rebinding : refuse les Host du type `evil.example.com`."""
    if not host:
        return False
    name = host.strip().lower()
    if name.startswith("["):  # IPv6 littérale [::1]:8787
        name = name[1:].split("]", 1)[0]
    elif name.count(":") == 1:
        name = name.rsplit(":", 1)[0]
    if _parse_ip(name) is not None:
        return True
    if name == "localhost" or name.endswith(".localhost"):
        return True
    if "." not in name:  # nom NetBIOS / mDNS court (ex. MON-PC)
        return True
    return name.endswith(LOCAL_HOST_SUFFIXES)


# ------------------------------------------------------------------ token
def extract_token(request: web.Request) -> str:
    auth = request.headers.get("Authorization", "")
    if auth.lower().startswith("bearer "):
        return auth[7:].strip()
    cookie = request.cookies.get(COOKIE_NAME)
    if cookie:
        return cookie
    return request.query.get("token", "")


def token_matches(candidate: str, expected: str) -> bool:
    return bool(candidate) and bool(expected) and hmac.compare_digest(
        candidate.encode(), expected.encode()
    )


def is_authenticated(request: web.Request) -> bool:
    return token_matches(extract_token(request), request.app["ctx"].config.token)


def require_auth(request: web.Request) -> None:
    if not is_authenticated(request):
        raise web.HTTPUnauthorized(text="token requis")


def require_local(request: web.Request) -> None:
    if not is_loopback(request.remote):
        raise web.HTTPForbidden(text="accessible uniquement depuis ce PC (127.0.0.1)")


def set_auth_cookie(response: web.StreamResponse, token: str) -> None:
    response.set_cookie(
        COOKIE_NAME,
        token,
        max_age=COOKIE_MAX_AGE,
        httponly=True,
        samesite="Strict",
        path="/",
    )


# -------------------------------------------------------------------- PIN
class PinGuard:
    """Limite les essais de PIN par IP et globalement (anti-bruteforce)."""

    GLOBAL_LIMIT_FACTOR = 4

    def __init__(self, max_attempts: int = 5, window_s: int = 300) -> None:
        self.max_attempts = max_attempts
        self.window_s = window_s
        self._per_ip: dict[str, deque[float]] = defaultdict(deque)
        self._global: deque[float] = deque()

    def _prune(self, q: deque[float], now: float) -> None:
        while q and now - q[0] > self.window_s:
            q.popleft()

    def retry_after(self, ip: str) -> int:
        """Secondes à attendre (0 si un essai est autorisé)."""
        now = time.monotonic()
        q = self._per_ip[ip]
        self._prune(q, now)
        self._prune(self._global, now)
        if len(q) >= self.max_attempts:
            return int(self.window_s - (now - q[0])) + 1
        if len(self._global) >= self.max_attempts * self.GLOBAL_LIMIT_FACTOR:
            return int(self.window_s - (now - self._global[0])) + 1
        return 0

    def record_failure(self, ip: str) -> None:
        now = time.monotonic()
        self._per_ip[ip].append(now)
        self._global.append(now)

    def reset(self, ip: str) -> None:
        self._per_ip.pop(ip, None)


# ------------------------------------------------------------- middleware
SECURITY_HEADERS = {
    "X-Content-Type-Options": "nosniff",
    "Referrer-Policy": "no-referrer",
    "X-Frame-Options": "DENY",
    "Content-Security-Policy": (
        "default-src 'self'; img-src 'self' data: blob:; style-src 'self' 'unsafe-inline'; "
        "script-src 'self'; connect-src 'self' ws: wss:; frame-ancestors 'none'; base-uri 'none'"
    ),
    "Permissions-Policy": "camera=(), microphone=(), geolocation=()",
}

Handler = Callable[[web.Request], Awaitable[web.StreamResponse]]


@web.middleware
async def lan_guard(request: web.Request, handler: Handler) -> web.StreamResponse:
    if not is_private_ip(request.remote):
        log.warning("Requête refusée (IP non privée) : %s %s", request.remote, request.path)
        raise web.HTTPForbidden(text="réseau local uniquement")
    if not is_local_host_header(request.host):
        log.warning("Requête refusée (Host suspect) : %s", request.host)
        raise web.HTTPForbidden(text="hôte non autorisé")
    response = await handler(request)
    if not response.prepared:
        for key, value in SECURITY_HEADERS.items():
            response.headers.setdefault(key, value)
    return response
