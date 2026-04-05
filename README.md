# Shared Utilities

Personal utility scripts for managing development tools, syncing backups, and maintaining the Oh My OpenCode configuration.

## Installation

This project uses [uv](https://docs.astral.sh/uv/) for Python package management.

```bash
# Install uv if you haven't already
curl -LsSf https://astral.sh/uv/install.sh | sh

# Clone the repository
git clone https://github.com/rtkelly13/shared-utilities.git
cd shared-utilities

# Install dependencies
uv sync
```

## Available Tools

### Oh My OpenCode Manager (`omc`)

Manage Oh My OpenCode installation, configuration backup, and restoration.

```bash
# Backup current configuration
uv run omc backup

# Show current status
uv run omc status

# Remove OMC (backs up first)
uv run omc remove

# Initialize OMC from scratch
uv run omc init

# Initialize and restore from backup
uv run omc restore
```

**Configuration Locations:**

- User-wide: `~/.config/opencode/oh-my-opencode.json`
- Project-specific: `.opencode/oh-my-opencode.json`

**Backups stored in:** `./backups/omc/`

### Obsidian Backup Sync (`utils obsidian backup github`)

A highly durable, two-way MVCC sync utility that bridges the active Google Drive vault with a GitHub shadow repository.

All headless processing, vector indexing, and pipeline ingestion are performed on the Backup Vault to ensure the live environment remains stable.

```bash
# Two-Way Sync vault with GitHub
# Uses a shadow Git repo to sync Google Drive changes and merge remote edits
# Requires GITHUB_BACKUP_REPO_URL env var
uv run utils obsidian backup github

# Detect and resolve sync conflicts
uv run utils obsidian backup conflicts
```

## Project Structure

```
shared-utilities/
├── src/
│   └── shared_utilities/
│       ├── omc.py          # Oh My OpenCode manager
│       ├── cli.py          # Main CLI entry point
│       └── obsidian/       # Obsidian sync and backup operations
├── backups/
│   └── omc/                # OMC configuration backups
├── pyproject.toml          # Project configuration
└── README.md               # This file
```

## Development

```bash
# Run tests
uv run pytest

# Add new dependencies
uv add <package-name>

# Format code
uv run ruff format src/

# Lint code
uv run ruff check src/
```

## License

Personal project - use at your own risk.
