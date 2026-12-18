"""Runs one turn: the request gate, then spec when there are attachments, then the agentic loop."""

import asyncio

from langfuse import get_client, propagate_attributes
from opentelemetry import trace as otel_trace

from agents.services.decisions import judge_request
from agents.services.events import AgentEvent, EventSink, sink
from shared import telemetry
from shared.utils.langfuse_utils import (
    flush_langfuse,
    get_current_trace_id,
    init_langfuse,
    is_langfuse_enabled,
    propagate_span_attributes,
)
from shared.utils.logging_utils import get_logger
from shared.utils.pii_masking import session_masker

from .nodes.agentic_loop_node import handle as agentic_loop_node
from .nodes.spec_node import handle as spec_node
from .state import AgentState

log = get_logger(__name__)


class WorkflowCancelled(Exception):
    """Raised when a workflow is cancelled by the user."""


def _raise_if_cancelled(state: AgentState, event_sink: EventSink) -> None:
    if event_sink.is_cancelled(state.session_id):
        raise WorkflowCancelled(f"Session {state.session_id} was cancelled")


async def _run_steps(state: AgentState, event_sink: EventSink) -> AgentState:
    """Spec runs first when there are attachments, in chat and write runs alike:
    a question about an uploaded PDF needs the extracted content just as much as
    a change request does.
    """
    if state.attachments:
        _raise_if_cancelled(state, event_sink)
        state = await spec_node(state)
    _raise_if_cancelled(state, event_sink)
    return await agentic_loop_node(state)


WORKFLOW_TRACE_NAME = "Altinity Agent Workflow"

_DECLINE_MESSAGE = (
    "Beklager, systemet stoppet meldingen din fordi den ikke så ut til å gjelde appen eller Altinn Studio. "
    "Kan du skrive litt mer om hva du mener?"
)
_UNSAFE_GOAL_MESSAGE = (
    "Jeg kan dessverre ikke utføre denne forespørselen, fordi den kan føre til "
    "en utrygg eller utilsiktet endring. Du kan gjerne omformulere den."
)
_GATE_UNAVAILABLE_MESSAGE = (
    "Jeg får ikke kontakt med modellen som vurderer forespørsler akkurat nå, så "
    "jeg stopper her i stedet for å fortsette uten den sjekken. Prøv igjen om "
    "litt."
)


class GoalRejected(Exception):
    """Raised when a gate rejects the user's goal."""

    def __init__(self, message: str, *, reason: str):
        super().__init__(message)
        self.message = message
        self.reason = reason


async def _gate_goal(state: AgentState, event_sink: EventSink) -> str | None:
    """Judge the goal with one decisions call before the steps, in chat and write runs alike.
    Returns the decline text when a chat question that is not relevant has been answered, so the
    caller skips the steps, and raises GoalRejected for every other rejection."""
    _raise_if_cancelled(state, event_sink)
    attachment_names = [attachment.name for attachment in state.attachments or []]
    judgment = await judge_request(state.user_goal, attachment_names, state.conversation_history)
    # The gate is a model call, so a cancel can land while it runs.
    _raise_if_cancelled(state, event_sink)

    if judgment is None:
        raise GoalRejected(_GATE_UNAVAILABLE_MESSAGE, reason=telemetry.GATE_UNAVAILABLE)
    if not judgment.safe:
        raise GoalRejected(_UNSAFE_GOAL_MESSAGE, reason=telemetry.UNSAFE)
    if not judgment.relevant:
        if state.allow_app_changes:
            raise GoalRejected(_DECLINE_MESSAGE, reason=telemetry.OUT_OF_SCOPE)
        if not _emit_chat_decline(state, event_sink, _DECLINE_MESSAGE):
            raise WorkflowCancelled(f"Session {state.session_id} was cancelled")
        return _DECLINE_MESSAGE
    return None


def _emit_chat_decline(state: AgentState, event_sink: EventSink, decline_text: str) -> bool:
    """Deliver an out-of-scope decline as a normal chat turn.

    A declined question is not an error: the frontend gets the same
    assistant_message + terminal status pair a real answer produces, and
    the decline lands in conversation history so follow-up turns see it.

    Returns False when the session was cancelled and nothing was delivered.
    """
    decline_data = {
        "author": "assistant",
        "content": decline_text,
        "filesChanged": [],
        "sources": [],
    }
    # Same event identity as a real answer: lets the frontend dedupe
    # redelivered events and submit feedback on the decline.
    trace_id = state.trace_id or get_current_trace_id()
    if trace_id:
        decline_data["traceId"] = trace_id
    return event_sink.deliver_unless_cancelled(
        state.session_id,
        [
            AgentEvent(
                type="assistant_message",
                session_id=state.session_id,
                data=decline_data,
            ),
            AgentEvent(
                type="status",
                session_id=state.session_id,
                data={
                    "done": True,
                    "success": True,
                    "status": "completed",
                    "message": "Spørsmålet ligger utenfor det assistenten kan hjelpe med",
                },
            ),
        ],
        history=("assistant", decline_text),
    )


def _mark_as_experiment_item(state: AgentState, root_span) -> dict[str, str]:
    """Declare this trace one item of a dataset run.

    Returns the attributes that the child spans must carry too.
    """
    if not state.experiment:
        return {}
    span = otel_trace.get_current_span()
    if span.is_recording():
        for key, value in state.experiment.root_span_attributes(root_span.id).items():
            span.set_attribute(key, value)
    return state.experiment.span_attributes(root_span.id)


async def run_once(state: AgentState, event_sink: EventSink | None = None):
    """Run one complete workflow loop with unified tracing"""
    if event_sink is None:
        event_sink = sink

    # Initialize Langfuse
    init_langfuse()
    langfuse = get_client() if is_langfuse_enabled() else None

    # Use start_as_current_observation as the root - this creates a trace and sets context
    # so all nested observations will be children of this root
    if langfuse:
        history_for_trace = [{"role": m.role, "content": m.content[:300]} for m in state.conversation_history]
        with langfuse.start_as_current_observation(
            trace_context=telemetry.run_trace_context(),
            as_type="span",
            name=WORKFLOW_TRACE_NAME,
            input={
                "user_goal": str(state.user_goal)[:500],
                "repo_path": str(state.repo_path),
                "session_id": str(state.session_id),
                "conversation_history": history_for_trace,
            },
            metadata={
                "span_type": "AGENT",
                "full_goal_length": len(str(state.user_goal)),
                "session_id": str(state.session_id),
                "developer": state.developer,
                "app_name": state.app_name,
                "repo_owner": state.repo_owner,
            },
        ) as root_span:
            state.trace_id = get_current_trace_id()
            experiment_attributes = _mark_as_experiment_item(state, root_span)
            with (
                propagate_span_attributes(experiment_attributes),
                propagate_attributes(
                    user_id=state.cost_org,
                    session_id=str(state.session_id),
                    trace_name=WORKFLOW_TRACE_NAME,
                ),
            ):
                try:
                    decline_text = await _gate_goal(state, event_sink)
                    if decline_text is not None:
                        # The decline IS the workflow result — record it in the
                        # trace output so the evaluators (in particular
                        # no_irrelevant_responses) see declined turns too.
                        root_span.update(
                            output={
                                "success": True,
                                "changed_files": [],
                                "verify_notes": [],
                                "summary": decline_text,
                                "sources": [],
                                "commit": None,
                                "next_action": "declined_out_of_scope",
                            }
                        )
                        return None

                    final_state = await _run_steps(state, event_sink)

                    # The trace output is what LLM-as-a-judge evaluators (and
                    # dataset-run experiments) see as {{output}} — carry the
                    # actual result, not just counters.
                    # LLM-as-a-judge evaluation runs as Langfuse-managed
                    # evaluators (Evaluation → Rules in the UI), triggered by
                    # this observation — nothing is scored from code.  The
                    # `sources` list gives the no_hallucination evaluator
                    # ground truth for what the agent actually consulted.
                    assistant_response = final_state.assistant_response or {}
                    root_span.update(
                        output={
                            "success": bool(final_state.tests_passed),
                            "changed_files": sorted(final_state.changed_files),
                            "verify_notes": final_state.verify_notes[:30],
                            "summary": str(assistant_response.get("text") or assistant_response.get("response") or "")[
                                :4000
                            ],
                            "sources": assistant_response.get("sources") or [],
                            "commit": assistant_response.get("commit"),
                            "next_action": final_state.next_action,
                        }
                    )

                except Exception as e:
                    root_span.update(output={"error": str(e)}, metadata={"error": str(e)})
                    raise
    else:
        decline_text = await _gate_goal(state, event_sink)
        if decline_text is not None:
            return None
        final_state = await _run_steps(state, event_sink)

    _raise_if_cancelled(state, event_sink)

    # Send completion event
    success = bool(final_state.tests_passed)
    notes = final_state.verify_notes
    if success:
        message = "Task completed successfully"
    else:
        message = "Task failed: " + "; ".join(str(n) for n in notes) if notes else "Task completed with issues"
    event_sink.send(
        AgentEvent(
            type="status",
            session_id=final_state.session_id,
            data={"done": True, "success": success, "status": "completed" if success else "failed", "message": message},
        )
    )

    return final_state


def run_in_background(state: AgentState, event_sink: EventSink | None = None):
    """Start workflow in background task"""
    if event_sink is None:
        event_sink = sink
    request = otel_trace.get_current_span().get_span_context()

    async def _run_and_report(run: telemetry.Run):
        try:
            with session_masker(state.session_id):
                run.finish(await run_once(state, event_sink))
        except WorkflowCancelled:
            run.outcome = telemetry.CANCELLED
        except GoalRejected as e:
            run.reject(e.reason)
            event_sink.deliver_unless_cancelled(
                state.session_id,
                [
                    AgentEvent(
                        type="error",
                        session_id=state.session_id,
                        data={
                            "done": True,
                            "success": False,
                            "status": "rejected",
                            "message": e.message,
                        },
                    )
                ],
                history=("assistant", e.message),
            )
        except Exception as e:
            if event_sink.is_cancelled(state.session_id):
                run.outcome = telemetry.CANCELLED
                return
            run.fail(telemetry.error_type(e))
            log.exception("The run failed")
            event_sink.send(
                AgentEvent(
                    type="error",
                    session_id=state.session_id,
                    data={
                        "done": True,
                        "success": False,
                        "status": "error",
                        "message": "Noe gikk galt, og forespørselen stoppet.  Prøv igjen om litt.",
                    },
                )
            )
        finally:
            # Force Langfuse to export buffered spans now instead of waiting for
            # the BatchSpanProcessor's periodic flush. Without this the trace can
            # sit invisible in the UI until the next batch tick (or process exit).
            flush_langfuse()

    async def _run():
        with telemetry.agent_run(state, request) as run:
            await _run_and_report(run)

    # Create background task
    task = asyncio.create_task(_run())
    return task
