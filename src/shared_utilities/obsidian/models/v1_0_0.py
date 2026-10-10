from __future__ import annotations

from typing import ClassVar

from pydantic import BaseModel, ConfigDict, Field


class QueueItem(BaseModel):
    """
    Strongly typed representation of a queue item (v1.0.0).
    """

    bid: str
    source: str = ""
    url: str = ""
    title: str = ""
    cat: str = ""
    cat_s: str = ""
    notes: str = ""
    summary: str = ""
    error: str = ""
    depth: int = 0
    priority: int = 0
    enrichment_attempted: bool = False
    status: str = "pending"
    folder_path: list[str] = Field(default_factory=list)
    tags: list[str] = Field(default_factory=list)
    quality_score: float = 0.0
    created_at: int = 0
    updated_at: int = 0

    model_config: ClassVar[ConfigDict] = ConfigDict(from_attributes=True)
