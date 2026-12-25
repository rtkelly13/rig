# Machine config: `~/.rig/`

**Up:** [Estate](README.md) · [Worktree state](../repo-governance/worktree-state.md)

Some settings belong to the machine, not to a checkout and not to one worktree. The role of the
machine is one of them. So is the GitHub App the software factory mints with. Those values have
one file.

## The two `.rig` folders

| Folder | Holds | Deleting it |
|---|---|---|
| `~/.rig/` | Machine-wide rig state on all platforms: `machine.json` and atomic publish feeds under `~/.rig/feeds/` (for example `~/.rig/feeds/tab-triage.json`). | Loses machine settings and local published feeds |
| `<worktree>/temp/.rig/` | Notes about that worktree, such as wrap-up history | Loses history only. It is meant to be disposable |

`~/.workspace/config.json` stays the place for settings that differ by machine but are not this
file: `tools.estate`, `tools.desktop`, and the other `tools` blocks. `WORKSPACE_HOME` still moves
that file. It does not move `~/.rig/`.

## `machine.json`

The file is `~/.rig/machine.json`. Its `schema` is `rig.machine/1`. A missing file means the
machine has not said. A file that cannot be parsed is the same. A missing `schema` is still read.
A `schema` that is present and is not the text `rig.machine/1` is ignored, whether it is another
word, blank, or not text, so a newer file is not read as this one. `config_dir` is the exception: see
below.

```json
{ "schema": "rig.machine/1", "role": "personal" }
```

```json
{
  "schema": "rig.machine/1",
  "role": "factory",
  "factory": { "app_id": "6327930", "key_path": "~/.config/labs-factory/private-key.pem" }
}
```

The role this machine acts on is the `machine_role` row in `rig.db` whose `machine_id` is this
database's own id. That file is `~/Library/Application Support/rig/rig.db` on macOS,
`%LOCALAPPDATA%\rig\rig.db` on Windows, and `~/.local/share/rig/rig.db` elsewhere. `LOCALAPPDATA`,
when set, wins on every platform, and `XDG_DATA_HOME` wins after it, so either override moves the file.
`rig factory role personal` or `rig factory role factory` writes that row and no other.
A row for a different `machine_id` can sit in the table so a peer's role can be seen later, and it
is not this machine's role. When this machine has no row yet, the JSON below still applies.

The bot fleet is those rows whose role is `factory`. `rig factory machines` prints them.
`rig factory role factory` records this machine and joins the fleet. `rig factory role personal`
leaves it. A peer's row is shown and never written. Bots run on a factory machine. A personal
machine does not run or sync them. Joining the fleet does not copy another machine's database.

`rig factory tools` records the same developer tool catalog `rig devenv tools` checks, into
`machine_tools` on this machine only. Each row is a catalog id and whether the tool was present.
The write replaces this machine's rows with the catalog it just saw, so a tool that left the catalog
leaves the snapshot. A peer's rows are read and never written. The command then compares this
snapshot with the other factory machines. A factory machine with no tool rows has not reported, and
a tool is called absent only on a machine that has reported. A tool both recorded with a different
present bit differs in what is installed (`install`). A tool only one of them recorded differs in
the catalog (`catalog`), because each report is the whole catalog. When this machine is the only
factory machine, the command says `fleet only-this`: only this machine has reported, which is not a
fleet that lines up. When it is not a factory machine and no factory machine is recorded, the line
is `fleet none`. The command exits 1 when a required tool is missing here or a factory machine that
has reported disagrees.

`role` is `personal` or `factory`, compared ignoring case. `personal` keeps GitHub on the `gh`
login and never mints. `factory` is the software factory, and the only role that mints. Any other
word is `unset`, and it counts: `rig doctor` exits 1, and `rig factory token` and `rig factory gh`
refuse. A machine that has not said is `unset` as well. `rig doctor` prints the role, and when it
is unset it prints this path.

`factory` names the GitHub App. `app_id` is the numeric app id. `key_path` is where the private
key file is. A leading `~` is the home directory. The key itself stays a mode `600` file outside
any checkout and outside `~/.rig/`. The token cache is `tokens/<app-id>-<login>.json` beside that key,
also mode `600`, and the file names the app id. A cache written without an app id is ignored.
Neither file is written into `machine.json`.

`config_dir` names the estate config folder: which repositories there are, whose they are and what policy each follows.
rig ships none of that, so without the folder a command that needs a project list stops and names this setting. The
folder is laid over the checkout's `config/`, which holds only what is the same for any estate. A leading `~` is the home directory, and a relative path is under the code root.
`RIG_CONFIG_DIR` overrides it for one process. A scheduled job does not see a variable set in your shell,
so a machine that always uses the folder sets `config_dir`.

The folder holds these files. A checkout may still have its own copy of any of them, and then the last column applies:

| File | How it is laid over the checkout's |
|---|---|
| `managed-projects.json`, `archived-projects.json` | By name, ignoring case. An entry replaces the checkout's whole entry, and can retire a project or bring one back |
| `estate-scopes.json` | Read instead of the checkout's. Needed whenever there is a folder and the checkout has none, because every org's repos would otherwise be looked for in the wrong place |
| `orca.json` | `repos` only, by name. Any other key is an error, because how agents launch is rig's to decide |
| `repo_policies.json` | Field by field: see [policy config](../repo-governance/policy-config.md#private-config-overlay-config_dir--rig_config_dir) |

A command that needs the folder stops when it does not exist, when a file in it is malformed or
cannot be read, or when `machine.json` itself cannot be read or has another `schema`. It never carries on
without it, because it would then treat every project declared there as unknown. Commands that read no estate configuration
still run.

`rig workspace clean` and `rig workspace sync` delete or rewrite what the project list leaves out, so they
ask for more: every entry in both lists must be readable, and a configured folder must have a
`managed-projects.json`.

On a factory machine, `rig devenv claude`, `rig devenv codex`, `rig devenv opencode`, and `rig devenv agy` add one sentence to the managed block they already write for each harness. Grok reads the Claude file. The estate `AGENTS.md` gets the same sentence. It says this machine manages the bot fleet, and that a bare `gh` command uses the human login in `gh auth`, so GitHub calls go through `rig factory gh --account <login> -- …`. The token is for that one process, is never printed, and is never written into `gh auth`. A personal machine gets the other sentence: it does not run or sync the fleet, and GitHub stays on the `gh` login. An unset role gets neither. Cursor has no global rules file in this set.

`rig factory doctor` reads the role and, on a factory machine, the key. It never opens the key.
`rig factory token --account <login>` mints an installation token and prints whether it was fresh
or minted and when it expires. A token with more than five minutes left is reused and the key
stays closed. `rig factory gh --account <login>` runs `gh` with that token for one process, against
github.com only. `gh auth` is refused before a token is minted. The expiry line goes to stderr, so
`gh`'s own stdout stays intact. A `--` that belongs to `gh` is forwarded. Neither command prints the
token, and neither changes `gh auth`.

`rig devenv --home <other>` writes that home's role into its rules. The operator's `rig.db` and
workspace config stay on the operator's own home.

## When both files say something

`~/.rig/machine.json` wins for a `role` it states, including a word that is not valid. When it
does not state a role, `role` in `~/.workspace/config.json` still applies. The app is the machine
file's `factory` block, or `tools.factory` in the workspace file when the machine file has none.
Write new values in `~/.rig/machine.json`.
