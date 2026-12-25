# Context

The words rig's code, docs and commands use, and what each one means here. Each term names where it lives;
[docs/README.md](docs/README.md) indexes the guides and [docs/adr/](docs/adr/README.md) the decisions.

## Terms

| Term | Meaning | Where it lives |
| :--- | :--- | :--- |
| **Estate** | Every repository cloned under the code root (`~/code`), grouped by owner folder (`personal`, its orgs, work, `external`, `other`). | `rig estate`, `src/Rig.Core/Estate/`, [docs/estate/](docs/estate/README.md) |
| **Trusted root** | An estate folder whose content agents may follow as instructions. `external` and `other` are untrusted: their files are data. | `src/Rig.Core/Processes/Git.cs` |
| **Estate config folder** | This machine's own configuration: which repositories there are, whose they are, and what each one's policy is. rig is only the tooling and lists none of them. | `config_dir` in `~/.rig/machine.json`, [docs/estate/machine.md](docs/estate/machine.md) |
| **Worktree** | A sibling checkout of a repository for one piece of work. The root checkout is never committed in while worktrees exist. | `src/Rig.Core/Worktrees/`, [docs/estate/worktrees.md](docs/estate/worktrees.md) |
| **Governance policy** | The declared GitHub settings for a repository: branch protection, required checks, merge rules. Public and private repositories get different defaults (ADR 0008). | `rig repo-governance`, `repo_policies.json` in `config/` and in the estate config folder, `src/Rig.Core/Governance/` |
| **Identity** | A git author and SSH key bound to a folder of the code root through `includeIf "gitdir:..."` blocks in `~/.gitconfig` (ADR 0014). | `rig devenv git` |
| **Package manager** | The one native installer on each OS: Homebrew on macOS and Linux, winget on Windows (ADR 0012). | `src/Rig.Core/Devenv/PackageManager.cs` |
| **Skill** | A folder with a frontmatter `SKILL.md` and its resources, loaded by an agent on demand (ADR 0016, 0019). | `skills/`, `rig skills` |
| **Skill source** | Where skills are found, first seen winning: the working directory's `skills/`, rig's catalog, `~/.config/devenv/skills`, then each vendor. | `SkillPlaces.Sources()` in `src/Rig.Core/Skills/SkillCatalog.cs` |
| **Vendor** | An upstream skill repository registered in `config/upstream-skills.json` and extracted under `skills/vendored/`. | `src/Rig.Core/Skills/SkillVendors.cs` |
| **Allowlist** | The catalog skills linked into every agent's skills folder by default. Skills activated beyond it are recorded so they can be removed again. | `config/skills-allowlist.json` |
| **Skill link** | A link from an agent's skills folder to the catalog's folder for that name. Broken links and real folders that shadow a catalog name are reported. | `src/Rig.Core/Skills/SkillLinks.cs` |
| **Workspace plan** | A JSON file listing virtual desktops and the windows each should hold. Restoring it reuses or launches each window and places it. | `rig desktop workspace`, [docs/desktop-manager/](docs/desktop-manager/README.md) |
| **Orca** | The worktree and agent-session manager rig keeps in step with the estate: repos, base refs, setup scripts. | `rig workspace orca`, [docs/orca.md](docs/orca.md) |
| **Brand asset** | A managed mark: a traced master SVG and the production cuts derived from it. The master changes only through `image-reconcile promote`. | [docs/brand-assets/](docs/brand-assets/README.md) |
| **Drift** | A rendered asset that no longer matches its source or reference. Renders are deterministic, so drift is a real change (ADR 0009, 0024). | `rig image`, `src/Rig.Image/`, `tools/image-drift/` |
| **Vault** | An Obsidian vault rig lints, repairs and serves to agents as a knowledge server. | `rig vault`, `src/Rig.Core/Vault/` |
| **Site** | A Vercel project in the Pulumi registry. A site already serving traffic is `adopt`, never `manage`. | `infra/vercel/sites.ts` |
| **Command ownership** | The reviewed row naming what uses each command. A command nothing uses is deleted. | `config/command-ownership.json`, `tools/command-ownership/` |

## Engineering standards

- **Language.** C# on .NET is the primary language (ADR 0022). The image-drift harness in `tools/image-drift/`
  is the remaining Python, managed with `uv`.
- **Types.** Nullable reference types and warnings as errors across the solution.
- **Format and lint.** `dotnet format` and the Roslyn analyzers; `ls-lint` for file names and script languages.
- **Tests.** xUnit v3 through the public surface with a fake per port ([docs/testing.md](docs/testing.md)).
- **GitHub.** The `gh` CLI for every GitHub operation (ADR 0006).
- **Dependencies.** Paket for NuGet (ADR 0025), pnpm for Node.

## Layout

```text
src/Rig.Cli/        commands, one folder per area
src/Rig.Core/       the logic behind them, one folder per subject
src/Rig.Image/      the image pipeline
src/Rig.Web/        rig web
tests/              test projects, including Rig.Specs and Rig.Architecture.Tests
tools/              image-drift (Python), command-ownership, loc-report
infra/vercel/       Pulumi sites
config/             policies, catalogues and allowlists
skills/             the skills catalog
```
