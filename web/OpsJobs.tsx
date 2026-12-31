import {
  Button,
  CodeBlock,
  DataTable,
  EmptyState,
  Select,
  Spinner,
  ToastProvider,
  usePolledResource,
  useToast,
} from '@rtkelly-labs/design-system';
import { useEffect, useState } from 'react';
import { opsApi, traceLinks, type JobView, type LastRun, type RunOutput, type RunView } from './opsApi';
import { ago, seconds, when } from './opsFormat';
import {
  OpsPage,
  Outcome,
  outcomeLabel,
  PageActions,
  PageState,
  PanelState,
  Toolbar,
  TraceLinkButtons,
} from './OpsCommon';
import { ItemGroup, ItemList, ItemRow } from './ItemList';
import { navigate, updateQuery } from './router';
import type { Route } from './router';

export function runsUrl(job = '', runId = ''): string {
  const query = new URLSearchParams();
  if (job) query.set('job', job);
  if (runId) query.set('run', runId);
  return `/ops/runs${query.size ? `?${query}` : ''}`;
}

// The "run every due job" request, as opposed to one named job.
const DUE = '';

export function OpsJobs() {
  return (
    <ToastProvider>
      <JobsPage />
    </ToastProvider>
  );
}

// The runs only say which output a failure left, so the page stands without them. They are asked for by job: the newest
// runs of all jobs are mostly the frequent ones, and a daily job's failure drops off the end within hours.
async function loadJobs() {
  const jobs = await opsApi.jobs();
  const runs = await Promise.all(
    jobs
      .filter((job) => job.last && !job.last.ok)
      .map((job) => opsApi.runs(job.name, 1).catch((): RunView[] => [])),
  );
  return { jobs, runs: runs.flat() };
}

function JobsPage() {
  const state = usePolledResource(loadJobs);
  const toast = useToast();
  // A run starts in the background, so a button waits only for the server to accept it.
  const [starting, setStarting] = useState<string | null>(null);

  const start = (job: string) => {
    setStarting(job);
    opsApi
      .startRun(job === DUE ? null : job)
      .then(() =>
        toast.show({
          title: job === DUE ? 'Started a run of the due jobs' : `Started ${job}`,
          description:
            'It shows in Runs when it finishes. If a scheduled run is in progress, this one skips.',
          intent: 'success',
          action: { label: 'VIEW RUNS', onClick: () => navigate(runsUrl(job)) },
        }),
      )
      .catch((reason: unknown) =>
        toast.show({
          title: 'Could not start the run',
          description: reason instanceof Error ? reason.message : String(reason),
          intent: 'danger',
        }),
      )
      .finally(() => setStarting(null));
  };

  return (
    <OpsPage
      title="Jobs"
      actions={
        <PageActions onRefresh={state.reload} loading={state.loading} updatedAt={state.updatedAt}>
          <Button size="sm" onClick={() => start(DUE)} disabled={starting !== null}>
            Run due jobs
          </Button>
        </PageActions>
      }
    >
      <PanelState state={state}>
        {({ jobs, runs }) => {
          const failing = jobs.filter((job) => job.last && !job.last.ok);
          const waiting = jobs.filter((job) => !job.last);
          const passing = jobs.filter((job) => job.last?.ok);
          const row = (job: JobView) => (
            <JobRow
              key={job.name}
              job={job}
              run={runs.find((run) => run.job === job.name)}
              onRun={() => start(job.name)}
              disabled={starting !== null}
            />
          );
          if (!jobs.length)
            return <EmptyState title="No jobs" description="The coordinator has no jobs on this machine." />;
          return (
            <div className="flex max-w-7xl flex-col gap-8">
              <PageState {...jobsState(jobs.length, failing.length, waiting.length)} />
              <ItemList>
                {failing.length ? (
                  <ItemGroup title="Failing" count={failing.length}>
                    {failing.map(row)}
                  </ItemGroup>
                ) : null}
                {waiting.length ? (
                  <ItemGroup title="Not run yet" count={waiting.length}>
                    {waiting.map(row)}
                  </ItemGroup>
                ) : null}
                {passing.length ? (
                  <ItemGroup title="Passing" count={passing.length}>
                    {passing.map(row)}
                  </ItemGroup>
                ) : null}
              </ItemList>
            </div>
          );
        }}
      </PanelState>
    </OpsPage>
  );
}

const plural = (count: number) => `${count} ${count === 1 ? 'job' : 'jobs'}`;

function jobsState(total: number, failing: number, waiting: number) {
  const passing = total - failing - waiting;
  const rest = [
    passing ? `${passing} passed on ${passing === 1 ? 'its' : 'their'} last run` : '',
    waiting ? `${waiting} ${waiting === 1 ? 'has' : 'have'} not run yet` : '',
  ]
    .filter(Boolean)
    .join(', ');
  if (failing)
    return {
      tone: 'danger' as const,
      headline: `${failing} of ${plural(total)} ${failing === 1 ? 'is' : 'are'} failing`,
      children: rest ? `${rest}.` : undefined,
    };
  if (waiting)
    return { tone: 'quiet' as const, headline: 'No job is failing', children: `${rest}.` };
  return { tone: 'success' as const, headline: total === 1 ? 'The job is passing' : `All ${plural(total)} are passing` };
}

const sentence = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

function failure(last: LastRun): string {
  if (last.error) return sentence(last.error);
  return last.returncode === null ? 'Failed' : `Exited with code ${last.returncode}`;
}

function JobRow({
  job,
  run,
  onRun,
  disabled,
}: {
  job: JobView;
  /** The newest recorded run of a job that failed. */
  run: RunView | undefined;
  onRun: () => void;
  disabled: boolean;
}) {
  const { last } = job;
  const failed = last !== null && !last.ok;
  return (
    <ItemRow
      name={
        <button className="job-name" onClick={() => navigate(runsUrl(job.name))}>
          {job.name}
        </button>
      }
      state={failed ? { tone: 'danger', label: failure(last) } : undefined}
      about={job.description}
      facts={[
        `${sentence(job.cadence)} (${job.triggers.join(', ')})`,
        last ? `${ago(last.started)}, took ${seconds(last.seconds)}` : null,
      ]}
      actions={
        <>
          {failed ? (
            <Button size="sm" onClick={() => navigate(runsUrl(job.name, run?.has_output ? run.run_id : ''))}>
              {run?.has_output ? 'Open output' : 'Open its runs'}
            </Button>
          ) : null}
          <Button
            size="sm"
            className={failed ? undefined : 'plain-button'}
            aria-label={`Run ${job.name} now`}
            onClick={onRun}
            disabled={disabled}
          >
            Run now
          </Button>
        </>
      }
    />
  );
}

const ALL = '*';

export function OpsRuns({ route }: { route: Route }) {
  const job = route.query.get('job') ?? '';
  const runId = route.query.get('run') ?? '';
  const jobs = usePolledResource(opsApi.jobs, { intervalMs: 0 });
  const telemetry = usePolledResource(opsApi.telemetry, { intervalMs: 60_000 });
  const runs = usePolledResource(() => opsApi.runs(job || undefined), {
    intervalMs: 30_000,
    key: job,
  });
  const options = [
    { label: 'All jobs', value: ALL },
    ...(jobs.data ?? []).map((j) => ({ label: j.name, value: j.name })),
  ];
  const explorers = telemetry.data?.explorers;

  return (
    <OpsPage title="Runs" lede="Every recorded job run, with its output and its trace.">
      <Toolbar onRefresh={runs.reload} loading={runs.loading}>
        <div className="w-64">
          <Select
            label="Job"
            options={options}
            value={job || ALL}
            onValueChange={(next) => navigate(runsUrl(next === ALL ? '' : next))}
          />
        </div>
      </Toolbar>
      {job && runId ? (
        <RunOutputView job={job} runId={runId} onClose={() => updateQuery('run', '')} />
      ) : null}
      <PanelState state={runs}>
        {(data) =>
          data.length === 0 ? (
            <EmptyState
              title="No runs recorded yet"
              description="The coordinator records every job run from its next tick on."
            />
          ) : (
            <DataTable<RunView>
              caption="Job runs, newest first"
              data={data}
              pageSize={25}
              keyExtractor={(run) => `${run.job}/${run.run_id}`}
              columns={[
                { header: 'Started', accessor: (run) => when(run.started), rowHeader: true },
                { header: 'Job', accessor: (run) => <span className="font-mono">{run.job}</span> },
                { header: 'Trigger', accessor: 'trigger' },
                {
                  header: 'Outcome',
                  accessor: (run) => <Outcome ok={run.ok} label={outcomeLabel(run)} />,
                },
                { header: 'Took', accessor: (run) => seconds(run.seconds) },
                {
                  header: 'Output',
                  accessor: (run) =>
                    run.has_output ? (
                      <Button size="sm" onClick={() => navigate(runsUrl(job || run.job, run.run_id))}>
                        View
                      </Button>
                    ) : (
                      <span className="text-content-muted">{run.error ?? 'none'}</span>
                    ),
                },
                {
                  header: 'Trace',
                  accessor: (run) => <TraceLinkButtons links={traceLinks(explorers, run.trace_id)} />,
                },
              ]}
            />
          )
        }
      </PanelState>
    </OpsPage>
  );
}

function RunOutputView({ job, runId, onClose }: { job: string; runId: string; onClose: () => void }) {
  const [output, setOutput] = useState<RunOutput>();
  const [error, setError] = useState<string>();

  useEffect(() => {
    let live = true;
    setOutput(undefined);
    setError(undefined);
    opsApi
      .runOutput(job, runId)
      .then((value) => live && setOutput(value))
      .catch(
        (reason: unknown) => live && setError(reason instanceof Error ? reason.message : String(reason)),
      );
    return () => {
      live = false;
    };
  }, [job, runId]);

  const title = `${job} · ${runId}`;
  return (
    <div className="flex flex-col gap-2" aria-label="Run output">
      <div className="flex items-center gap-3">
        <span className="font-mono text-content-secondary">{title}</span>
        <span className="grow" />
        <Button size="sm" onClick={onClose}>
          Close
        </Button>
      </div>
      {error ? (
        <span role="alert" className="text-intent-danger">
          {error}
        </span>
      ) : null}
      {output === undefined && !error ? <Spinner label="Loading output" /> : null}
      {output ? (
        <CodeBlock title={title} copyable className="max-h-128 overflow-auto">
          {output.output ?? 'This run saved no output, or it has since been pruned.'}
        </CodeBlock>
      ) : null}
    </div>
  );
}
