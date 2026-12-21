"""These tests examine how the agent sends a change set to Designer, and when it sends it again."""

from __future__ import annotations

import json

import httpx
import pytest

from agents.services.designer import ChangeDelivery, ChangeDeliveryError, change_delivery, deliver_changes
from agents.services.git.git_ops import FileChange

API_KEY = "run-key"
CHANGES = [FileChange(path="App/ui/layouts/Side1.json", baseSha256="abc", dataBase64="e30=")]
APPLIED = {"filesChanged": ["App/ui/layouts/Side1.json"], "conflicts": [], "branchChanged": False}


@pytest.fixture(autouse=True)
def designer_base_url(monkeypatch):
    monkeypatch.setattr(change_delivery.config, "DESIGNER_BASE_URL", "http://designer.test/")


class _Clock:
    """Time that passes only when the client waits."""

    def __init__(self):
        self.now = 0.0
        self.waits: list[float] = []

    def __call__(self) -> float:
        return self.now

    async def sleep(self, seconds: float) -> None:
        self.waits.append(seconds)
        self.now += seconds


async def _deliver(handler, clock: _Clock | None = None) -> ChangeDelivery:
    clock = clock or _Clock()
    return await deliver_changes(
        org="ttd",
        app="my-app",
        thread_id="0b8d6a1c-5d1e-4f43-9c31-0f5c1f0e4a7b",
        branch="master",
        changes=CHANGES,
        api_key=API_KEY,
        transport=httpx.MockTransport(handler),
        sleep=clock.sleep,
        clock=clock,
    )


async def test_posts_the_change_set_to_the_thread_with_the_key_of_the_run():
    requests: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        requests.append(request)
        return httpx.Response(200, json=APPLIED)

    await _deliver(handler)

    [request] = requests
    assert str(request.url) == (
        "http://designer.test/designer/api/ttd/my-app/assistant/threads/0b8d6a1c-5d1e-4f43-9c31-0f5c1f0e4a7b/changes"
    )
    assert request.headers["X-Api-Key"] == API_KEY
    assert json.loads(request.content) == {"branch": "master", "changes": CHANGES}


async def test_returns_the_files_that_designer_wrote():
    delivery = await _deliver(lambda _: httpx.Response(200, json=APPLIED))

    assert delivery == ChangeDelivery(files_changed=["App/ui/layouts/Side1.json"])


@pytest.mark.parametrize(
    ("answer", "expected"),
    [
        pytest.param(
            {"filesChanged": [], "conflicts": ["App/ui/layouts/Side1.json"], "branchChanged": False},
            ChangeDelivery(files_changed=[], conflicts=["App/ui/layouts/Side1.json"]),
            id="conflict",
        ),
        pytest.param(
            {"filesChanged": [], "conflicts": [], "branchChanged": True},
            ChangeDelivery(files_changed=[], branch_changed=True),
            id="branch-changed",
        ),
    ],
)
async def test_returns_why_designer_wrote_nothing(answer, expected):
    delivery = await _deliver(lambda _: httpx.Response(200, json=answer))

    assert delivery == expected


async def test_sends_the_change_set_again_while_designer_is_unreachable_or_fails():
    answers = iter(
        [
            httpx.ConnectError("Connection refused"),
            httpx.Response(503),
            httpx.ReadTimeout("The answer did not come"),
            httpx.Response(200, json=APPLIED),
        ]
    )

    def handler(_: httpx.Request) -> httpx.Response:
        answer = next(answers)
        if isinstance(answer, Exception):
            raise answer
        return answer

    clock = _Clock()

    delivery = await _deliver(handler, clock)

    assert delivery.files_changed == ["App/ui/layouts/Side1.json"]
    assert clock.waits == [2.0, 4.0, 8.0]


@pytest.mark.parametrize("status_code", [400, 401, 403, 404, 413])
async def test_does_not_send_a_change_set_that_designer_refused_again(status_code):
    requests: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        requests.append(request)
        return httpx.Response(status_code)

    with pytest.raises(ChangeDeliveryError, match=f"HTTP {status_code}"):
        await _deliver(handler)

    assert len(requests) == 1


async def test_stops_at_the_end_of_the_retry_window():
    clock = _Clock()

    with pytest.raises(ChangeDeliveryError, match="HTTP 502"):
        await _deliver(lambda _: httpx.Response(502), clock)

    assert sum(clock.waits) <= change_delivery.RETRY_WINDOW_SECONDS
    assert max(clock.waits) == change_delivery.MAX_RETRY_DELAY_SECONDS


async def test_reports_an_answer_that_it_cannot_read():
    with pytest.raises(ChangeDeliveryError, match="unexpected response"):
        await _deliver(lambda _: httpx.Response(200, json={"files": []}))
