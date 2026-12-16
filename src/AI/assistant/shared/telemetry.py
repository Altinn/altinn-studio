"""Attribute names for the values that log records carry in `extra=`."""

ERROR_TYPE = "error.type"
GEN_AI_PROMPT_NAME = "gen_ai.prompt.name"
GEN_AI_REQUEST_MAX_TOKENS = "gen_ai.request.max_tokens"
GEN_AI_REQUEST_MODEL = "gen_ai.request.model"
GEN_AI_TOOL_NAME = "gen_ai.tool.name"
LANGFUSE_TRACE_ID = "altinn.studio_assistant.langfuse.trace_id"
LANGFUSE_OBSERVATION_ID = "altinn.studio_assistant.langfuse.observation_id"


def error_type(exc: BaseException) -> str:
    """The value of `error.type` for an exception: its class, never its message."""
    return type(exc).__qualname__
