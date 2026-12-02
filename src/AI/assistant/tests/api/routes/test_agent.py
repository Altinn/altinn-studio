import base64
import contextlib
import subprocess
from pathlib import Path
from unittest.mock import Mock, patch

import pytest
from fastapi.testclient import TestClient

from api.main import app
from api.routes.agent import (
    ALL_DEVELOPERS_LIMIT,
    PER_DEVELOPER_LIMIT,
    rate_limit_start_all_developers,
    rate_limit_start_developer,
)

START_PATH = "/api/agent/start"
# The developer's version: a BOM, CRLF line endings and text that the template does not have.
SIDE1 = b'\xef\xbb\xbf{\r\n  "data": {}\r\n}'


def _headers(developer: str) -> dict[str, str]:
    return {"X-Developer": developer, "X-Api-Key": "test-key"}


def _start_payload() -> dict:
    return {
        "session_id": "session-1",
        "goal": "Add a field to the form",
        "org": "ttd",
        "app": "my-app",
        "files": [{"path": "App/ui/layouts/Side1.json", "dataBase64": base64.b64encode(SIDE1).decode()}],
        "branch": "master",
        "cost_org": "ttd",
    }


@pytest.fixture(autouse=True)
def reset_rate_limiters():
    """Limiters are module-level singletons, so their counts leak between tests."""
    rate_limit_start_developer._hits_per_group.clear()
    rate_limit_start_all_developers._hits_per_group.clear()
    yield


@contextlib.contextmanager
def _stubbed_agent_start(working_copies: Path):
    """Stub the side effects of a successful start so the body returns 200 without running the agent."""
    sink_stub = Mock()
    sink_stub.get_conversation_history.return_value = []
    with (
        patch("agents.services.git.git_ops.WORKING_COPIES", working_copies),
        patch("api.routes.agent.run_in_background"),
        patch("api.routes.agent.sink", sink_stub),
    ):
        yield


def _post_start(client: TestClient, developer: str):
    return client.post(START_PATH, json=_start_payload(), headers=_headers(developer))


def _exhaust_developer(client: TestClient, developer: str) -> None:
    for _ in range(PER_DEVELOPER_LIMIT):
        assert _post_start(client, developer).status_code == 200


class TestStartAgentRateLimiting:
    def test_allows_requests_up_to_the_per_developer_limit(self, tmp_path):
        with _stubbed_agent_start(tmp_path):
            client = TestClient(app)
            _exhaust_developer(client, "kari")

    def test_rejects_the_request_that_exceeds_the_per_developer_limit(self, tmp_path):
        with _stubbed_agent_start(tmp_path):
            client = TestClient(app)
            _exhaust_developer(client, "kari")
            response = _post_start(client, "kari")

        assert response.status_code == 429
        assert "Retry-After" in response.headers

    def test_developers_are_limited_independently(self, tmp_path):
        with _stubbed_agent_start(tmp_path):
            client = TestClient(app)
            _exhaust_developer(client, "kari")
            response = _post_start(client, "ola")

        assert response.status_code == 200

    def test_rejects_a_missing_developer_header_with_400(self, tmp_path):
        with _stubbed_agent_start(tmp_path):
            response = TestClient(app).post(START_PATH, json=_start_payload(), headers={"X-Api-Key": "test-key"})

        assert response.status_code == 400

    def test_rejects_when_the_all_developers_limit_is_exceeded(self, tmp_path):
        developers_needed_to_fill_global_budget = ALL_DEVELOPERS_LIMIT // PER_DEVELOPER_LIMIT
        with _stubbed_agent_start(tmp_path):
            client = TestClient(app)
            for index in range(developers_needed_to_fill_global_budget):
                _exhaust_developer(client, f"dev-{index}")
            response = _post_start(client, "a-fresh-developer")

        assert response.status_code == 429


class TestPermissionGateDefaults:
    """The write-permission flag must fail closed everywhere it has a default."""

    def test_start_request_defaults_to_read_only(self):
        from api.routes.agent import StartReq

        request = StartReq(session_id="sess-1", goal="add a field", org="ttd", app="repo", files=[], cost_org="ttd")

        assert request.allow_app_changes is False

    def test_agent_state_defaults_to_read_only(self):
        from agents.graph.state import AgentState

        state = AgentState(
            session_id="sess-1",
            user_goal="add a field",
            repo_path="/tmp/repo",
            app_name="test-app",
            developer="dev",
            repo_owner="ttd",
            cost_org="ttd",
        )

        assert state.allow_app_changes is False


class TestCostOrg:
    def test_takes_the_repo_owner_and_the_cost_org_from_the_request(self, tmp_path):
        payload = {**_start_payload(), "org": "kari", "cost_org": "ttd"}
        with _stubbed_agent_start(tmp_path), patch("api.routes.agent.run_in_background") as run_in_background:
            response = TestClient(app).post(START_PATH, json=payload, headers=_headers("kari"))

        assert response.status_code == 200
        state = run_in_background.call_args.args[0]
        assert state.repo_owner == "kari"
        assert state.cost_org == "ttd"

    def test_rejects_a_request_without_cost_org(self, tmp_path):
        payload = _start_payload()
        del payload["cost_org"]
        with _stubbed_agent_start(tmp_path):
            response = TestClient(app).post(START_PATH, json=payload, headers=_headers("kari"))

        assert response.status_code == 422


class TestWorkingCopy:
    def test_the_session_works_on_the_files_of_the_request_committed_as_the_baseline(self, tmp_path):
        with _stubbed_agent_start(tmp_path), patch("api.routes.agent.run_in_background") as run_in_background:
            response = _post_start(TestClient(app), "kari")

        assert response.status_code == 200
        state = run_in_background.call_args.args[0]
        assert (Path(state.repo_path) / "App/ui/layouts/Side1.json").read_bytes() == SIDE1
        head = subprocess.run(["git", "rev-parse", "HEAD"], cwd=state.repo_path, capture_output=True, text=True)
        assert state.start_commit == head.stdout.strip()
        assert state.branch == "master"

    @pytest.mark.parametrize("path", ["../outside.json", "/etc/passwd", ".git/config", "App/.git/hooks/pre-commit"])
    def test_rejects_a_path_out_of_the_app_before_the_session_is_registered(self, tmp_path, path):
        payload = {**_start_payload(), "files": [{"path": path, "dataBase64": ""}]}
        with _stubbed_agent_start(tmp_path), patch("api.routes.agent.sink") as sink_stub:
            response = TestClient(app).post(START_PATH, json=payload, headers=_headers("kari"))

        assert response.status_code == 422
        sink_stub.register_developer_session.assert_not_called()
        assert not list(tmp_path.iterdir())
