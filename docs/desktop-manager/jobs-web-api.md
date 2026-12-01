# Jobs in rig web

Part of the [jobs guide](jobs.md): the endpoints `rig web` serves for jobs and their runs.

## In `rig web`

`Rig.Web.JobsRoutes` serves four endpoints from the rig web host: three reads and one write.

| Endpoint | Answers |
|:---------|:--------|
| `GET /api/ops/jobs` | every registered job (name, description, cadence as text, triggers, timeout) with its last outcome from `state.json`, or `null` |
| `GET /api/ops/runs?job=<name>&limit=1..1000` | job runs, newest first (default 200), optionally of one job |
| `GET /api/ops/runs/<job>/<run_id>/output` | what that run printed; `output` is `null` when nothing was saved or it has been pruned |
| `POST /api/ops/jobs/run` with `{"job": <name> \| null}` | starts `rig jobs run --trigger tick` detached, for one job (due or not) or every due job, and answers `{"job", "pid"}` at once; 404 for a job the registry lacks |

Runs made before the history existed still appear: a job's last outcome in
`state.json` that the history does not hold is listed with an empty `trace_id`,
and its output is read from its section of the job log. The output endpoint
answers 404 unless the job is in the registry, the run id has the
`<trigger>-<YYYYmmdd-HHMMSS>` shape, and the history or `state.json` records that
run; files are only read from paths the history wrote.
