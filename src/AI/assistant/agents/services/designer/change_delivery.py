"""Send the change set of an answer to Designer, which writes it into the developer's app."""

from __future__ import annotations

import asyncio
import time
from collections.abc import Awaitable, Callable
from dataclasses import dataclass, field
from typing import Any
from urllib.parse import quote

import httpx

from agents.services.git.git_ops import FileChange
from shared.config import get_config
from shared.utils.logging_utils import get_logger

config = get_config()
log = get_logger(__name__)

API_KEY_HEADER = "X-Api-Key"
# Designer waits up to 30 seconds for the lock of the working copy.
REQUEST_TIMEOUT_SECONDS = 60.0
# Long enough for a deploy of Designer. Runs take a few minutes, and the API key of the run lasts 20 minutes.
RETRY_WINDOW_SECONDS = 5 * 60.0
FIRST_RETRY_DELAY_SECONDS = 2.0
MAX_RETRY_DELAY_SECONDS = 30.0


@dataclass(frozen=True)
class ChangeDelivery:
    """What Designer did with the change set: it wrote all of it, or nothing."""

    # The files that the app has from the change set. Empty if Designer wrote nothing.
    files_changed: list[str]
    # The files that the developer changed while the assistant worked. Designer wrote nothing if there are any.
    conflicts: list[str] = field(default_factory=list)
    # Designer wrote nothing, because the developer changed the branch while the assistant worked.
    branch_changed: bool = False


class ChangeDeliveryError(Exception):
    """Designer did not take the change set."""


async def deliver_changes(
    *,
    org: str,
    app: str,
    thread_id: str,
    branch: str,
    changes: list[FileChange],
    api_key: str,
    transport: httpx.AsyncBaseTransport | None = None,
    sleep: Callable[[float], Awaitable[Any]] = asyncio.sleep,
    clock: Callable[[], float] = time.monotonic,
) -> ChangeDelivery:
    """Send the change set until Designer takes it, or raise `ChangeDeliveryError` if it refuses or the window ends."""
    url = _changes_url(org, app, thread_id)
    body = {"branch": branch, "changes": changes}
    deadline = clock() + RETRY_WINDOW_SECONDS
    delay = FIRST_RETRY_DELAY_SECONDS
    async with httpx.AsyncClient(timeout=REQUEST_TIMEOUT_SECONDS, transport=transport) as client:
        while True:
            try:
                response = await client.post(url, json=body, headers={API_KEY_HEADER: api_key})
            except httpx.TransportError as exc:
                failure = f"Could not reach Designer: {exc!r}"
            else:
                if response.is_success:
                    return _read_delivery(response)
                if response.status_code < 500:
                    raise ChangeDeliveryError(f"Designer refused the changes (HTTP {response.status_code}).")
                failure = f"Designer could not write the changes (HTTP {response.status_code})."
            if clock() + delay > deadline:
                raise ChangeDeliveryError(failure)
            log.warning("%s Sending the changes again in %.0f seconds.", failure, delay)
            await sleep(delay)
            delay = min(delay * 2, MAX_RETRY_DELAY_SECONDS)


def _changes_url(org: str, app: str, thread_id: str) -> str:
    owner = quote(org, safe="")
    name = quote(app, safe="")
    thread = quote(thread_id, safe="")
    return f"{config.DESIGNER_BASE_URL.rstrip('/')}/designer/api/{owner}/{name}/assistant/threads/{thread}/changes"


def _read_delivery(response: httpx.Response) -> ChangeDelivery:
    try:
        body = response.json()
        return ChangeDelivery(
            files_changed=[str(path) for path in body["filesChanged"]],
            conflicts=[str(path) for path in body["conflicts"]],
            branch_changed=body["branchChanged"] is True,
        )
    except (ValueError, KeyError, TypeError) as exc:
        raise ChangeDeliveryError(f"Designer answered with an unexpected response: {exc}") from exc
