"""Pydantic data models for tools, workspace config, and identities."""

from __future__ import annotations

from pydantic import BaseModel, Field

from shared_utilities.typed_json import JsonValue


class ToolInstallSpec(BaseModel):
    """Platform installation commands and package identifiers."""

    winget: str | None = None
    brew: str | None = None
    scoop: str | None = None
    direct_url: str | None = None
    check_cmd: str | None = None
    version_cmd: str | None = None


class ToolDefinition(BaseModel):
    """Tool metadata and installation specification."""

    id: str
    name: str
    description: str
    category: str = "utilities"
    install: ToolInstallSpec = Field(default_factory=ToolInstallSpec)
    recommended_roles: list[str] = Field(default_factory=list[str])
    required: bool = False
    aliases: list[str] = Field(default_factory=list[str])


class GitIdentity(BaseModel):
    """Git and SSH profile identity."""

    id: str
    name: str
    email: str
    ssh_key_path: str | None = None
    signing_key: str | None = None
    match_directory: str | None = None
    is_default: bool = False


class SkillPluginSource(BaseModel):
    """Registered skill plugin or vendored upstream repository."""

    name: str
    location: str  # Git URL or local directory path
    enabled: bool = True


class DevenvConfig(BaseModel):
    """User/workspace-level devenv configuration."""

    identities: list[GitIdentity] = Field(default_factory=list[GitIdentity])
    saved_roles: list[str] = Field(default_factory=list[str])
    preferred_agent: str | None = "claude"
    custom_catalogs: list[str] = Field(default_factory=list[str])
    skill_plugins: list[SkillPluginSource] = Field(default_factory=list[SkillPluginSource])
    extra_settings: dict[str, JsonValue] = Field(default_factory=dict[str, JsonValue])
