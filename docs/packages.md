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

A NuGet entry can also declare the trusted publishing policy that rig cannot read, so the audit can check around it.
All four fields are optional; leave them out rather than guess.

```json
{
  "registry": "nuget",
  "name": "Parquet.SourceGenerator",
  "manifest": "Directory.Build.props",
  "workflow": "release.yml",
  "auth": "oidc",
  "nuget_owner": "rtkelly-labs",
  "nuget_user": "rtk_13",
  "owners": ["rtk_13", "rtkelly-labs"],
  "scopes": ["push-new", "push-version"]
}
```

| Field | Meaning |
| --- | --- |
| `nuget_owner` | the nuget.org user or organisation that owns the policy. It must own the package |
| `nuget_user` | the profile name (not the email) that `NuGet/login` sends as `user:`. For an organisation's policy this is a member's account, so it can differ from `nuget_owner` |
| `owners` | the package's expected nuget.org owners |
| `scopes` | the policy's scopes: `push-new` (needed for a package's first publish), `push-version`, `unlist` |
| `environment` | as above. Set it only if the policy names an environment: a policy without one matches any job |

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
| `login` | NuGet: the job that runs `NuGet/login` | no such job (naming any reusable workflow it calls, whose file the policy must name instead), that job lacks `id-token: write`, or its `user:` differs from `nuget_user`. A `${{ secrets.X \|\| 'rtk_13' }}` fallback counts as `rtk_13`; a secret with no literal warns |
| `environment` | NuGet: that job's `environment:` | it differs from the declared `environment` |
| `push` | NuGet: the `nuget push` after the login | warns when missing, when the push reads a `secrets.NUGET_*` key, or without `--skip-duplicate`, so a rerun after a partial publish fails |
| `trusted-publisher` | npm `versions[latest]._npmUser.trustedPublisher` | warn when `latest` was published by a token. The field is observed, not documented |
| `provenance` | npm attestations, NuGet catalog `repository` | npm: `repository_owner_id` or `repository_id` differs from the live repo, meaning **the repo moved since the last publish**. NuGet: warn when the recorded URL names an old owner |
| `registry` | NuGet flat container | warn when the package does not exist (404: the first publish needs a `push-new` policy) or every version is unlisted |
| `owners` | NuGet search `owners` | warn when it lacks `nuget_owner` or an `owners` entry. Search reindexes on a publish, not on an owner change, so this is advisory: confirm on the package's Manage page |
| `listed` | NuGet registration | warn when the newest listed version is a CI build (`cipr`, or `+` build metadata) |
| `vulnerabilities` | NuGet registration | **fail** when the newest listed version carries an advisory |
| `deprecation` | NuGet registration | warn when the newest listed version is deprecated |
| `trust` | `npm trust list` (`--trust` only) | the trust config doesn't name the repo and workflow |
| `policy` | NuGet, `manual` | not a check: the fields to enter at <https://www.nuget.org/account/trustedpublishing>, one per policy (packages sharing a repo, workflow and owner share one, with a package glob). Printed when `registry` or `provenance` suggests the policy is missing or stale, and for every policy under `--trust` |
| `runs` | the workflow's completed runs | the latest completed runs failed (cancelled runs are skipped) |

`--strict` exits 1 on any `fail`. `--json` prints the findings. `--project <name>` limits the run to one project.

NuGet endpoints are resolved from the V3 service index (`https://api.nuget.org/v3/index.json`), all without auth.

## What only the website can do

- **npm trust config.** It can be read and written with `npm trust` (npm ≥ 11.15), but every call needs a 2FA
  code, so `--trust` is opt-in and interactive. A trust config can be added only to a package that already exists.
- **NuGet trusted publishing policies** have no API, read or write. Manage them at
  <https://www.nuget.org/account/trustedpublishing>; `audit --trust` prints what to enter, and
  [nuget-new-package.md](nuget-new-package.md) drives the page with `agent-browser`. Only the token exchange
  that `NuGet/login` performs is an API. Its key lasts one hour. A policy matches the repository owner and
  repository by name, case-insensitively, plus the workflow file name (the called file, for a reusable workflow)
  and the environment if the policy sets one. A policy for a **public** repo locks the owner and repository IDs
  when it is created (seen in October 2026: `#<id>` shown straight after Create). For a private repo it stays
  temporary until a publish completes, within **7 days**, or is renewed. Either way, after a transfer add a new
  policy, publish, then delete the old one: the owner and repository of an existing policy can't be edited.
- **Creating an npm org** is web-only. **Deprecating a NuGet package** is web-only unless nuget.org has enabled
  the deprecation API for your account. That API (`PUT /api/v2/package/{id}/deprecations`) is undocumented and
  returns 403 otherwise.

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
3. NuGet: add a new policy for the new owner on nuget.org (the audit's `policy` checklist has the fields). Publish
   within 7 days, then delete the old policy.
4. Change the manifest's repository URL, then publish and re-run the audit.
