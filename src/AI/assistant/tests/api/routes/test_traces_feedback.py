from unittest.mock import patch

from fastapi.testclient import TestClient

from api.main import app

VALID_TRACE_ID = "trace-abc-123"
FEEDBACK_PATH = f"/api/traces/{VALID_TRACE_ID}/feedback"


def _put_feedback(payload):
    return TestClient(app).put(FEEDBACK_PATH, json=payload)


def _delete_feedback():
    return TestClient(app).delete(FEEDBACK_PATH)


class TestFeedbackEndpoint:
    def test_thumbs_up_writes_score_and_returns_204(self):
        with patch("api.routes.traces.score_validation") as mock_score:
            response = _put_feedback({"thumbs_up": True})

        assert response.status_code == 204
        mock_score.assert_called_once_with(
            name="user_feedback",
            passed=True,
            trace_id=VALID_TRACE_ID,
            comment="",
            score_id=f"{VALID_TRACE_ID}:user_feedback",
        )

    def test_revote_without_comment_clears_the_previous_one(self):
        with patch("api.routes.traces.score_validation") as mock_score:
            response = _put_feedback({"thumbs_up": False})

        assert response.status_code == 204
        assert mock_score.call_args.kwargs["comment"] == ""

    def test_thumbs_down_with_comment_is_forwarded(self):
        with patch("api.routes.traces.score_validation") as mock_score:
            response = _put_feedback({"thumbs_up": False, "comment": "Svaret var ikke nyttig."})

        assert response.status_code == 204
        mock_score.assert_called_once_with(
            name="user_feedback",
            passed=False,
            trace_id=VALID_TRACE_ID,
            comment="Svaret var ikke nyttig.",
            score_id=f"{VALID_TRACE_ID}:user_feedback",
        )

    def test_comment_over_max_length_returns_422(self):
        with patch("api.routes.traces.score_validation") as mock_score:
            response = _put_feedback({"thumbs_up": True, "comment": "x" * 10001})

        assert response.status_code == 422
        mock_score.assert_not_called()


class TestClearFeedbackEndpoint:
    def test_deletes_the_score_and_returns_204(self):
        with patch("api.routes.traces.delete_score") as mock_delete:
            response = _delete_feedback()

        assert response.status_code == 204
        mock_delete.assert_called_once_with(f"{VALID_TRACE_ID}:user_feedback")
