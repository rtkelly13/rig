import contextlib
import json
import os
import pathlib
import subprocess
import sys
from typing import Any

import typer
from rich.console import Console
from rich.markup import escape
from rich.panel import Panel
from rich.table import Table

from shared_utilities.repo_governance.agents_md_audit import (
    GATING_CHECKS,
    REPORT_ONLY_CHECKS,
    WAIVER_FILENAME,
    AuditResult,
    Waiver,
    audit_repo,
    load_waivers,
)
from shared_utilities.repo_governance.check_names import (
    PREFERRED_CHECK_NAMES,
)
from shared_utilities.repo_governance.github_rulesets import (
    HARDCODED_REQUIRED_CHECKS,
    REPO_REQUIRED_CHECKS_MAP,
    align_branch_protection,
    align_github_repo_settings,
    align_github_ruleset,
    build_ruleset_payload,
    get_required_checks_for_repo,
    inspect_branch_protection,
    inspect_check_names,
    inspect_github_ruleset,
    inspect_repo_settings,
)
from shared_utilities.repo_governance.gitignore_manager import (
    align_gitignore,
    inspect_gitignore,
)
from shared_utilities.repo_governance.issue_triage import (
    IssueItem,
    build_triage_dashboard,
    fetch_repo_issues,
)
from shared_utilities.repo_governance.label_taxonomy import (
    inspect_repo_labels,
    sync_repo_labels,
)
from shared_utilities.repo_governance.license_manager import (
    LicenseAuditResult,
    align_license,
    audit_spdx_headers,
    inspect_license,
)
from shared_utilities.repo_governance.oss_templates import (
    inspect_oss_templates,
    sync_oss_templates,
)
from shared_utilities.repo_governance.pages_manager import (
    align_pages,
    inspect_pages,
)
from shared_utilities.repo_governance.policy_config import (
    load_policy_config,
)
from shared_utilities.repo_governance.pr_triage import (
    PRItem,
    build_pr_triage_dashboard,
    fetch_repo_prs,
    merge_ready_pr,
    update_behind_pr,
)
from shared_utilities.repo_governance.release_environments import (
    fetch_current_environments,
    sync_repo_environments,
)
from shared_utilities.repo_governance.repo_discovery import (
    discover_org_repos,
    get_gh_repo_name,
    inspect_repo_exists,
    inspect_repo_owner,
    is_managed_repo,
    personal_repos_dir,
    resolve_target_directories,
)
from shared_utilities.repo_governance.repo_hygiene import (
    ACTION_SHA_MAP,
    AGENTS_CONVENTIONS_HEADING,
    EXPECTED_AGENTS_CONVENTIONS,
    HEX_SHA_PATTERN,
    PRE_PUSH_HOOK_CONTENT,
    USES_PATTERN,
    align_agents_md,
    align_git_hooks,
    align_npmrc,
    align_pinned_shas,
    align_todo_md,
    inspect_agents_md,
    inspect_ci_workflow,
    inspect_git_hooks,
    inspect_npmrc,
    inspect_pinned_shas,
    inspect_todo_md,
    load_action_sha_map,
)
from shared_utilities.repo_governance.vercel_gating import audit_projects

__all__ = [
    "ACTION_SHA_MAP",
    "AGENTS_CONVENTIONS_HEADING",
    "EXPECTED_AGENTS_CONVENTIONS",
    "HARDCODED_REQUIRED_CHECKS",
    "HEX_SHA_PATTERN",
    "PRE_PUSH_HOOK_CONTENT",
    "REPO_REQUIRED_CHECKS_MAP",
    "USES_PATTERN",
    "align_agents_md",
    "align_branch_protection",
    "align_git_hooks",
    "align_github_repo_settings",
    "align_github_ruleset",
    "align_npmrc",
    "align_pinned_shas",
    "align_todo_md",
    "app",
    "build_ruleset_payload",
    "discover_org_repos",
    "get_gh_repo_name",
    "get_required_checks_for_repo",
    "inspect_agents_md",
    "inspect_branch_protection",
    "inspect_check_names",
    "inspect_ci_workflow",
    "inspect_git_hooks",
    "inspect_github_ruleset",
    "inspect_npmrc",
    "inspect_pinned_shas",
    "inspect_repo_exists",
    "inspect_repo_owner",
    "inspect_repo_settings",
    "inspect_todo_md",
    "is_managed_repo",
    "load_action_sha_map",
    "personal_repos_dir",
    "resolve_target_directories",
]

console = Console()
_SEVERITY_STYLES = {"error": "bold red", "warn": "yellow", "info": "dim"}

app = typer.Typer(help="CLI tool to audit, inspect status, and enforce repository conventions across GitHub repos.")


@app.command()
def status(
    path: str | None = typer.Argument(None, help="Target repository directory path (defaults to CWD)"),
    all: bool = typer.Option(
        False, "--all", "-a", help="Scan all personal repositories under /Users/ryankelly/code/personal/"
    ),
    org: str | None = typer.Option(None, "--org", "-o", help="Target GitHub organization (e.g. rtkelly-labs)"),
    allow_force_push: bool = typer.Option(
        True, "--allow-force-push/--disallow-force-push", help="Expect allow_force_pushes: true in branch protection"
    ),
):
    """Inspects convention status across target repositories without mutating settings."""
    console.print(Panel.fit("[bold cyan]Repository Conventions: STATUS / PLAN[/bold cyan]", border_style="cyan"))
    targets = resolve_target_directories(path, all, org=org)
    cfg = load_policy_config()

    table = Table(title="Convention Status Overview")
    table.add_column("Repository", style="bold white")
    table.add_column("GitHub Name", style="dim")
    table.add_column("Owner", style="bold")
    table.add_column("Repo Settings", style="bold")
    table.add_column("Branch Protection", style="bold")
    table.add_column("NPMRC Status", style="bold")
    table.add_column("AGENTS.md", style="bold")
    table.add_column("Pinned SHAs", style="bold")
    table.add_column("Overall Alignment", style="bold", no_wrap=True)

    for target in targets:
        exist_res = inspect_repo_exists(target)
        if not exist_res["exists"]:
            table.add_row(
                target.name,
                exist_res.get("repo_name") or "N/A",
                "-",
                "-",
                "-",
                "-",
                "-",
                "-",
                f"[dim]{exist_res['status']}[/dim]",
            )
            continue

        repo_name = exist_res["repo_name"]
        owner_res = inspect_repo_owner(target, repo_name=repo_name, config=cfg)
        repo_res = inspect_repo_settings(repo_name)
        prot_res = inspect_branch_protection(repo_name, allow_force_pushes=allow_force_push)
        npmrc_res = inspect_npmrc(target)
        agents_res = inspect_agents_md(target)
        gitignore_res = inspect_gitignore(target)
        todo_res = inspect_todo_md(target)
        pinned_res = inspect_pinned_shas(target)

        owner_str = (
            f"[green]✓ {owner_res['actual_owner']}[/green]"
            if owner_res.get("is_aligned")
            else f"[red]✗ {owner_res.get('actual_owner') or 'N/A'}[/red]"
        )

        settings_str = "[green]SQUASH+DELETE+AUTOMERGE[/green]" if repo_res.get("is_aligned") else "[red]DRIFTED[/red]"

        if "N/A (Private Repo" in prot_res.get("status", ""):
            prot_str = "[yellow]N/A (Private Repo)[/yellow]"
        elif prot_res.get("is_aligned"):
            prot_str = "[green]PROTECTED (+FORCE_PUSH)[/green]" if allow_force_push else "[green]PROTECTED[/green]"
        else:
            prot_str = "[red]DRIFTED[/red]"

        npmrc_str = (
            f"[green]{npmrc_res['status']}[/green]"
            if npmrc_res.get("is_aligned")
            else f"[red]{npmrc_res['status']}[/red]"
        )
        agents_str = (
            f"[green]{agents_res['status']}[/green]"
            if agents_res.get("is_aligned")
            else f"[red]{agents_res['status']}[/red]"
        )
        pinned_str = (
            f"[green]{pinned_res['status']}[/green]"
            if pinned_res.get("is_aligned")
            else f"[red]{pinned_res['status']}[/red]"
        )

        is_fully_aligned = (
            owner_res.get("is_aligned")
            and repo_res.get("is_aligned")
            and prot_res.get("is_aligned")
            and npmrc_res.get("is_aligned")
            and agents_res.get("is_aligned")
            and gitignore_res.get("is_aligned")
            and todo_res.get("is_aligned")
            and pinned_res.get("is_aligned")
        )
        overall_str = (
            "[bold green]✓ ALIGNED[/bold green]" if is_fully_aligned else "[bold yellow]⚠ DRIFTED[/bold yellow]"
        )

        table.add_row(
            target.name,
            repo_name,
            owner_str,
            settings_str,
            prot_str,
            npmrc_str,
            agents_str,
            pinned_str,
            overall_str,
        )

    console.print(table)


@app.command()
def audit(
    path: str | None = typer.Argument(None, help="Target repository directory path (defaults to CWD)"),
    all: bool = typer.Option(
        False, "--all", "-a", help="Audit all personal repositories under /Users/ryankelly/code/personal/"
    ),
    org: str | None = typer.Option(None, "--org", "-o", help="Target GitHub organization (e.g. rtkelly-labs)"),
    allow_force_push: bool = typer.Option(
        True, "--allow-force-push/--disallow-force-push", help="Expect allow_force_pushes: true in branch protection"
    ),
):
    """Audits repository conventions for CI compliance. Exits with 0 if compliant, 1 if drift detected."""
    console.print(Panel.fit("[bold yellow]Repository Conventions: AUDIT CHECK[/bold yellow]", border_style="yellow"))
    targets = resolve_target_directories(path, all, org=org)
    cfg = load_policy_config()

    drift_count = 0
    total_scanned = 0

    for target in targets:
        total_scanned += 1
        exist_res = inspect_repo_exists(target)
        if not exist_res["exists"]:
            console.print(f"[bold red]✗ {target.name}: Repo check failed ({exist_res['status']})[/bold red]")
            drift_count += 1
            continue

        repo_name = exist_res["repo_name"]
        owner_res = inspect_repo_owner(target, repo_name=repo_name, config=cfg)
        repo_res = inspect_repo_settings(repo_name)
        prot_res = inspect_branch_protection(repo_name, allow_force_pushes=allow_force_push)
        npmrc_res = inspect_npmrc(target)
        agents_res = inspect_agents_md(target)
        gitignore_res = inspect_gitignore(target)
        todo_res = inspect_todo_md(target)

        pinned_res = inspect_pinned_shas(target)
        names_res = inspect_check_names(target, repo_name)

        is_fully_aligned = (
            owner_res.get("is_aligned")
            and repo_res.get("is_aligned")
            and prot_res.get("is_aligned")
            and npmrc_res.get("is_aligned")
            and agents_res.get("is_aligned")
            and gitignore_res.get("is_aligned")
            and todo_res.get("is_aligned")
            and pinned_res.get("is_aligned")
            and names_res.get("is_aligned")
        )

        if is_fully_aligned:
            console.print(f"[bold green]✓ {target.name} ({repo_name}): FULLY COMPLIANT[/bold green]")
        else:
            drift_count += 1
            console.print(f"[bold yellow]⚠ {target.name} ({repo_name}): DRIFT DETECTED[/bold yellow]")
            if not owner_res.get("is_aligned"):
                console.print(f"   - Repository owner/org governance failure: {owner_res.get('message')}")
            if not repo_res.get("is_aligned"):
                console.print("   - Repo settings (squash merge / delete branch) not enforced")
            if not prot_res.get("is_aligned"):
                console.print(f"   - Branch protection on 'main' not enforced (allow_force_pushes={allow_force_push})")
            if not npmrc_res.get("is_aligned"):
                console.print(f"   - .npmrc status: {npmrc_res['status']}")
            if not agents_res.get("is_aligned"):
                console.print(f"   - AGENTS.md status: {agents_res['status']}")
            if not gitignore_res.get("is_aligned"):
                console.print(f"   - .gitignore status: {gitignore_res['status']}")
            if not todo_res.get("is_aligned"):
                console.print(f"   - TODO.md status: {todo_res['status']}")
            if not pinned_res.get("is_aligned"):
                console.print(f"   - Workflow Pinned SHAs status: {pinned_res['status']}")
            if not names_res.get("is_aligned"):
                console.print(f"   - Required check(s) no pull_request job declares: {names_res['missing']}")
                console.print(
                    f"     [dim]declared: {sorted(names_res['declared'])} — "
                    "run 'repo-governance check-names' for detail[/dim]"
                )

        # Shape is advisory, so it is reported outside the drift block: a repo can be fully
        # compliant and still carry a check name that will break the next time CI is touched.
        if names_res.get("warnings"):
            for name, warns in names_res["warnings"].items():
                console.print(f"   [dim]· check name {name!r}: {'; '.join(warns)}[/dim]")

    console.print("\n" + "=" * 50)
    if drift_count == 0:
        console.print(
            f"[bold green]SUCCESS: All {total_scanned} repositories are fully compliant with conventions![/bold green]"
        )
        sys.exit(0)
    else:
        console.print(
            f"[bold red]AUDIT FAILED: {drift_count}/{total_scanned} repositories have configuration drift.[/bold red]"
        )
        console.print("[dim]Run align-repo-conventions enforce to apply fixes.[/dim]")
        sys.exit(1)


@app.command()
def enforce(
    path: str | None = typer.Argument(None, help="Target repository directory path (defaults to CWD)"),
    all: bool = typer.Option(
        False,
        "--all",
        "-a",
        help="Enforce conventions across all personal repositories under /Users/ryankelly/code/personal/",
    ),
    org: str | None = typer.Option(None, "--org", "-o", help="Target GitHub organization (e.g. rtkelly-labs)"),
    dry_run: bool = typer.Option(False, "--dry-run", help="Preview mutations without applying changes"),
    allow_force_push: bool = typer.Option(
        True, "--allow-force-push/--disallow-force-push", help="Configure allow_force_pushes: true in branch protection"
    ),
):
    """Enforces conventions on target repositories (mutates repo settings, .npmrc, AGENTS.md, TODO.md)."""
    console.print(Panel.fit("[bold green]Repository Conventions: ENFORCE[/bold green]", border_style="green"))
    targets = resolve_target_directories(path, all, org=org)
    cfg = load_policy_config()

    table = Table(title="Enforcement Execution")
    table.add_column("Repository Path", style="bold white")
    table.add_column("GitHub Repo", style="dim")
    table.add_column("Repo Settings", style="bold")
    table.add_column("Branch Protection", style="bold")
    table.add_column("GitHub Ruleset", style="bold")
    table.add_column("NPMRC Config", style="bold")
    table.add_column("AGENTS.md Config", style="bold")
    table.add_column(".gitignore /temp/", style="bold")
    table.add_column("TODO.md File", style="bold")
    table.add_column("Pre-Push Hook", style="bold")
    table.add_column("Pinned SHAs", style="bold")

    private_manual_links: dict[str, str] = {}

    for target in targets:
        exist_res = inspect_repo_exists(target)
        if not exist_res["exists"]:
            table.add_row(
                target.name,
                exist_res.get("repo_name") or "N/A",
                "skipped",
                "skipped",
                "skipped",
                "skipped",
                "skipped",
                "skipped",
                "skipped",
                "skipped",
                "skipped",
            )
            continue

        repo_name = exist_res["repo_name"]
        owner_res = inspect_repo_owner(target, repo_name=repo_name, config=cfg)
        if not owner_res.get("is_aligned"):
            console.print(
                f"[bold red]✗ {repo_name}: refusing to enforce conventions — "
                f"owner governance failure: {owner_res['message']}[/bold red]"
            )
            table.add_row(
                target.name,
                repo_name,
                "blocked_owner_governance",
                "skipped",
                "skipped",
                "skipped",
                "skipped",
                "skipped",
                "skipped",
                "skipped",
                "skipped",
            )
            continue

        repo_res = align_github_repo_settings(repo_name, dry_run=dry_run)
        prot_res = align_branch_protection(repo_name, allow_force_pushes=allow_force_push, dry_run=dry_run)

        # Refuse to push a required check no `pull_request` job declares — the one mutation here
        # with no local undo, since recovery means editing the ruleset in the GitHub UI. Everything
        # else on this row still runs. See docs/repo-governance.md.
        names_res = inspect_check_names(target, repo_name)
        if names_res["status"] == "no_pr_workflows" and names_res["required"]:
            console.print(
                f"[bold red]✗ {repo_name}: refusing to set required checks {names_res['required']} — "
                "no pull_request workflow exists to report them[/bold red]"
            )
            ruleset_res = {"status": "blocked_no_pr_workflows"}
        elif names_res["missing"]:
            console.print(
                f"[bold red]✗ {repo_name}: refusing to set required checks {names_res['missing']} — "
                "no pull_request job declares them[/bold red]"
            )
            console.print(
                f"   [dim]declared: {sorted(names_res['declared'])} — "
                "run 'repo-governance check-names' and fix the map or the job name[/dim]"
            )
            ruleset_res = {"status": "blocked_stale_check_names"}
        else:
            ruleset_res = align_github_ruleset(repo_name, dry_run=dry_run)
        npmrc_res = align_npmrc(target, dry_run=dry_run)
        agents_res = align_agents_md(target, dry_run=dry_run)
        gitignore_res = align_gitignore(target, dry_run=dry_run)
        todo_res = align_todo_md(target, dry_run=dry_run)
        hook_res = align_git_hooks(target, dry_run=dry_run)
        pinned_res = align_pinned_shas(target, dry_run=dry_run)

        if "url" in prot_res:
            private_manual_links[repo_name] = prot_res["url"]

        table.add_row(
            target.name,
            repo_name,
            repo_res.get("status", "error"),
            prot_res.get("status", "error"),
            ruleset_res.get("status", "error"),
            npmrc_res.get("status", "error"),
            agents_res.get("status", "error"),
            gitignore_res.get("status", "error"),
            todo_res.get("status", "error"),
            hook_res.get("status", "error"),
            pinned_res.get("status", "error"),
        )

    console.print(table)
    console.print("\n[bold green]✓ Conventions Enforcement Complete![/bold green]")

    if private_manual_links:
        console.print("\n[bold yellow]📌 Private Repository Branch Protection Web UI Setup Links[/bold yellow]")
        console.print(
            "[dim]GitHub REST API restricts branch protection API mutations on private repos for Free accounts.[/dim]"
        )
        console.print("[dim]Configure branch protection manually in Web UI (or upgrade to GitHub Pro/Team):[/dim]\n")
        for r_name, url in private_manual_links.items():
            console.print(f"  • [bold white]{r_name}[/bold white]: {url}")


@app.command()
def prune_branches(
    path: str = typer.Argument(None, help="Target repository directory path (defaults to CWD)"),
    all_repos: bool = typer.Option(False, "--all", "-a", help="Prune across all personal repositories"),
    org: str | None = typer.Option(None, "--org", "-o", help="Target GitHub organization (e.g. rtkelly-labs)"),
    apply: bool = typer.Option(False, "--apply", help="Actually delete. Without this, reports only."),
    show_no_pr: bool = typer.Option(True, "--show-no-pr/--hide-no-pr", help="List branches that never had a PR"),
) -> None:
    """Deletes remote branches whose PR was merged. Dry run unless --apply.

    `delete_branch_on_merge` only covers branches merged while it is switched
    on; this clears the tail left behind. Branches with no PR at all are
    reported but never deleted — that is where unmerged work lives.
    """
    from shared_utilities.repo_governance.branch_cleanup import delete_remote_branch, plan_cleanup

    targets = resolve_target_directories(path, all_repos, org=org)
    if not targets:
        console.print("[yellow]No target repositories found.[/yellow]")
        raise typer.Exit(code=0)

    console.print(
        Panel(
            f"Branch Cleanup: {'APPLY' if apply else 'DRY RUN'}",
            style="red" if apply else "cyan",
        )
    )

    total_deletable = 0
    total_deleted = 0
    seen_slugs: dict[str, str] = {}

    for repo_path in targets:
        if not (repo_path / ".git").exists():
            continue
        plan = plan_cleanup(repo_path)

        if plan.skipped:
            console.print(f"[dim]- {plan.repo}: skipped ({plan.skipped})[/dim]")
            continue

        # Two checkouts of one remote produce identical plans; acting on both
        # double-counts and makes the second pass operate on stale refs.
        if plan.slug and plan.slug in seen_slugs:
            console.print(f"[dim]- {plan.repo}: same remote as {seen_slugs[plan.slug]} ({plan.slug})[/dim]")
            continue
        if plan.slug:
            seen_slugs[plan.slug] = plan.repo

        deletable = plan.deletable
        no_pr = plan.of("no-pr")
        total_deletable += len(deletable)

        if not deletable and not (show_no_pr and no_pr):
            console.print(f"[green]✓[/green] {plan.repo}: nothing to prune")
            continue

        console.print(f"\n[bold white]{plan.repo}[/bold white]")

        for verdict in deletable:
            if apply:
                result = delete_remote_branch(repo_path, verdict.branch)
                if result["status"] == "deleted":
                    total_deleted += 1
                    console.print(f"  [red]✗ deleted[/red] {verdict.branch} [dim](PR #{verdict.pr})[/dim]")
                else:
                    console.print(f"  [yellow]! failed[/yellow] {verdict.branch}: {result.get('error', '')}")
            else:
                console.print(f"  [yellow]would delete[/yellow] {verdict.branch} [dim](PR #{verdict.pr} merged)[/dim]")

        if show_no_pr and no_pr:
            console.print(f"  [dim]{len(no_pr)} branch(es) with no PR — review manually, never auto-deleted:[/dim]")
            for verdict in no_pr:
                console.print(f"    [dim]· {verdict.branch}[/dim]")

    console.print()
    if apply:
        console.print(f"[bold]Deleted {total_deleted}/{total_deletable} merged branch(es).[/bold]")
    elif total_deletable:
        console.print(f"[bold]{total_deletable} merged branch(es) would be deleted. Re-run with --apply.[/bold]")
    else:
        console.print("[bold green]No merged branches left behind.[/bold green]")


@app.command()
def check_names(
    path: str | None = typer.Argument(None, help="Target repository directory path (defaults to CWD)"),
    all: bool = typer.Option(
        False, "--all", "-a", help="Check all personal repositories under /Users/ryankelly/code/personal/"
    ),
    org: str | None = typer.Option(None, "--org", "-o", help="Target GitHub organization (e.g. rtkelly-labs)"),
    strict: bool = typer.Option(
        False, "--strict", help="Fail on badly-shaped names too, not just on names no job declares"
    ),
    lexicon: bool = typer.Option(False, "--lexicon", help="Print the preferred check-name lexicon and exit"),
) -> None:
    """Verifies required check names exist in the workflows, and warns on names that will drift.

    Two findings. Drift — a required check that no `pull_request` job declares — always fails,
    because enforcing it blocks every PR in that repo on a check which cannot report. Shape — a
    name that breaks the lexicon — warns, and fails only under `--strict`, so aligned repos can be
    held to the rule without the unaligned ones failing CI on day one.
    """
    if lexicon:
        table = Table(title="Preferred check names (lowercase snake_case, max 2 words)")
        table.add_column("Name", style="bold cyan")
        table.add_column("Use for", style="white")
        for name, meaning in PREFERRED_CHECK_NAMES.items():
            table.add_row(name, meaning)
        console.print(table)
        return

    console.print(Panel.fit("[bold cyan]Required Check Names: DRIFT & SHAPE[/bold cyan]", border_style="cyan"))
    targets = resolve_target_directories(path, all, org=org)

    drifted: list[str] = []
    warned: list[str] = []

    for target in targets:
        repo_name = get_gh_repo_name(target)
        if not repo_name:
            console.print(f"[yellow]? {target.name}: no GitHub remote, skipped[/yellow]")
            continue

        res = inspect_check_names(target, repo_name)

        if res["status"] == "no_pr_workflows":
            console.print(f"[dim]· {target.name} ({repo_name}): no pull_request workflows, skipped[/dim]")
            continue

        if res["missing"]:
            drifted.append(repo_name)
            console.print(f"[bold red]✗ {target.name} ({repo_name})[/bold red]")
            if not res["registered"]:
                console.print(
                    "   [red]not in REPO_REQUIRED_CHECKS_MAP — the names below are an inherited "
                    "default, not this repo's[/red]"
                )
            for name in res["missing"]:
                console.print(f"   [red]required check {name!r} is declared by no pull_request job[/red]")
            console.print(f"   [dim]declared: {sorted(res['declared'])}[/dim]")
            console.print(f"   [dim]suggested map entry: {repo_name!r}: {sorted(res['declared'])}[/dim]")
        elif res["warnings"]:
            console.print(f"[bold yellow]⚠ {target.name} ({repo_name})[/bold yellow]")
        else:
            console.print(f"[bold green]✓ {target.name} ({repo_name}): {res['required']}[/bold green]")

        for name, warns in res["warnings"].items():
            warned.append(repo_name)
            declared_at = res["declared"].get(name)
            where = f" [{declared_at}]" if declared_at else ""
            console.print(f"   [yellow]{name!r}{where}[/yellow]")
            for warn in warns:
                console.print(f"      [dim]- {warn}[/dim]")

    console.print("\n" + "=" * 50)
    if drifted:
        console.print(f"[bold red]FAILED: {len(set(drifted))} repo(s) require a check no job declares.[/bold red]")
        console.print("[dim]Rename the job and update REPO_REQUIRED_CHECKS_MAP in the same change.[/dim]")
        sys.exit(1)
    if warned and strict:
        console.print(f"[bold red]FAILED (--strict): {len(set(warned))} repo(s) have badly-shaped names.[/bold red]")
        console.print("[dim]See 'repo-governance check-names --lexicon' for the preferred names.[/dim]")
        sys.exit(1)
    if warned:
        console.print(
            f"[bold yellow]OK with warnings: {len(set(warned))} repo(s) have names that will drift.[/bold yellow]"
        )
        console.print("[dim]See 'repo-governance check-names --lexicon' for the preferred names.[/dim]")
        sys.exit(0)
    console.print("[bold green]SUCCESS: every required check is declared and well-named.[/bold green]")
    sys.exit(0)


@app.command(name="sync-labels")
def sync_labels_command(
    path: str | None = typer.Argument(None, help="Target repo directory (defaults to current directory)"),
    org: str | None = typer.Option(None, "--org", "-o", help="Target GitHub organization (e.g. rtkelly-labs)"),
    audit: bool = typer.Option(False, "--audit", help="Audit labels without mutating"),
    apply: bool = typer.Option(False, "--apply", help="Create and update labels on GitHub"),
    dry_run: bool = typer.Option(False, "--dry-run", help="Preview label changes without applying"),
    all: bool = typer.Option(
        False, "--all", "-a", help="Run across all personal repositories under /Users/ryankelly/code/personal/"
    ),
) -> None:
    """Audits and synchronizes the standard GitHub label taxonomy."""
    if not apply:
        audit = True

    targets = resolve_target_directories(path, all, org=org)
    repos_to_sync: list[tuple[str, str]] = []
    for target in targets:
        repo_name = get_gh_repo_name(target)
        if repo_name:
            repos_to_sync.append((target.name, repo_name))

    if org and not repos_to_sync:
        for r in discover_org_repos(org):
            repos_to_sync.append((r.split("/")[-1], r))

    console.print(Panel.fit("[bold cyan]GitHub Label Taxonomy Governance[/bold cyan]", border_style="cyan"))

    failures = 0
    for display_name, repo_name in repos_to_sync:
        if apply:
            changed, messages = sync_repo_labels(repo_name, dry_run=dry_run)
            if changed:
                console.print(f"[green]✓ {display_name} ({repo_name}):[/green]")
                for m in messages:
                    console.print(f"   [dim]• {m}[/dim]")
            else:
                console.print(f"[dim]· {display_name} ({repo_name}): all labels up to date[/dim]")
        else:
            res = inspect_repo_labels(repo_name)
            if res.is_fully_aligned:
                console.print(f"[green]✓ {display_name} ({repo_name}): all {res.total_standard} labels aligned[/green]")
            else:
                failures += 1
                msg = f"! {display_name} ({repo_name}): {len(res.missing)} missing, {len(res.mismatched)} mismatched"
                console.print(f"[yellow]{msg}[/yellow]")
                for diff in res.differences:
                    console.print(f"   [dim]- {diff.label_name} ({diff.action}: {diff.details})[/dim]")

    if audit and failures > 0:
        console.print(f"\n[bold yellow]Audit complete: {failures} repo(s) drifted from label taxonomy.[/bold yellow]")
        console.print("[dim]Run with --apply to synchronize labels.[/dim]")
    elif audit:
        console.print("\n[bold green]SUCCESS: all inspected repos match standard label taxonomy.[/bold green]")


@app.command(name="license")
def license_command(
    path: str | None = typer.Argument(None, help="Target repo directory (defaults to current directory)"),
    audit: bool = typer.Option(False, "--audit", help="Audit license without mutating"),
    enforce: bool = typer.Option(False, "--enforce", help="Write/update canonical LICENSE file"),
    spdx: bool = typer.Option(False, "--spdx", help="Scan source files for SPDX headers"),
    license_type: str | None = typer.Option(
        None, "--type", "-t", help="Expected license type (MIT, Apache-2.0, BSD-3-Clause, Unlicense)"
    ),
    holder: str | None = typer.Option(None, "--holder", help="Expected copyright holder"),
    org: str | None = typer.Option(None, "--org", "-o", help="Target GitHub organization (e.g. rtkelly-labs)"),
    all: bool = typer.Option(
        False, "--all", "-a", help="Run across all personal repositories under /Users/ryankelly/code/personal/"
    ),
) -> None:
    """Audits and enforces canonical open source licenses and SPDX headers."""
    if not enforce:
        audit = True

    targets = resolve_target_directories(path, all, org=org)
    cfg = load_policy_config()
    display_type = license_type or "policy config"
    console.print(Panel.fit(f"[bold cyan]License Governance ({display_type})[/bold cyan]", border_style="cyan"))

    failures = 0
    res: LicenseAuditResult | None = None
    for target in targets:
        repo_name = get_gh_repo_name(target) or target.name
        if enforce:
            changed, msg = align_license(target, license_type=license_type, copyright_holder=holder)
            if changed:
                console.print(f"[green]✓ {target.name} ({repo_name}): {msg}[/green]")
            else:
                console.print(f"[dim]· {target.name} ({repo_name}): {msg}[/dim]")
        else:
            res = inspect_license(target, expected_type=license_type, copyright_holder=holder)
            if res.is_aligned:
                console.print(f"[green]✓ {target.name} ({repo_name}): {res.detected_type} (valid)[/green]")
            else:
                failures += 1
                console.print(f"[red]✗ {target.name} ({repo_name}): not aligned[/red]")
                for d in res.details:
                    console.print(f"   [dim]- {d}[/dim]")

        if spdx:
            target_spdx: str = license_type or (res.expected_type if res is not None else cfg.license_type(repo_name))
            spdx_res = audit_spdx_headers(target, expected_spdx_id=target_spdx)
            if spdx_res.missing_spdx:
                count = len(spdx_res.missing_spdx)
                total = spdx_res.total_files
                console.print(f"   [yellow]SPDX: {count}/{total} source files missing headers[/yellow]")
            else:
                console.print(f"   [green]SPDX: all {spdx_res.total_files} files compliant[/green]")

    if audit and failures > 0:
        console.print(f"\n[bold red]FAILED: {failures} repo(s) failed license compliance.[/bold red]")
        sys.exit(1)
    elif audit:
        console.print("\n[bold green]SUCCESS: all inspected repos have valid licenses.[/bold green]")


@app.command(name="sync-templates")
def sync_templates_command(
    path: str | None = typer.Argument(None, help="Target repo directory (defaults to current directory)"),
    audit: bool = typer.Option(False, "--audit", help="Audit templates without mutating"),
    apply: bool = typer.Option(False, "--apply", help="Write/update community and issue templates"),
    dry_run: bool = typer.Option(False, "--dry-run", help="Preview template writes without saving"),
    email: str | None = typer.Option(None, "--email", help="Contact email for Code of Conduct"),
    org: str | None = typer.Option(None, "--org", "-o", help="Target GitHub organization (e.g. rtkelly-labs)"),
    all: bool = typer.Option(
        False, "--all", "-a", help="Run across all personal repositories under /Users/ryankelly/code/personal/"
    ),
) -> None:
    """Audits and synchronizes GitHub Issue Forms, PR templates, and community health files."""
    if not apply:
        audit = True

    targets = resolve_target_directories(path, all, org=org)
    console.print(Panel.fit("[bold cyan]Community & Issue Templates[/bold cyan]", border_style="cyan"))

    cfg = load_policy_config()
    failures = 0
    for target in targets:
        repo_name = get_gh_repo_name(target) or target.name
        contact = email or cfg.contact_email(target.name)
        ctx = {
            "repo_name": target.name,
            "repo_full_name": repo_name,
            "contact_email": contact,
        }

        if apply:
            changed, messages = sync_oss_templates(target, context=ctx, dry_run=dry_run)
            if changed:
                console.print(f"[green]✓ {target.name} ({repo_name}):[/green]")
                for m in messages:
                    console.print(f"   [dim]• {m}[/dim]")
            else:
                console.print(f"[dim]· {target.name} ({repo_name}): all templates up to date[/dim]")
        else:
            res = inspect_oss_templates(target)
            if res.is_fully_aligned:
                console.print(
                    f"[green]✓ {target.name} ({repo_name}): all {res.total_templates} templates present[/green]"
                )
            else:
                failures += 1
                missing_count = len(res.missing)
                msg = f"! {target.name} ({repo_name}): missing {missing_count}/{res.total_templates} templates"
                console.print(f"[yellow]{msg}[/yellow]")
                for m in res.missing:
                    console.print(f"   [dim]- {m}[/dim]")

    if audit and failures > 0:
        console.print(f"\n[bold yellow]Audit complete: {failures} repo(s) missing community templates.[/bold yellow]")
        console.print("[dim]Run with --apply to write missing templates.[/dim]")
    elif audit:
        console.print("\n[bold green]SUCCESS: all inspected repos have complete community templates.[/bold green]")


@app.command(name="environments")
def environments_command(
    path: str | None = typer.Argument(None, help="Target repo directory (defaults to current directory)"),
    org: str | None = typer.Option(None, "--org", "-o", help="Target GitHub organization (e.g. rtkelly-labs)"),
    audit: bool = typer.Option(False, "--audit", help="Audit environments without mutating"),
    apply: bool = typer.Option(False, "--apply", help="Create/update declared environments on GitHub"),
    dry_run: bool = typer.Option(False, "--dry-run", help="Preview environment changes without applying"),
    all: bool = typer.Option(
        False, "--all", "-a", help="Run across all personal repositories under /Users/ryankelly/code/personal/"
    ),
) -> None:
    """Audits and synchronizes GitHub deployment environments declared in the profile.

    Environments are the approval gate release workflows point at. A repo whose
    profile declares none is skipped — most repos in the estate do not publish.
    """
    if not apply:
        audit = True

    targets = resolve_target_directories(path, all, org=org)
    repos_to_sync: list[tuple[str, str]] = []
    for target in targets:
        repo_name = get_gh_repo_name(target)
        if repo_name:
            repos_to_sync.append((target.name, repo_name))

    if org and not repos_to_sync:
        for r in discover_org_repos(org):
            repos_to_sync.append((r.split("/")[-1], r))

    console.print(Panel.fit("[bold cyan]GitHub Deployment Environment Governance[/bold cyan]", border_style="cyan"))

    cfg = load_policy_config()
    failures = 0
    for display_name, repo_name in repos_to_sync:
        desired = cfg.environments(repo_name)
        if not desired:
            console.print(f"[dim]· {display_name} ({repo_name}): declares no environments, skipped[/dim]")
            continue

        if apply:
            actions, messages = sync_repo_environments(repo_name, desired, dry_run=dry_run)
            if actions:
                console.print(f"[green]✓ {display_name} ({repo_name}):[/green]")
                for m in messages:
                    console.print(f"   [dim]• {m}[/dim]")
            else:
                console.print(f"[dim]· {display_name} ({repo_name}): environments up to date[/dim]")
        else:
            current = fetch_current_environments(repo_name)
            missing = sorted(set(desired) - set(current))
            if missing:
                failures += 1
                console.print(f"[yellow]! {display_name} ({repo_name}): missing {', '.join(missing)}[/yellow]")
            else:
                console.print(f"[green]✓ {display_name} ({repo_name}): {', '.join(sorted(desired))} present[/green]")

    if audit and failures > 0:
        console.print(f"\n[bold yellow]Audit complete: {failures} repo(s) missing declared environments.[/bold yellow]")
        console.print("[dim]Run with --apply to synchronize.[/dim]")
    elif audit:
        console.print("\n[bold green]SUCCESS: all inspected repos have their declared environments.[/bold green]")


@app.command(name="pages")
def pages_command(
    path: str | None = typer.Argument(None, help="Target repo directory (defaults to current directory)"),
    audit: bool = typer.Option(False, "--audit", help="Audit GitHub Pages configuration without mutating"),
    apply: bool = typer.Option(False, "--apply", help="Enforce GitHub Pages configuration on GitHub"),
    dry_run: bool = typer.Option(False, "--dry-run", help="Preview Pages changes without applying"),
    all: bool = typer.Option(
        False, "--all", "-a", help="Run across all personal repositories under /Users/ryankelly/code/personal/"
    ),
) -> None:
    """Audits and synchronizes GitHub Pages and custom domain configuration declared in the profile."""
    if not apply:
        audit = True

    targets = resolve_target_directories(path, all)
    console.print(Panel.fit("[bold cyan]GitHub Pages Governance[/bold cyan]", border_style="cyan"))

    cfg = load_policy_config()
    failures = 0
    for target in targets:
        repo_name = get_gh_repo_name(target)
        if not repo_name:
            console.print(f"[yellow]? {target.name}: no GitHub remote, skipped[/yellow]")
            continue

        policy = cfg.pages(repo_name)
        if not policy or not policy.enabled:
            console.print(f"[dim]· {target.name} ({repo_name}): Pages not enabled in profile, skipped[/dim]")
            continue

        if apply:
            res = align_pages(repo_name, policy, dry_run=dry_run)
            status = res.get("status")
            cname_str = policy.cname or "default domain"
            if status == "aligned":
                console.print(f"[dim]· {target.name} ({repo_name}): Pages up to date ({cname_str})[/dim]")
            elif status == "dry_run":
                console.print(
                    f"[yellow]~ {target.name} ({repo_name}): would configure Pages: {res.get('actions')}[/yellow]"
                )
            elif status == "success":
                console.print(
                    f"[green]✓ {target.name} ({repo_name}): Pages configured: {res.get('actions_taken')}[/green]"
                )
            else:
                failures += 1
                err = res.get("error")
                console.print(f"[bold red]✗ {target.name} ({repo_name}): failed to align Pages ({err})[/bold red]")
        else:
            current = inspect_pages(repo_name, expected=policy)
            if current.get("is_aligned"):
                cname_str = current.get("cname") or "default domain"
                console.print(f"[green]✓ {target.name} ({repo_name}): Pages aligned ({cname_str})[/green]")
            else:
                failures += 1
                reasons = ", ".join(current.get("drift_reasons", [])) or "not aligned"
                console.print(f"[yellow]! {target.name} ({repo_name}): Pages drift detected: {reasons}[/yellow]")

    if audit and failures > 0:
        console.print(f"\n[bold yellow]Audit complete: {failures} repo(s) have Pages drift.[/bold yellow]")
        console.print("[dim]Run with --apply to synchronize.[/dim]")
        raise typer.Exit(1)
    elif audit:
        console.print("\n[bold green]SUCCESS: all inspected repos have aligned Pages configurations.[/bold green]")


@app.command(name="issue-triage")
def issue_triage_command(
    path: str | None = typer.Argument(None, help="Target repo directory (defaults to current directory)"),
    repo: str | None = typer.Option(None, "--repo", "-r", help="Target GitHub repo (e.g. rtkelly13/design-system)"),
    org: str | None = typer.Option(None, "--org", "-o", help="Target GitHub organization (e.g. rtkelly-labs)"),
    label: str | None = typer.Option(None, "--label", "-l", help="Filter issues by label"),
    all: bool = typer.Option(
        False, "--all", "-a", help="Run across all personal repositories under /Users/ryankelly/code/personal/"
    ),
    json_output: bool = typer.Option(False, "--json", help="Output triage findings as JSON"),
) -> None:
    """Terminal dashboard for open issues across the estate categorized into actionable buckets."""
    repos_to_scan: list[str] = []
    if repo:
        repos_to_scan.append(repo)
    elif org and not path and not all:
        repos_to_scan.extend(discover_org_repos(org))
    else:
        targets = resolve_target_directories(path, all, org=org)
        for target in targets:
            name = get_gh_repo_name(target)
            if name and name not in repos_to_scan:
                repos_to_scan.append(name)
        if org and not repos_to_scan:
            repos_to_scan.extend(discover_org_repos(org))

    all_issues: list[IssueItem] = []
    for r in repos_to_scan:
        all_issues.extend(fetch_repo_issues(r, label=label))

    dashboard = build_triage_dashboard(all_issues)

    if json_output:
        typer.echo(json.dumps(dashboard.model_dump(mode="json"), indent=2))
        return

    title = f"Open Source Issue Triage: {dashboard.total_issues} Open Issues Across {len(repos_to_scan)} Repos"
    console.print(Panel.fit(f"[bold cyan]{title}[/bold cyan]", border_style="cyan"))

    # 1. Needs Triage
    console.print(
        f"\n[bold red]🚨 NEEDS TRIAGE (No type label and 0 responses) ({len(dashboard.needs_triage)})[/bold red]"
    )
    if not dashboard.needs_triage:
        console.print("  [dim]None[/dim]")
    for item in dashboard.needs_triage:
        author_str = f" by @{item.author}" if item.author else ""
        console.print(f"  • [bold]{item.short_ref}[/bold]: {item.title}{author_str}")
        console.print(f"    [dim]{item.url}[/dim]")

    # 2. Active Bugs
    console.print(f"\n[bold red]🐛 ACTIVE BUGS ({len(dashboard.active_bugs)})[/bold red]")
    if not dashboard.active_bugs:
        console.print("  [dim]None[/dim]")
    for item in dashboard.active_bugs:
        console.print(f"  • [bold]{item.short_ref}[/bold]: {item.title} [red][type: bug][/red]")
        console.print(f"    [dim]{item.url}[/dim]")

    # 3. Community
    console.print(f"\n[bold magenta]🙋 COMMUNITY / GOOD FIRST ISSUE ({len(dashboard.community)})[/bold magenta]")
    if not dashboard.community:
        console.print("  [dim]None[/dim]")
    for item in dashboard.community:
        lbls = [label_name for label_name in item.labels if label_name.lower() in ("good first issue", "help wanted")]
        tag_str = f" [{', '.join(lbls)}]" if lbls else ""
        console.print(f"  • [bold]{item.short_ref}[/bold]: {item.title}[magenta]{tag_str}[/magenta]")
        console.print(f"    [dim]{item.url}[/dim]")

    # 4. Stale Repro
    console.print(f"\n[bold yellow]💤 STALE WAITING ON REPRO (> 14 days) ({len(dashboard.stale_repro)})[/bold yellow]")
    if not dashboard.stale_repro:
        console.print("  [dim]None[/dim]")
    for item in dashboard.stale_repro:
        console.print(f"  • [bold]{item.short_ref}[/bold]: {item.title} [yellow][status: needs-repro][/yellow]")
        console.print(f"    [dim]{item.url}[/dim]")

    if dashboard.other:
        console.print(f"\n[dim]Other open issues (already triaged): {len(dashboard.other)}[/dim]")


@app.command(name="pr-triage")
def pr_triage_command(
    path: str | None = typer.Argument(None, help="Target repo directory (defaults to current directory)"),
    repo: str | None = typer.Option(None, "--repo", "-r", help="Target GitHub repo (e.g. rtkelly13/design-system)"),
    org: str | None = typer.Option(None, "--org", "-o", help="Target GitHub organization (e.g. rtkelly-labs)"),
    all: bool = typer.Option(
        False, "--all", "-a", help="Run across all personal repositories under /Users/ryankelly/code/personal/"
    ),
    update_behind: bool = typer.Option(False, "--update-behind", help="Update branch for PRs behind main"),
    merge_ready: bool = typer.Option(False, "--merge-ready", help="Squash and merge PRs that are ready"),
    json_output: bool = typer.Option(False, "--json", help="Output PR triage findings as JSON"),
) -> None:
    """Terminal dashboard for open PRs with automated batch actions."""
    repos_to_scan: list[str] = []
    if repo:
        repos_to_scan.append(repo)
    elif org and not path and not all:
        repos_to_scan.extend(discover_org_repos(org))
    else:
        targets = resolve_target_directories(path, all, org=org)
        for target in targets:
            name = get_gh_repo_name(target)
            if name and name not in repos_to_scan:
                repos_to_scan.append(name)
        if org and not repos_to_scan:
            repos_to_scan.extend(discover_org_repos(org))

    all_prs: list[PRItem] = []
    for r in repos_to_scan:
        all_prs.extend(fetch_repo_prs(r))

    dashboard = build_pr_triage_dashboard(all_prs)

    if json_output:
        typer.echo(json.dumps(dashboard.model_dump(mode="json"), indent=2))
        return

    title = f"Open Source Pull Request Triage: {dashboard.total_prs} Open PRs Across {len(repos_to_scan)} Repos"
    console.print(Panel.fit(f"[bold cyan]{title}[/bold cyan]", border_style="cyan"))

    # 1. Ready
    console.print(f"\n[bold green]🟢 READY TO MERGE ({len(dashboard.ready)})[/bold green]")
    if not dashboard.ready:
        console.print("  [dim]None[/dim]")
    for item in dashboard.ready:
        console.print(f"  • [bold]{item.short_ref}[/bold]: {item.title} (branch: {item.head_branch})")
        console.print(f"    [dim]{item.url}[/dim]")

    # 2. Behind
    console.print(f"\n[bold yellow]🟡 BEHIND MAIN ({len(dashboard.behind)})[/bold yellow]")
    if not dashboard.behind:
        console.print("  [dim]None[/dim]")
    for item in dashboard.behind:
        console.print(f"  • [bold]{item.short_ref}[/bold]: {item.title} (branch: {item.head_branch})")
        console.print(f"    [dim]{item.url}[/dim]")

    # 3. Blocked
    console.print(f"\n[bold red]🔴 BLOCKED / FAILING ({len(dashboard.blocked)})[/bold red]")
    if not dashboard.blocked:
        console.print("  [dim]None[/dim]")
    for item in dashboard.blocked:
        reasons: list[str] = []
        if item.is_draft:
            reasons.append("draft")
        if item.mergeable == "CONFLICTING":
            reasons.append("conflict")
        if item.failed_checks:
            reasons.append(f"failing: {', '.join(item.failed_checks)}")
        if item.missing_required_checks:
            reasons.append(f"missing: {', '.join(item.missing_required_checks)}")
        reason_str = f" [{', '.join(reasons)}]" if reasons else ""
        console.print(f"  • [bold]{item.short_ref}[/bold]: {item.title}[red]{reason_str}[/red]")
        console.print(f"    [dim]{item.url}[/dim]")

    # 4. Pending
    console.print(f"\n[bold cyan]⏳ IN FLIGHT / PENDING ({len(dashboard.pending)})[/bold cyan]")
    if not dashboard.pending:
        console.print("  [dim]None[/dim]")
    for item in dashboard.pending:
        pending_str = f" [pending: {', '.join(item.pending_checks)}]" if item.pending_checks else ""
        console.print(f"  • [bold]{item.short_ref}[/bold]: {item.title}[cyan]{pending_str}[/cyan]")
        console.print(f"    [dim]{item.url}[/dim]")

    # 5. Stale
    console.print(f"\n[bold magenta]💤 STALE / IDLE (> 14 days) ({len(dashboard.stale)})[/bold magenta]")
    if not dashboard.stale:
        console.print("  [dim]None[/dim]")
    for item in dashboard.stale:
        console.print(f"  • [bold]{item.short_ref}[/bold]: {item.title}")
        console.print(f"    [dim]{item.url}[/dim]")

    # Batch Actions
    if update_behind and dashboard.behind:
        console.print("\n[bold yellow]── Updating behind branches ──[/bold yellow]")
        for item in dashboard.behind:
            ok, msg = update_behind_pr(item)
            if ok:
                console.print(f"  [green]✓ {msg}[/green]")
            else:
                console.print(f"  [red]✗ {msg}[/red]")

    if merge_ready and dashboard.ready:
        console.print("\n[bold green]── Merging ready PRs ──[/bold green]")
        for item in dashboard.ready:
            ok, msg = merge_ready_pr(item)
            if ok:
                console.print(f"  [green]✓ {msg}[/green]")
            else:
                console.print(f"  [red]✗ {msg}[/red]")


@app.command()
def verify_pr_checks(
    pr: str = typer.Argument(..., help="PR number or branch name"),
    repo: str | None = typer.Option(None, "--repo", "-r", help="Target GitHub repo (e.g. rtkelly13/design-system)"),
) -> None:
    """Strictly verifies that all repo-specific required CI status checks pass for a given PR before merging."""
    target_repo = repo or get_gh_repo_name(pathlib.Path.cwd()) or "rtkelly13/shared-utilities"
    required_checks = get_required_checks_for_repo(target_repo)

    cmd = ["gh", "pr", "checks", pr, "--json", "name,state,bucket"]
    if repo:
        cmd.extend(["--repo", repo])

    res = subprocess.run(
        cmd,
        capture_output=True,
        text=True,
    )
    if res.returncode != 0:
        console.print(f"[bold red]❌ Failed to fetch checks for PR {pr}: {res.stderr.strip()}[/bold red]")
        sys.exit(1)

    checks = json.loads(res.stdout)
    check_map = {c.get("name"): c for c in checks}

    missing = [name for name in required_checks if name not in check_map]
    if missing:
        console.print(
            f"[bold red]❌ BLOCKED: PR {pr} in {target_repo} is missing required CI checks: {missing}[/bold red]"
        )
        console.print("[dim]Every PR must trigger and pass all required checks before merging.[/dim]")
        sys.exit(1)

    failed: list[tuple[str, str]] = []
    pending: list[tuple[str, str]] = []

    for name in required_checks:
        chk = check_map[name]
        bucket = chk.get("bucket")
        state_str = str(chk.get("state") or "")
        if bucket in ("fail", "cancel"):
            failed.append((name, state_str))
        elif bucket == "pending":
            pending.append((name, state_str))

    if failed:
        console.print(f"[bold red]❌ BLOCKED: Required CI check(s) failed for PR {pr}:[/bold red]")
        for name, state in failed:
            console.print(f"  • [red]{name}: {state}[/red]")
        sys.exit(1)

    if pending:
        console.print(f"[bold yellow]⏳ BLOCKED: Required CI check(s) still pending for PR {pr}:[/bold yellow]")
        for name, state in pending:
            console.print(f"  • [yellow]{name}: {state}[/yellow]")
        sys.exit(1)

    console.print(f"[bold green]✓ All hardcoded required status checks passed for PR {pr}![/bold green]")


@app.command()
def apply_policy(
    policy: str = typer.Option("all", "--policy", "-p", help="Policy to apply: ai, security, or all"),
    repo: str | None = typer.Option(None, "--repo", "-r", help="Target repo directory or name"),
    dry_run: bool = typer.Option(False, "--dry-run", help="Preview changes without writing files"),
) -> None:
    """Applies parameterized governance policies (AI policy, security policy, README disclosure) to a target repo."""
    from shared_utilities.repo_governance.policy_template_engine import (
        apply_ai_policy,
        apply_security_policy,
        detect_repo_metadata,
        inject_readme_ai_disclosure,
    )

    repo_dir = pathlib.Path(repo) if repo else pathlib.Path.cwd()
    if not repo_dir.exists() and (pathlib.Path.cwd().parent / repo_dir.name).exists():
        repo_dir = pathlib.Path.cwd().parent / repo_dir.name

    if not repo_dir.exists() or not (repo_dir / ".git").exists():
        console.print(f"[bold red]❌ Directory {repo_dir} is not a valid git repository.[/bold red]")
        sys.exit(1)

    meta = detect_repo_metadata(repo_dir)
    vis = "Public" if meta["is_public"] else "Private"
    console.print(
        Panel(
            f"[bold white]Applying Governance Policies to [cyan]{meta['repo_name']}[/cyan][/bold white]\n"
            f"[dim]Visibility: {vis} | Runtimes: {meta['supported_runtimes']}[/dim]"
        )
    )

    if policy in ("ai", "all"):
        apply_ai_policy(repo_dir, meta, dry_run=dry_run)
        inject_readme_ai_disclosure(repo_dir, meta, dry_run=dry_run)
        console.print("  [green]✓ AI_POLICY.md and README.md disclosure applied[/green]")

    if policy in ("security", "all") and meta["is_public"]:
        apply_security_policy(repo_dir, meta, dry_run=dry_run)
        console.print("  [green]✓ SECURITY.md applied[/green]")

    console.print("\n[bold green]✓ Policy application complete![/bold green]")


@app.command()
def sync_policies(
    config_file: str = typer.Option("config/repo_policies.json", "--config", "-c", help="Path to repo_policies.json"),
    public_only: bool = typer.Option(True, "--public-only/--all", help="Only sync public open source profile repos"),
    dry_run: bool = typer.Option(False, "--dry-run", help="Preview changes without writing files"),
) -> None:
    """Synchronizes governance policies across declared repository profiles."""
    from shared_utilities.repo_governance.policy_template_engine import (
        apply_ai_policy,
        apply_security_policy,
        detect_repo_metadata,
        inject_readme_ai_disclosure,
    )

    cfg_path = pathlib.Path(config_file)
    if not cfg_path.exists() and (pathlib.Path(__file__).parents[3] / config_file).exists():
        cfg_path = pathlib.Path(__file__).parents[3] / config_file

    if not cfg_path.exists():
        console.print(f"[bold red]❌ Config file not found at {config_file}[/bold red]")
        sys.exit(1)

    with cfg_path.open(encoding="utf-8") as f:
        data = json.load(f)

    profiles = data.get("profiles", {})
    base_dir = pathlib.Path.cwd() if (pathlib.Path.cwd() / "shared-utilities").exists() else pathlib.Path.cwd().parent

    for prof_key, prof in profiles.items():
        if public_only and prof_key != "public_open_source":
            continue

        console.print(f"\n[bold yellow]── Syncing Profile: {prof_key} ──[/bold yellow]")
        for r_name in prof.get("repos", []):
            target_path = base_dir / r_name
            if not target_path.exists():
                console.print(f"  [dim]Skipping {r_name} (not found locally at {target_path})[/dim]")
                continue

            meta = detect_repo_metadata(target_path)
            console.print(f"  • [bold cyan]{r_name}[/bold cyan] ({'Public' if meta['is_public'] else 'Private'})")

            if "ai_policy" in prof.get("policies", []):
                apply_ai_policy(target_path, meta, dry_run=dry_run)
                console.print("    [green]✓ AI_POLICY.md[/green]")

            if "readme_ai_disclosure" in prof.get("policies", []):
                inject_readme_ai_disclosure(target_path, meta, dry_run=dry_run)
                console.print("    [green]✓ README.md AI Section[/green]")

            if "security_policy" in prof.get("policies", []):
                apply_security_policy(target_path, meta, dry_run=dry_run)
                console.print("    [green]✓ SECURITY.md[/green]")

    console.print("\n[bold green]✓ Multi-repo policy synchronization complete![/bold green]")


@app.command(name="agents-audit")
def agents_audit_command(
    path: str | None = typer.Argument(None, help="Target repository directory path (defaults to CWD)"),
    all: bool = typer.Option(
        False, "--all", "-a", help="Audit all personal repositories under /Users/ryankelly/code/personal/"
    ),
    json_output: bool = typer.Option(False, "--json", help="Emit findings as JSON for an agent to act on"),
    strict: bool = typer.Option(False, "--strict", help="Fail on warnings too, not only errors"),
    write_waivers: bool = typer.Option(
        False, "--write-waivers", help=f"Append a stub for every surviving finding to {WAIVER_FILENAME}"
    ),
) -> None:
    """Audits AGENTS.md and the docs tree against the machine-decidable rules.

    Only the deterministic half of `docs/agent-consistency.md` is gated here. Whether an
    instruction belongs in the root file, whether it is vague, and whether two contradict each
    other need judgement — `--json` exists so an agent can pick those up with that document as
    its rubric.

    A repo dismisses a finding by committing a waiver to `.agents-audit.json`. Waivers need a
    reason, may carry an `expires` date, and are reported once they stop suppressing anything —
    so the dismissal list cannot quietly become the ball of mud the rules exist to prevent.
    `--write-waivers` emits the stubs with an empty reason, which the audit then fails on until
    each one is justified.
    """
    # Repo selection narrates which repos it skipped. In `--json` mode stdout
    # belongs to the payload, so that narration goes to stderr instead.
    if json_output:
        with contextlib.redirect_stdout(sys.stderr):
            targets = resolve_target_directories(path, all)
    else:
        targets = resolve_target_directories(path, all)
    config = load_policy_config()
    results: list[AuditResult] = []

    for target in targets:
        rules = config.agents_md(target.name)
        results.append(audit_repo(target, rules))

    if json_output:
        payload = {
            "results": [r.model_dump(mode="json") for r in results],
            "gating_checks": list(GATING_CHECKS),
            "report_only_checks": list(REPORT_ONLY_CHECKS),
            "rubric": "docs/agent-consistency.md",
        }
        # Plain stdout, not `console.print_json` — Rich adds ANSI colour and
        # wrapping, which is the structured-output anti-pattern
        # `docs/agent-consistency.md` § *Agent DX* warns about. This stream is
        # for a machine.
        typer.echo(json.dumps(payload, indent=2))
    else:
        _render_audit(results)

    if write_waivers:
        for target, result in zip(targets, results, strict=True):
            written = _append_waiver_stubs(target, result)
            if written:
                console.print(
                    f"[yellow]{target.name}: wrote {written} stub(s) to {WAIVER_FILENAME} — "
                    f"fill in each `reason` or the audit stays red.[/yellow]"
                )

    failed = any(r.failed or (strict and r.findings) for r in results)
    if failed:
        raise typer.Exit(code=1)


def _render_audit(results: list[AuditResult]) -> None:
    """Print one table per repo that has findings, plus the report-only metrics."""

    for result in results:
        if not result.findings and not result.suppressed:
            console.print(f"[green]✓ {result.repo}: clean[/green]")
            continue

        table = Table(title=f"{result.repo} — AGENTS.md audit", title_style="bold")
        table.add_column("Check", style="cyan", no_wrap=True)
        table.add_column("Where", no_wrap=True)
        table.add_column("Finding")
        for finding in result.findings:
            where = finding.path if finding.line is None else f"{finding.path}:{finding.line}"
            table.add_row(
                f"[{_SEVERITY_STYLES.get(finding.severity, 'white')}]{finding.check}[/]",
                where,
                finding.message,
            )
        console.print(table)

        if result.suppressed:
            console.print(f"  [dim]{len(result.suppressed)} finding(s) waived in {WAIVER_FILENAME}[/dim]")
        metrics = ", ".join(f"{k} {v}" for k, v in result.metrics.items())
        console.print(f"  [dim]metrics (not gated): {metrics}[/dim]\n")


def _append_waiver_stubs(repo_path: pathlib.Path, result: AuditResult) -> int:
    """Add an unreasoned stub per surviving finding. Returns how many were new."""
    waiver_path = repo_path / WAIVER_FILENAME
    existing = load_waivers(repo_path)
    known = {w.key for w in existing.waivers}
    additions = [
        Waiver(check=f.check, path=f.path, reason="")
        for f in result.findings
        if f.key not in known and f.check in GATING_CHECKS
    ]
    if not additions:
        return 0
    existing.waivers.extend(additions)
    waiver_path.write_text(json.dumps(existing.model_dump(mode="json"), indent=2) + "\n", encoding="utf-8")
    return len(additions)


@app.command(name="vercel-gating")
def vercel_gating_command(
    path: str | None = typer.Argument(None, help="Target repository directory path (defaults to CWD)"),
    all: bool = typer.Option(False, "--all", "-a", help="Check every Vercel project in the team, not just this repo's"),
    days: int | None = typer.Option(None, "--days", help="Window for observed deployments (default: config)"),
) -> None:
    """Audits that Vercel-linked repos do not *create* deployments for branch pushes.

    The Hobby quota is spent when a deployment is created, not when it builds, so
    ``ignoreCommand`` skipping is not gating — see docs/repo-governance.md.
    """
    cfg = load_policy_config()
    if path and not pathlib.Path(path).expanduser().exists():
        named = personal_repos_dir() / pathlib.Path(path).name
        if (named / ".git").exists():
            path = str(named)
    target_dirs = resolve_target_directories(path, all)
    if path and not target_dirs:
        console.print(f"[bold red]❌ No repository found at {path}[/bold red]")
        raise typer.Exit(2)
    only_repo = None if all or not target_dirs else target_dirs[0].name

    rules = cfg.vercel_gating(only_repo or "")
    team_id = rules.team_id or os.environ.get("VERCEL_TEAM_ID", "")
    if not team_id:
        console.print("[bold red]❌ No Vercel team id: set defaults.vercel.team_id or VERCEL_TEAM_ID[/bold red]")
        raise typer.Exit(2)
    window = days if days else rules.window_days

    try:
        results = audit_projects(
            team_id=team_id,
            window_days=window,
            repos_dir=personal_repos_dir(),
            only_repo=only_repo,
        )
    except RuntimeError as exc:
        console.print(f"[bold red]❌ {exc}[/bold red]")
        raise typer.Exit(2) from exc

    if not results:
        console.print(f"[yellow]No linked Vercel projects for {only_repo or 'the team'}[/yellow]")
        raise typer.Exit(0)

    table = Table(title=f"Vercel deployment-creation gating (window: {window}d)")
    table.add_column("Project", style="bold white")
    table.add_column("Repo", style="dim")
    table.add_column("Creates on push")
    table.add_column("vercel.json gate")
    table.add_column("Verdict", style="bold")

    errors = 0
    for facts, findings in results:
        errors += sum(1 for f in findings if f.severity == "error")
        deny_all = any(p in ("*", "**") for p in (facts.deny or ()))
        if facts.allow is None:
            gate = "—"
        else:
            gate = f"{len(facts.allow)} allowed / {'deny-all' if deny_all else 'NO FALLBACK'}"
        create = {"enabled": "all branches", "disabled": "off"}.get(facts.create_deployments or "", "legacy")
        error_rules = [f.rule for f in findings if f.severity == "error"]
        warn_rules = [f.rule for f in findings if f.severity == "warn"]
        if error_rules:
            verdict = "[red]" + "; ".join(error_rules) + "[/red]"
        elif warn_rules:
            verdict = "[yellow]" + "; ".join(warn_rules) + "[/yellow]"
        else:
            verdict = "[green]✓ gated[/green]"
        table.add_row(facts.name, facts.repo or "—", create, gate, verdict)
    console.print(table)

    for facts, findings in results:
        for finding in findings:
            style = _SEVERITY_STYLES.get(finding.severity, "white")
            console.print(f"  [{style}]{finding.rule}[/{style}] {facts.name}: {finding.detail}")

    if errors:
        raise typer.Exit(1)


@app.command(name="gitignore")
def gitignore_command(
    path: str | None = typer.Argument(None, help="Target repository directory path (defaults to CWD)"),
    all: bool = typer.Option(
        False, "--all", "-a", help="Scan all personal repositories under /Users/ryankelly/code/personal/"
    ),
    org: str | None = typer.Option(None, "--org", "-o", help="Target GitHub organization (e.g. rtkelly-labs)"),
    language: str | None = typer.Option(
        None, "--language", "-l", help="Language preset(s) to enforce (e.g. 'python', 'dotnet', 'node')"
    ),
    apply: bool = typer.Option(False, "--apply", help="Apply missing gitignore entries. Without this, audits only."),
    dry_run: bool = typer.Option(False, "--dry-run", help="Preview mutations without applying changes"),
    json_output: bool = typer.Option(False, "--json", help="Output results as JSON"),
) -> None:
    """Audit or synchronize common .gitignore rules across repositories."""
    targets = resolve_target_directories(path, all, org=org)
    if not targets:
        console.print("[bold red]❌ No target repositories found.[/bold red]")
        raise typer.Exit(2)

    languages = [part.strip() for part in language.split(",") if part.strip()] if language else None
    results: list[dict[str, Any]] = []
    has_drift = False

    for target in targets:
        if apply:
            res = align_gitignore(target, dry_run=dry_run, languages=languages)
            res["repo_name"] = target.name
            res["repo_path"] = str(target)
            results.append(res)
        else:
            res = inspect_gitignore(target, languages=languages)
            res["repo_name"] = target.name
            res["repo_path"] = str(target)
            if not res.get("is_aligned"):
                has_drift = True
            results.append(res)

    if json_output:
        typer.echo(json.dumps(results, indent=2))
        if not apply and has_drift:
            raise typer.Exit(1)
        return

    mode_title = "ENFORCE (APPLY)" if apply else "AUDIT"
    if apply and dry_run:
        mode_title = "ENFORCE (DRY-RUN)"
    console.print(Panel.fit(f"[bold cyan]Common .gitignore: {mode_title}[/bold cyan]", border_style="cyan"))

    table = Table(title="Repository .gitignore Status")
    table.add_column("Repository", style="bold white")
    table.add_column("Languages", style="cyan")
    table.add_column("Status", style="bold")
    table.add_column("Details")

    for r in results:
        status = str(r.get("status", "unknown"))
        langs = ", ".join(r.get("languages", [])) or "[dim]common[/dim]"
        if apply:
            added = r.get("added", [])
            details = f"Added: {', '.join(added)}" if added else "Already configured"
            style = "green" if status in ("aligned", "already_configured") else "red"
        else:
            missing = r.get("missing_lines", [])
            details = f"Missing: {', '.join(missing)}" if missing else "Fully compliant"
            style = "green" if r.get("is_aligned") else "yellow"
        table.add_row(r["repo_name"], langs, f"[{style}]{escape(status)}[/{style}]", escape(details))

    console.print(table)
    if not apply and has_drift:
        console.print(
            "\n[yellow]Run 'repo-governance gitignore --apply' or 'workspace gitignore sync' to fix.[/yellow]"
        )
        raise typer.Exit(1)


@app.command(name="apps")
def apps_command(
    target_dir: str | None = typer.Argument(None, help="Target repository directory path (defaults to org scan)"),
    org: str = typer.Option("rtkelly-labs", "--org", "-o", help="Target GitHub organization or account"),
    audit: bool = typer.Option(False, "--audit", help="Audit GitHub Apps installations and repo scoping"),
    enforce: bool = typer.Option(False, "--enforce", help="Sync missing repo connections and apply in-repo config"),
    dry_run: bool = typer.Option(False, "--dry-run", help="Preview API mutations without applying"),
    coderabbit: bool = typer.Option(
        False, "--coderabbit", help="Also audit/enforce .coderabbit.yaml across target repos"
    ),
    review_tools: bool = typer.Option(
        False,
        "--review-tools",
        help="Also audit/enforce code review tool configs (.coderabbit.yaml, codecov.yml)",
    ),
) -> None:
    """Audits and governs GitHub Apps and PR reviewer integrations across organizations."""
    if not enforce:
        audit = True

    from shared_utilities.repo_governance.github_apps_manager import (
        GitHubLookupError,
        audit_account_apps,
        sync_account_app_repos,
    )
    from shared_utilities.repo_governance.review_tool_configs import (
        align_coderabbit_config,
        align_review_configs,
        inspect_coderabbit_config,
        inspect_review_configs,
    )

    mode_title = "ENFORCE (SYNC)" if enforce else "AUDIT"
    if enforce and dry_run:
        mode_title = "ENFORCE (DRY-RUN)"
    panel_title = f"[bold cyan]GitHub Apps Governance ({org}): {mode_title}[/bold cyan]"
    console.print(Panel.fit(panel_title, border_style="cyan"))

    try:
        results = audit_account_apps(org)
    except GitHubLookupError as e:
        console.print(f"[bold red]✗ GitHub lookup failed for '{org}': {e}[/bold red]")
        sys.exit(1)
    if not results:
        console.print(f"[dim]No GitHub Apps declared for account/organization '{org}' in repo_policies.json.[/dim]")
        return

    table = Table(title=f"Declared GitHub Apps for @{org}")
    table.add_column("App Name", style="bold white")
    table.add_column("Slug", style="dim")
    table.add_column("Installed", style="bold")
    table.add_column("Selection", style="cyan")
    table.add_column("Connected Repos")
    table.add_column("Status", style="bold")

    failures = 0
    for r in results:
        installed_str = "[green]✓ Yes[/green]" if r.installed else "[red]✗ No[/red]"
        status_str = (
            "[green]ALIGNED[/green]"
            if r.is_aligned
            else ("[bold red]DRIFTED[/bold red]" if r.required else "[yellow]UNINSTALLED[/yellow]")
        )
        if not r.is_aligned and r.required:
            failures += 1

        connected_summary = f"{len(r.actual_repos)} repos" if r.selection != "all" else "All repos"
        if r.missing_repos:
            connected_summary += f" [yellow](missing: {len(r.missing_repos)})[/yellow]"

        table.add_row(
            r.app_name,
            r.app_slug,
            installed_str,
            r.selection,
            connected_summary,
            status_str,
        )

    console.print(table)

    # Detailed report / instructions
    for r in results:
        if not r.installed:
            console.print(f"\n[bold yellow]⚠ {r.app_name} ({r.app_slug}) is not installed on @{org}:[/bold yellow]")
            if r.instructions:
                console.print(f"   [cyan]Install link:[/cyan] {r.install_url}")
                console.print(
                    "   [dim]GitHub security requires an organization admin to authorize third-party apps.[/dim]"
                )
        elif r.missing_repos:
            console.print(f"\n[yellow]⚠ {r.app_name} is missing connections to:[/yellow] {', '.join(r.missing_repos)}")

    # Enforce logic
    sync_failures = 0
    if enforce:
        console.print("\n[bold cyan]Syncing GitHub App repository connections...[/bold cyan]")
        for r in results:
            if not r.installed:
                console.print(f"[yellow]Skipping {r.app_slug}: install manually before connecting repos.[/yellow]")
                continue
            sync = sync_account_app_repos(org, r.app_slug, dry_run=dry_run)
            if not sync.ok:
                sync_failures += 1
            for m in sync.messages:
                style = "green" if sync.ok else "yellow"
                console.print(f"   [{style}]· {m}[/{style}]")

    # In-repo config (e.g. CodeRabbit, Codecov, SonarCloud)
    target_path = pathlib.Path(target_dir).resolve() if target_dir else None
    targets = [target_path] if target_path else resolve_target_directories(None, all_repos=True, org=org)

    if coderabbit:
        console.print("\n[bold cyan]Auditing/Enforcing .coderabbit.yaml configurations...[/bold cyan]")
        for target in targets:
            if enforce:
                change = align_coderabbit_config(target, dry_run=dry_run)
                style = "green" if change.changed else "dim"
                console.print(f"   [{style}]· {target.name}: {change.message}[/{style}]")
            else:
                res = inspect_coderabbit_config(target)
                style = "green" if res.is_aligned else "yellow"
                console.print(f"   [{style}]· {target.name}: {res.status}[/{style}]")

    if review_tools:
        console.print(
            "\n[bold cyan]Auditing/Enforcing code review tool configurations "
            "(.coderabbit.yaml, codecov.yml)...[/bold cyan]"
        )
        for target in targets:
            console.print(f" [bold white]{target.name}:[/bold white]")
            if enforce:
                align_results = align_review_configs(target, org=org, dry_run=dry_run)
                for tool in align_results:
                    style = "green" if tool.changed else "dim"
                    console.print(f"   [{style}]· {tool.tool}: {tool.message}[/{style}]")
            else:
                review_status = inspect_review_configs(target)
                for row in review_status.by_tool():
                    style = "green" if row.status.is_aligned else "yellow"
                    console.print(f"   [{style}]· {row.tool}: {row.status.status}[/{style}]")

    if enforce and sync_failures > 0:
        console.print(f"\n[bold red]FAILED: {sync_failures} GitHub App sync(s) failed on @{org}.[/bold red]")
        sys.exit(1)
    if audit and failures > 0:
        console.print(f"\n[bold red]FAILED: {failures} required GitHub App(s) drifted on @{org}.[/bold red]")
        sys.exit(1)
    elif audit:
        console.print("\n[bold green]SUCCESS: all declared GitHub Apps conform to policy.[/bold green]")


def main():
    app()


if __name__ == "__main__":
    main()
