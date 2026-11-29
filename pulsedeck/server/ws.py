"""WebSocket : authentification, abonnements par topic, diffusion.

Protocole (voir docs/protocol.md) :
  client -> serveur : {"op": "sub", "topics": [...]} | {"op": "unsub", "topics": [...]} | {"op": "ping"}
  serveur -> client : {"t": "hello", ...} | {"t": "data", "topic": ..., "d": {...}} | {"t": "pong"} | {"t": "error", ...}

Le hub tient l'union des topics abonnés et la transmet au Scheduler :
c'est ce qui endort les collecteurs quand plus personne ne regarde.
"""

from __future__ import annotations

import asyncio
import json
import logging
import time
from dataclasses import dataclass, field
from typing import Any

from aiohttp import WSMsgType, web

from .. import __version__
from .security import is_authenticated, is_local_host_header

log = logging.getLogger(__name__)

SEND_TIMEOUT_S = 2.0
MAX_MSG_BYTES = 16 * 1024


@dataclass(eq=False)
class Client:
    ws: web.WebSocketResponse
    ip: str
    topics: set[str] = field(default_factory=set)
    connected_at: float = field(default_factory=time.time)


class Hub:
    def __init__(self, ctx: Any) -> None:
        self.ctx = ctx
        self.clients: set[Client] = set()
        self.messages_out = 0
        self.bytes_out = 0

    # -------------------------------------------------------------- topics
    def known_topics(self) -> set[str]:
        topics = {"modules"}
        for c in self.ctx.scheduler.collectors.values():
            topics.update(c.topics)
            topics.add(c.topic)
        return topics

    def active_topics(self) -> set[str]:
        out: set[str] = set()
        for c in self.clients:
            out |= c.topics
        return out

    def _sync_scheduler(self) -> None:
        self.ctx.scheduler.set_active_topics(self.active_topics())

    # ----------------------------------------------------------- diffusion
    async def _send(self, client: Client, payload: str) -> bool:
        try:
            await asyncio.wait_for(client.ws.send_str(payload), SEND_TIMEOUT_S)
            self.messages_out += 1
            self.bytes_out += len(payload)
            return True
        except (asyncio.TimeoutError, ConnectionError, RuntimeError):
            return False

    async def publish(self, topic: str, data: dict[str, Any]) -> None:
        targets = [c for c in self.clients if topic in c.topics]
        if not targets:
            return
        payload = json.dumps({"t": "data", "topic": topic, "d": data}, separators=(",", ":"))
        results = await asyncio.gather(*(self._send(c, payload) for c in targets))
        for client, ok in zip(targets, results):
            if not ok:
                await client.ws.close()

    async def send_json(self, client: Client, obj: dict[str, Any]) -> None:
        await self._send(client, json.dumps(obj, separators=(",", ":")))

    # ------------------------------------------------------------- handler
    async def handle(self, request: web.Request) -> web.WebSocketResponse:
        if not is_authenticated(request):
            raise web.HTTPUnauthorized(text="token requis")
        origin = request.headers.get("Origin")
        if origin:
            origin_host = origin.split("://", 1)[-1]
            if origin_host != request.host or not is_local_host_header(origin_host):
                raise web.HTTPForbidden(text="origine refusée")

        ws = web.WebSocketResponse(heartbeat=20.0, max_msg_size=MAX_MSG_BYTES)
        await ws.prepare(request)
        client = Client(ws=ws, ip=request.remote or "?")
        self.clients.add(client)
        log.info("Client connecté : %s (%d au total)", client.ip, len(self.clients))
        await self.send_json(
            client,
            {"t": "hello", "version": __version__, "topics": sorted(self.known_topics())},
        )
        try:
            async for msg in ws:
                if msg.type == WSMsgType.TEXT:
                    await self._on_message(client, msg.data)
                elif msg.type == WSMsgType.ERROR:
                    break
        finally:
            self.clients.discard(client)
            self._sync_scheduler()
            log.info("Client déconnecté : %s (%d restant(s))", client.ip, len(self.clients))
        return ws

    async def _on_message(self, client: Client, raw: str) -> None:
        try:
            msg = json.loads(raw)
            op = msg.get("op")
        except (ValueError, AttributeError):
            await self.send_json(client, {"t": "error", "error": "json invalide"})
            return

        if op == "ping":
            await self.send_json(client, {"t": "pong", "ts": int(time.time() * 1000)})
            return

        if op in ("sub", "unsub"):
            requested = msg.get("topics")
            if not isinstance(requested, list):
                await self.send_json(client, {"t": "error", "error": "topics doit être une liste"})
                return
            topics = {t for t in requested if isinstance(t, str)} & self.known_topics()
            if op == "sub":
                new = topics - client.topics
                client.topics |= topics
                self._sync_scheduler()
                # snapshot immédiat de la dernière valeur connue
                for t in new:
                    if t == "modules":
                        await self.send_json(client, self.modules_message())
                    elif t in self.ctx.scheduler.last:
                        await self.send_json(
                            client, {"t": "data", "topic": t, "d": self.ctx.scheduler.last[t]}
                        )
            else:
                client.topics -= topics
                self._sync_scheduler()
            return

        await self.send_json(client, {"t": "error", "error": f"op inconnue : {op!r}"})

    def modules_message(self) -> dict[str, Any]:
        return {"t": "data", "topic": "modules", "d": {"modules": self.ctx.scheduler.modules_info()}}

    async def broadcast_modules(self) -> None:
        msg = self.modules_message()
        await self.publish("modules", msg["d"])

    async def close_all(self) -> None:
        await asyncio.gather(*(c.ws.close() for c in list(self.clients)), return_exceptions=True)
