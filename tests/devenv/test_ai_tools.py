"""Tests for AI tools configuration merging."""

import pytest

from shared_utilities.devenv.steps.ai_tools.claude_code import (
    BASELINE_PERMISSIONS_ALLOW,
    merge_claude_settings,
)
from shared_utilities.devenv.steps.ai_tools.opencode import (
    merge_dicts_non_destructive,
)


@pytest.mark.ci
def test_claude_code_union_merge():
    # Existing settings with custom preference and custom allow item
    existing = {
        "model": "claude-3-5-sonnet",
        "permissions": {
            "allow": ["Bash(my_custom_script:*)"],
            "defaultMode": "dontAcceptEdits",
        },
    }

    merged, changes = merge_claude_settings(existing)

    # Custom model preference should NOT be clobbered
    assert merged["model"] == "claude-3-5-sonnet"
    # Custom permission should NOT be clobbered
    assert merged["permissions"]["defaultMode"] == "dontAcceptEdits"

    # Baseline permissions should be added to allow list
    for entry in BASELINE_PERMISSIONS_ALLOW:
        assert entry in merged["permissions"]["allow"]

    # Original custom permission must still be preserved
    assert "Bash(my_custom_script:*)" in merged["permissions"]["allow"]


@pytest.mark.ci
def test_opencode_merge_non_destructive():
    existing = {
        "agent": {
            "explore": {"model": "my-custom-model"},
        },
        "custom_key": 123,
    }
    defaults = {
        "agent": {
            "explore": {"model": "default-explore"},
            "general": {"model": "default-general"},
        },
        "new_key": "val",
    }

    merge_dicts_non_destructive(existing, defaults)

    assert existing["agent"]["explore"]["model"] == "my-custom-model"
    assert existing["agent"]["general"]["model"] == "default-general"
    assert existing["custom_key"] == 123
    assert existing["new_key"] == "val"
