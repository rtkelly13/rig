# Published packages and deployed artifacts

`uv run workspace packages` (alias `uv run workspace artifacts`) tracks every npm and NuGet package the estate publishes,
surfacing local manifest versions alongside both latest deployed releases and latest stable releases on public registries.

`uv run workspace packages audit` performs deep governance validation against the publishing GitHub repositories,
verifying provenance, OIDC trust configuration, and workflow health.

The bindings are declared in `config/managed-projects.json`, under each project's
`packages` list (ADR 0020: edit the JSON, let the CLI validate).

```json
"packages": [
  {
    "registry": "npm",
    "name": "@rtkelly-labs/design-system",
    "manifest": "packages/design-system/package.json",
    "workflow": "publish-package.yml",
    "auth": "oidc"
  }
]
```

`registry` is `npm` or `nuget`. `manifest` is the file that declares the repository URL: `package.json`, or the
`.props`/`.csproj` holding `<RepositoryUrl>`. `workflow` is the file name under `.github/workflows/`. `auth` is
`oidc` (trusted publishing, the default) or `token`. An optional `environment` names the GitHub environment the
trust config requires.

## Why it exists

Moving a repository to another owner breaks trusted publishing without saying so. The registry's trust config still
names the old owner, so every OIDC publish fails. npm reports it as a bare `E404` on `PUT`. Nothing else in CI notices
that the package has stopped shipping. `@rtkelly13/design-system` sat at 0.12.0 for three weeks after the move to
`rtkelly-labs` while `main` went to 0.16.0.

## Checks

| Check | Source | Fails when |
| --- | --- | --- |
| `repo` | `gh api repos/{slug}` | the declared repo redirects (it was moved; update `managed-projects.json`) |
| `manifest` | manifest on the default branch | its repository URL names another repo. npm: **fail**, because npm verifies provenance against `repository.url` and refuses the publish with a 422. NuGet: warn |
| `version` | manifest vs registry `latest` | warn when the manifest is ahead, with the age of the last publish |
| `workflow` | the workflow file | `auth: oidc` without `id-token: write`. Warns on a token secret, and on `auth: token` |
| `trusted-publisher` | npm `versions[latest]._npmUser.trustedPublisher` | warn when `latest` was published by a token. The field is observed, not documented |
| `provenance` | npm attestations, NuGet catalog `repository` | npm: `repository_owner_id` or `repository_id` differs from the live repo, meaning **the repo moved since the last publish**. NuGet: warn when the recorded URL names an old owner |
| `trust` | `npm trust list` (`--trust` only) | the trust config doesn't name the repo and workflow. NuGet: always `manual` |
| `runs` | the workflow's completed runs | the latest completed runs failed (cancelled runs are skipped) |

`--strict` exits 1 on any `fail`. `--json` prints the findings. `--project <name>` limits the run to one project.

## What only the website can do

- **npm trust config.** It can be read and written with `npm trust` (npm ≥ 11.15), but every call needs a 2FA
  code, so `--trust` is opt-in and interactive. A trust config can be added only to a package that already exists.
- **NuGet trusted publishing policies** have no API, read or write. Manage them at
  <https://www.nuget.org/account/trustedpublishing>. A policy matches the owner and repo by name and locks their
  IDs on first use, so a transfer always needs a new policy.
- **Creating an npm org** and **deprecating a NuGet package** are web-only.

## Runbook: move a package to a new scope

npm can't rename or move a scoped package. Publish under the new name and deprecate the old one.

1. Update the repository: `name` and `repository.url` in the manifest, plus every import and dependent package.
   Merge it. The CI publish fails once, because the new name doesn't exist yet and so has no trust config.
2. Create the name with a throwaway version, so the real version can still go out through CI with provenance.
   From an empty directory, with 2FA:
   `npm init -y --scope=<scope>`, set `name` and `version: "0.0.0-bootstrap.0"`, then
   `npm publish --access public --tag bootstrap`.
3. Run `npm trust github <new-name> --repo <owner/repo> --file <workflow>.yml --allow-publish` (npm ≥ 11.15).
   **A new trust config expires unless it completes a publish within 2 days**, so go straight on to step 4.
4. Rerun the failed publish: `gh run rerun <run-id> --repo <owner/repo>`. It publishes the real version through
   OIDC, which binds the trust config and moves `latest` off the placeholder.
5. Run `npm deprecate <new-name>@0.0.0-bootstrap.0 "placeholder"` and
   `npm deprecate <old-name> "Moved to <new-name>"`.
6. Update the `packages` entry here, then run `uv run workspace packages audit --project <name> --trust`.

Don't hand-publish the real version in step 2. If you do, the step 4 rerun finds it already published and skips,
the trust config waits for the next version bump (and may expire), and that version ships with no provenance.

## Runbook: after transferring a repository

1. Run `uv run workspace packages audit`. The `repo`, `manifest` and `provenance` findings list what still names the
   old owner.
2. npm: `npm trust revoke` the old config, then `npm trust github … --repo <new-owner/repo>`.
3. NuGet: create a new policy for the new owner on nuget.org.
4. Change the manifest's repository URL, then publish and re-run the audit.
