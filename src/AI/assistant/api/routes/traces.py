from fastapi import APIRouter, HTTPException, Response
from pydantic import BaseModel, field_validator

from services.traces import delete_expired_traces
from shared.utils.langfuse_utils import delete_score, score_validation
from shared.utils.logging_utils import get_logger

router = APIRouter(prefix="/api/traces")
log = get_logger(__name__)

FEEDBACK_SCORE_NAME = "user_feedback"
FEEDBACK_COMMENT_MAX_LENGTH = 10000


class FeedbackReq(BaseModel):
    """User feedback (thumbs up/down) on an assistant message, recorded as a Langfuse score."""

    thumbs_up: bool
    comment: str | None = None

    @field_validator("comment")
    @classmethod
    def _validate_comment(cls, v: str | None) -> str | None:
        if v is None:
            return v
        if len(v) > FEEDBACK_COMMENT_MAX_LENGTH:
            raise ValueError(f"comment must not exceed {FEEDBACK_COMMENT_MAX_LENGTH} characters")
        return v


@router.put("/{trace_id}/feedback", status_code=204)
async def submit_feedback(trace_id: str, req: FeedbackReq):
    """Record the vote as the Langfuse score of the trace, in place of an earlier vote."""
    score_validation(
        name=FEEDBACK_SCORE_NAME,
        passed=req.thumbs_up,
        trace_id=trace_id,
        comment=req.comment or "",
        score_id=_feedback_score_id(trace_id),
    )
    return Response(status_code=204)


@router.delete("/{trace_id}/feedback", status_code=204)
async def clear_feedback(trace_id: str):
    """Removes the user's feedback score from the given trace."""
    delete_score(_feedback_score_id(trace_id))
    return Response(status_code=204)


def _feedback_score_id(trace_id: str) -> str:
    return f"{trace_id}:{FEEDBACK_SCORE_NAME}"


@router.post("/delete-expired")
async def clean_up_traces() -> dict[str, int]:
    """Deletes Langfuse traces older than the retention window.

    Triggered nightly by the Designer scheduler. The agents
    service owns the Langfuse credentials, so the deletion happens here.
    """
    try:
        deleted_count = await delete_expired_traces()
    except Exception as e:
        log.exception("Scheduled trace cleanup (delete-expired) failed")
        raise HTTPException(status_code=500, detail="Trace cleanup failed") from e
    return {"deleted": deleted_count}
