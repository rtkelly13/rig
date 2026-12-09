# Shared Utilities

> **`the-vault-system` is archived.** Its simplified remainder is the `vault` CLI here
> (`src/Rig.Cli/Vault/`, `src/Rig.Core/Vault/`); see [docs/vault/](docs/vault/README.md).

## Purpose

This repository is for lightweight shared utilities, experiments, helper scripts, and small standalone assets that do not yet justify their own dedicated repository.

It is expected to expand again over time as new utilities are added.

## Extraction Policy

Utilities may be moved out of this repository when they become sufficiently complex or useful as standalone projects.

Typical reasons to extract a utility into its own repository:

- it develops its own tests, CI, or release workflow
- it accumulates substantial documentation or configuration
- it becomes reusable outside this repo's original context
- it has its own roadmap, lifecycle, or contributor surface

When that happens, this repository should keep only a short pointer to the new home rather than carrying partial copies of the extracted project back in.

## Current Contents

This repository currently contains desktop workspace management tooling, the brand-asset image pipeline (`rig image`), repository governance automation, shared assets, helper scripts, and small standalone files that support personal development workflows.

## Installation

rig is C# on .NET; Paket restores its NuGet packages.

```bash
# Clone the repository
git clone https://github.com/rtkelly13/shared-utilities.git
cd shared-utilities

# Restore tools and packages, then build
dotnet tool restore
dotnet build rig.slnx -m:2
```

## Available Tools

### Desktop Workspaces (`rig desktop workspace`)

Manage and restore Windows desktop workspace layouts from JSON plans.

```bash
# Show current workspace status
rig desktop workspace status

# Validate a workspace plan
rig desktop workspace validate-plan --config desktop-manager/workspace-plan.bundle.json

# Preview a restore without launching anything
rig desktop workspace restore --config desktop-manager/workspace-plan.bundle.json --dry-run
```

### Brand images (`rig image`)

Export and check the managed brand marks under [`assets/`](assets/).

```bash
# Export every declared production cut
rig image cuts -p rtkelly-labs

# Render the masters with Chromium and Svg.Skia and report the divergence
rig image cross-check

# Score the master beside a fresh trace and the constructive pathways
rig image pathways -p rtkelly-labs
```

See [`docs/brand-assets/README.md`](docs/brand-assets/README.md) for the governing model and thresholds.

## Development

```bash
dotnet build rig.slnx -m:2        # build
dotnet test --solution rig.slnx   # run the tests
dotnet format rig.slnx            # format
```

See [docs/development.md](docs/development.md) for every gate.

## License

Personal project - use at your own risk.
