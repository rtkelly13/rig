---
name: disk-cleanup
description: Triage, diagnose, and clean up disk space across macOS, Windows, and Linux. Use when the user is running out of disk space, wants to reclaim storage, analyze disk usage, prune caches, clean package managers, or remove stale worktrees.
---

# Disk Cleanup

A repeatable, safe runbook for diagnosing disk pressure, finding disk hogs, and reclaiming storage across macOS, Windows, and Linux.

## Core Philosophy

1. **Measure First**: Never guess. Always run read-only diagnostic commands before deleting anything.
2. **Tiered Safety Ladder**:
   - **Tier 1: Safe Ephemeral Junk** (leftover installer DMGs/ISOs, abandoned temp clones, stale auto-update archives). Zero-risk to purge.
   - **Tier 2: Developer Tooling Caches** (`uv`, NuGet, npm, brew, cargo, pip). Can be rebuilt or refetched on demand.
   - **Tier 3: Repository Worktrees & Build Artifacts** (stale git worktrees, duplicate `node_modules`, `.venv`, `bin`/`obj`, `target/`).
   - **Tier 4: Large App Assets & User Data** (desktop AI VMs like Claude Desktop `rootfs.img`, Docker/WSL virtual disks, duplicate Downloads, Trash/Recycle Bin). Requires explicit user confirmation.
3. **Verify Space Post-Run**: Always run `df -h` or `Get-PSDrive` before and after to quantify reclaimed gigabytes.

---

## Universal Triage Workflow

Follow these steps in sequence:

### Step 1: Check High-Level Drive Capacity
- **macOS**: `df -h / /System/Volumes/Data`
- **Windows** (PowerShell): `Get-PSDrive -PSProvider FileSystem | Select-Object Name, @{N="Used(GB)";E={[math]::round($_.Used/1GB,1)}}, @{N="Free(GB)";E={[math]::round($_.Free/1GB,1)}}`
- **Linux**: `df -h /`

### Step 2: Route to the OS-Specific Runbook
Open and follow the platform-specific guide for deeper diagnosis and commands:
- **macOS**: [`references/macos.md`](references/macos.md)
- **Windows**: [`references/windows.md`](references/windows.md)
- **Linux**: [`references/linux.md`](references/linux.md)

### Step 3: Developer Tooling Caches (Cross-Platform)
Developer package managers frequently accumulate gigabytes of unpruned binaries:

| Ecosystem | Safe Cache Cleanup Command | Typical Savings |
| :--- | :--- | :--- |
| **Python (`uv`)** | `uv cache clean` | 2 – 10 GB |
| **.NET (NuGet)** | `~/.dotnet/dotnet nuget locals all --clear` (or `dotnet nuget locals all --clear`) | 2 – 8 GB |
| **Node (`npm`)** | `npm cache clean --force` | 1 – 5 GB |
| **Node (`pnpm`)** | `pnpm store prune` | 1 – 5 GB |
| **Node (`yarn`)** | `yarn cache clean` | 1 – 3 GB |
| **Rust (`cargo`)** | `cargo cache --autoclean` (or prune `~/.cargo/registry/cache`) | 1 – 5 GB |
| **Docker** | `docker system df` then `docker system prune -f` | 5 – 30 GB |

### Step 4: Stale Git Worktrees & Heavy Repo Folders
Active developers frequently leave temporary worktrees and duplicated environments:
1. List worktrees in active projects:
   ```bash
   git -C <repo-path> worktree list
   ```
2. Verify if clean:
   ```bash
   git -C <worktree-path> status -s
   ```
3. Remove stale/merged worktrees:
   ```bash
   git -C <repo-path> worktree remove --force <worktree-path>
   git -C <repo-path> worktree prune
   ```
4. Search for duplicate dependency folders across repositories:
   - `node_modules`: `find ~/code -type d -name "node_modules" -prune -exec du -sh {} +`
   - `.venv`: `find ~/code -type d -name ".venv" -prune -exec du -sh {} +`

### Step 5: Report Results
Summarize for the user:
- Initial free space vs. final free space.
- Exact breakdown of gigabytes reclaimed per category.
- Optional high-capacity targets (like large desktop VMs or Downloads) that they can decide on.
