"""Domain taxonomy, time-sensitivity rubrics, quality scales, and triage decision calibration."""

from __future__ import annotations

import functools
from dataclasses import dataclass

import duckdb

DOMAIN_CHOICES = {
    "science_math": "Mathematics, theoretical physics, chemistry, foundational science, computer science theory",
    "architecture": (
        "Software architecture, distributed systems, system design, event sourcing, microservices, consensus"
    ),
    "engineering": (
        "Software craftsmanship, systems programming, debugging, performance engineering, code quality, testing"
    ),
    "languages": "Programming languages (C#, F#, Rust, TypeScript, Python, Go) and language internals",
    "data_engineering": (
        "Data engineering, databases, SQL, query engines, analytics, Parquet, streaming, storage internals"
    ),
    "ai_ml": "Artificial intelligence, machine learning, LLMs, neural networks, agents, AI tools",
    "cloud_infra": "Cloud platforms (AWS, Azure, GCP), Kubernetes, Docker, infrastructure-as-code, DevOps, CI/CD",
    "tools": "Developer tools, CLIs, IDEs, terminals, productivity utilities, dev workflow optimization",
    "leadership": "Engineering management, team leadership, organization design, career growth, culture",
    "transit_infrastructure": "Railways, transit networks, civil infrastructure, urban planning, transport systems",
    "hardware_homelab": "PC hardware, GPU/CPU deep dives, homelab, servers, networking, DIY electronics",
    "media_craft": "Digital photography, cinematography, video essays, storytelling, film analysis",
    "fitness_health": "Strength training, gym technique, exercise science, nutrition, recovery",
    "tech_commentary": "Developer commentary, tech news, release reactions, tech podcasts, industry gossip",
    "sports": "Football / Premier League, match tactics, player analysis, sports commentary",
    "entertainment": "Gaming, comedy, music, casual YouTube entertainment, memes",
}

DOMAIN_TO_VAULT_FOLDER = {
    "science_math": "Resources/University",
    "architecture": "Resources/Engineering/Architecture",
    "engineering": "Resources/Engineering/Engineering-Process",
    "languages": "Resources/Languages",
    "data_engineering": "Resources/Data/Databases",
    "ai_ml": "Resources/Engineering/AI",
    "cloud_infra": "Resources/Cloud",
    "tools": "Resources/Tools",
    "leadership": "Resources/Leadership",
    "transit_infrastructure": "Resources/Personal/General",
    "hardware_homelab": "Resources/Personal/Tech",
    "media_craft": "Resources/Design",
    "fitness_health": "Resources/Personal/General",
    "tech_commentary": "Resources/Personal/Tech",
    "sports": "Resources/Personal",
    "entertainment": "Resources/Personal/Games",
}

TIME_SENSITIVITY = {
    "evergreen": (
        "Foundational concepts, enduring principles, core science/mathematics, historical analysis, "
        "or deep reference material that retains long-term value"
    ),
    "slow_moving": "Established practices, mature paradigms, educational series evolving slowly over years",
    "versioned": "Bound to a specific software version, product cycle, or temporary specification",
    "current_events": "News, match reports, product releases, industry commentary, drama, reaction content",
    "ephemeral": "Clickbait, quick clips, short-lived memes, disposable entertainment, casual banter",
}

QUALITY_LEVELS = [
    ("low", "Trivial clickbait, low-effort reaction, disposable news clip, or fluff with minimal substance"),
    ("medium", "Engaging overview, practical guide, match highlight, or standard commentary"),
    ("high", "Well-researched deep dive, technical talk, high-production documentary, or expert analysis"),
    ("essential", "Masterclass lecture, primary source, foundational reference, or seminal piece of work"),
]

ACTION_CHOICES = {
    "index_to_vault": "High-value evergreen talk, masterclass, or deep reference to index in personal notes",
    "keep_to_watch": "Genuinely substantive unwatched video worth prioritizing for viewing",
    "clear_down": (
        "Already watched, ephemeral news/reactions, low quality, or disposable entertainment to clear from queue"
    ),
}


PROTECTED_CREATORS = {
    "good work",
    "morning brew",
    "max fosh",
    "julie nolke",
    "marc rebillet",
    "girlfriend reviews",
    "cinemastix",
    "finlay christie",
    "friendlyjordies",
    "auto shenanigans",
    "jago hazzard",
    "techtechpotato",
    "tom scott",
    "tom scott plus",
    "nerdstalgic",
    "ben palmer",
    "joe lycett",
    "steven he",
    "mark rober",
    "colinfurze",
    "corridor crew",
    "alt shift x",
    "sarah z",
    "big joel",
    "wirtual",
    "wirtualtv",
    "the slow mo guys",
    "implicitly pretentious",
    "drew gooden",
    "danny gonzalez",
    "eddy burback",
    "nathan fielder",
    "john oliver",
    "tux hat linux",
    "daniel greene",
    "stephanie sterling",
    "philip defranco",
}


@functools.cache
def _db_protected_channels() -> frozenset[str]:
    """Lazy-loaded, process-wide cache of auto-protected channels from DuckDB."""
    try:
        from shared_utilities.obsidian.commands.youtube.duckdb import get_protected_channels_from_db

        return frozenset(get_protected_channels_from_db())
    except (duckdb.Error, OSError):
        return frozenset()


def get_all_protected_channel_keywords() -> set[str]:
    """Combine static curated creators with dynamically evaluated subscriptions from DuckDB."""
    return PROTECTED_CREATORS | _db_protected_channels()


@dataclass(frozen=True, slots=True)
class TriageDecision:
    """What to do with a video, and the reason code that explains it."""

    action: str
    reason: str


def determine_action_with_reason(
    is_watched: bool,
    quality: float,
    time_sensitivity: str,
    raw_action: str,
    domain: str = "",
    title: str = "",
    channel: str = "",
) -> TriageDecision:
    """Calibrate triage action and explicit explanatory reason from Jev primitives.

    Guarantees:
    - Dead or private videos are always marked for clear_down.
    - Protected creators, comedy, satire, and engaged subscriptions are never purged.
    - High-signal evergreen talks are indexed to the Vault (even if watched).
    - Watched videos that are not evergreen Vault material are cleared down with an explicit reason.
    - Ephemeral items or low quality scores are cleared down with an explicit reason.
    - All other unwatched videos are kept to watch.
    """
    # 1. Dead or private videos are always cleared
    if title in ("[Deleted video]", "[Private video]"):
        return TriageDecision("clear_down", "video_deleted_or_private")

    title_lower = title.lower()
    channel_lower = channel.lower()

    # 2. Protected creators / comedy / satire / engaged subscriptions have lasting value and must never be purged
    protected_all = get_all_protected_channel_keywords()
    for pc in protected_all:
        if pc in channel_lower or pc in title_lower:
            return TriageDecision("keep_to_watch", "protected_creator_subscription")

    # 3. Non-vault domains (entertainment, sports) never get indexed to the vault
    non_vault_domains = {"entertainment", "sports"}
    if domain in non_vault_domains:
        if is_watched:
            return TriageDecision("clear_down", "watched_casual_content")
        return TriageDecision("keep_to_watch", "unwatched_casual_watchlist")

    # 4. High-signal evergreen content belongs in the Vault even if already watched!
    if quality >= 1.80 and time_sensitivity in ("evergreen", "slow_moving"):
        return TriageDecision("index_to_vault", "evergreen_technical_lecture")
    if raw_action == "index_to_vault" and quality >= 1.50 and time_sensitivity in ("evergreen", "slow_moving"):
        return TriageDecision("index_to_vault", "evergreen_reference_talk")

    # 5. If watched and not evergreen vault material, clear it
    if is_watched:
        if time_sensitivity == "versioned":
            return TriageDecision("clear_down", "watched_versioned_material")
        if time_sensitivity == "current_events":
            return TriageDecision("clear_down", "watched_current_events")
        return TriageDecision("clear_down", "watched_non_evergreen_content")

    # 6. Ephemeral content or low quality (< 0.35) is cleared down (unless protected above)
    if time_sensitivity == "ephemeral":
        return TriageDecision("clear_down", "ephemeral_content")
    if quality < 0.35:
        return TriageDecision("clear_down", "low_quality_score")

    return TriageDecision("keep_to_watch", "unwatched_watchlist_candidate")


def determine_action(
    is_watched: bool,
    quality: float,
    time_sensitivity: str,
    raw_action: str,
    domain: str = "",
    title: str = "",
    channel: str = "",
) -> str:
    """Calibrate triage action deterministically from Jev primitives."""
    return determine_action_with_reason(
        is_watched=is_watched,
        quality=quality,
        time_sensitivity=time_sensitivity,
        raw_action=raw_action,
        domain=domain,
        title=title,
        channel=channel,
    ).action
