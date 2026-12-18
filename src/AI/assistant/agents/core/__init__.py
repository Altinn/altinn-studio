"""Agentic core: the model-driven loop with its provider adapters, tool registry, built-in tools and message types."""

from .compaction import CompactionConfig
from .context import SessionContext, build_system_prompt
from .llm_adapter import (
    AnthropicAdapter,
    LLMAdapter,
    OpenAIAdapter,
    build_adapter,
)
from .loop import EventCallback, LoopResult, TerminationReason, run_loop
from .messages import (
    AssistantMessage,
    ContentBlock,
    Message,
    TextBlock,
    ToolResultBlock,
    ToolUseBlock,
    UserMessage,
    extract_text,
    extract_tool_uses,
)
from .registry import (
    PreparedCall,
    ToolArgsInvalidError,
    ToolNotFoundError,
    ToolRegistry,
)
from .skills import Skill, discover_skills, format_skill_listing
from .tool import LoopContext, PermissionResult, Tool, ToolResult
from .tools import (
    DatamodelSyncTool,
    DiscardFileChangesTool,
    EditFileTool,
    LayoutPropsTool,
    PolicySubjectsTool,
    ReadFileTool,
    SaveChangesTool,
    ScanRepoTool,
    SkillTool,
    VerifyChangesTool,
    WebFetchTool,
    WriteFileTool,
)

__all__ = [
    "AnthropicAdapter",
    "AssistantMessage",
    "CompactionConfig",
    "ContentBlock",
    "DatamodelSyncTool",
    "DiscardFileChangesTool",
    "EditFileTool",
    "EventCallback",
    "LLMAdapter",
    "LayoutPropsTool",
    "LoopContext",
    "LoopResult",
    "Message",
    "OpenAIAdapter",
    "PermissionResult",
    "PolicySubjectsTool",
    "PreparedCall",
    "ReadFileTool",
    "SaveChangesTool",
    "ScanRepoTool",
    "SessionContext",
    "Skill",
    "SkillTool",
    "TerminationReason",
    "TextBlock",
    "Tool",
    "ToolArgsInvalidError",
    "ToolNotFoundError",
    "ToolRegistry",
    "ToolResult",
    "ToolResultBlock",
    "ToolUseBlock",
    "UserMessage",
    "VerifyChangesTool",
    "WebFetchTool",
    "WriteFileTool",
    "build_adapter",
    "build_system_prompt",
    "discover_skills",
    "extract_text",
    "extract_tool_uses",
    "format_skill_listing",
    "run_loop",
]
