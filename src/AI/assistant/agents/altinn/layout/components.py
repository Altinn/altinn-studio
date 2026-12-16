"""Read the components of a layout file."""

from __future__ import annotations

from collections.abc import Iterable
from typing import Any

NAVIGATION_COMPONENT_TYPES = frozenset({"NavigationButtons", "NavigationBar"})
CUSTOM_BUTTON_TYPE = "CustomButton"
CLIENT_ACTION_TYPE = "ClientAction"
PAGE_ACTION_IDS = frozenset({"nextPage", "previousPage", "navigateToPage"})


def layout_components(parsed: Any) -> list[Any] | None:
    """`data.layout` of a parsed layout file, or None when it has no list there."""
    data = parsed.get("data") if isinstance(parsed, dict) else None
    layout = data.get("layout") if isinstance(data, dict) else None
    return layout if isinstance(layout, list) else None


def text_key_bindings(component: Any) -> dict[str, str]:
    """The text keys of a component's `textResourceBindings`, by binding. A binding to an expression has no key."""
    bindings = component.get("textResourceBindings") if isinstance(component, dict) else None
    if not isinstance(bindings, dict):
        return {}
    return {name: key for name, key in bindings.items() if isinstance(key, str) and key.strip()}


def has_navigation(components: Iterable[Any]) -> bool:
    """True when a component goes to another page: a navigation component, or a `CustomButton` with a page action."""
    return any(_navigates(c) for c in components)


def _navigates(component: Any) -> bool:
    if not isinstance(component, dict):
        return False
    if component.get("type") in NAVIGATION_COMPONENT_TYPES:
        return True
    actions = component.get("actions") if component.get("type") == CUSTOM_BUTTON_TYPE else None
    return isinstance(actions, list) and any(_is_page_action(action) for action in actions)


def _is_page_action(action: Any) -> bool:
    return isinstance(action, dict) and action.get("type") == CLIENT_ACTION_TYPE and action.get("id") in PAGE_ACTION_IDS
