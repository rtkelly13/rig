// Response shapes of the /api/ops endpoints, mirroring the C# models in Rig.Web
// and Rig.Core. Field names are the wire format.

export interface LastRun {
  started: string;
  seconds: number;
  returncode: number | null;
  trigger: string;
  error: string | null;
  ok: boolean;
}

export interface JobView {
  name: string;
  description: string;
  cadence: string;
  triggers: string[];
  timeout_minutes: number;
  last: LastRun | null;
}

export interface RunView {
  job: string;
  run_id: string;
  started: string;
  seconds: number;
  returncode: number | null;
  trigger: string;
  error: string | null;
  ok: boolean;
  has_output: boolean;
  trace_id: string;
}

export interface RunOutput {
  job: string;
  run_id: string;
  output: string | null;
}

export interface TelemetryStatus {
  source: 'clickhouse' | 'ndjson';
  clickhouse_reachable: boolean;
  detail: string;
}

export interface ExplorerStatus {
  hyperdx_url: string;
  hyperdx_reachable: boolean;
  hyperdx_trace_url: string;
  aspire_url: string;
  aspire_reachable: boolean;
  aspire_trace_url: string;
}

export interface TelemetryView {
  store: TelemetryStatus;
  explorers: ExplorerStatus;
}

export interface TraceView {
  trace_id: string;
  service: string;
  root: string;
  start_ns: number;
  duration_ms: number;
  spans: number;
  errors: number;
}

export interface TraceListView {
  source: 'clickhouse' | 'ndjson';
  note: string;
  traces: TraceView[];
}

export interface Decision {
  kind: string;
  repo: string;
  path: string;
  reason: string;
  size_bytes: number;
  suggested_action: string;
  command: string;
}

export interface DecisionFeed {
  decisions: Decision[];
  written: string;
  note: string;
}

export interface DiskUsage {
  path: string;
  total: number;
  used: number;
  free: number;
}

export interface TrimCandidate {
  worktree: string;
  path: string;
  category: string;
  freeable: number;
  refused: string;
}

export interface TrimScan {
  scanned_at: string;
  candidates: TrimCandidate[];
  scanning: boolean;
  error: string;
}

export interface TrimResult {
  path: string;
  status: string;
  freeable: number;
}

export interface RunStarted {
  job: string | null;
  pid: number;
}

export interface ExploreSourceView {
  id: string;
  name: string;
  url: string;
  machine_url: string | null;
  kind: string;
  cadence: string;
  schedule_cron: string | null;
  timezone: string;
  priority: string;
  max_items: number;
  enabled: boolean;
  is_due: boolean;
  topics: string;
  notes: string;
  last_checked_at: string | null;
  next_check_at: string | null;
  updated_at: string;
}

export interface ExploredUrlView {
  normalized_url: string;
  raw_url: string;
  host: string;
  source_id: string | null;
  recheck_policy: string;
  next_check_at: string | null;
  first_seen_at: string;
  last_seen_at: string;
  visit_count: number;
  etag: string | null;
  content_hash: string | null;
  verdict: string | null;
  note_path: string | null;
  reason: string | null;
  updated_at?: string | null;
}

export interface ExploreSyncStateView {
  peer_url: string | null;
  last_synced_at: string | null;
  last_status: string | null;
  last_error: string | null;
}

export interface ExploreSyncMergeStatsView {
  sources_added: number;
  sources_updated: number;
  sources_tombstoned: number;
  urls_added: number;
  urls_updated: number;
}

export interface ExploreSyncResultView {
  peer_url: string;
  status: string;
  synced_at: string;
  local_stats: ExploreSyncMergeStatsView;
  remote_stats: ExploreSyncMergeStatsView | null;
  error: string | null;
}

export interface ExploreStatsView {
  active_sources: number;
  due_sources: number;
  disabled_sources: number;
  tracked_urls: number;
  due_urls: number;
  next_scheduled_check: string | null;
}

export interface ExploreSnapshotView {
  sources: ExploreSourceView[];
  urls: ExploredUrlView[];
  stats: ExploreStatsView;
  sync: ExploreSyncStateView;
}

export interface ExploreSourcePayload {
  id?: string | null;
  name: string;
  url: string;
  machine_url?: string | null;
  kind: string;
  cadence: string;
  schedule_cron?: string | null;
  timezone?: string | null;
  priority?: string | null;
  max_items?: number | null;
  enabled?: boolean;
  topics?: string | null;
  notes?: string | null;
  reset_due?: boolean;
  create_only?: boolean;
}

export interface ExploreSeedResult {
  added: number;
  skipped: number;
  total: number;
  added_ids: string[];
}

export type ExploreDiscoveryMode = 'explored' | 'vault' | 'url';

export interface ExploreDiscoverRequest {
  mode: ExploreDiscoveryMode;
  vault_path?: string;
  url?: string;
  min_mentions?: number;
  limit?: number;
  probe_feeds?: boolean;
  propose?: boolean;
  max_propose?: number;
  include_platforms?: boolean;
}

export interface ExploreDiscoveryCandidateView {
  host: string;
  display_name: string;
  candidate_url: string;
  kind: string;
  mentions: number;
  score: number;
  topics: string[];
  sample_notes: string[];
  origin: string;
  rationale: string;
  feed_url: string | null;
  feed_detected: boolean;
  http_status: number | null;
  suggested_id?: string | null;
}

export interface ExploreDiscoveryStatsView {
  scanned_items: number;
  candidates_found: number;
  feeds_detected: number;
  proposed_count: number;
  excluded_existing: number;
  excluded_noise: number;
}

export interface ExploreDiscoverResponseView {
  candidates: ExploreDiscoveryCandidateView[];
  proposed_ids: string[];
  stats: ExploreDiscoveryStatsView;
}

export class OpsApiError extends Error {
  constructor(
    readonly status: number,
    message: string,
  ) {
    super(message);
  }
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(path, init);
  if (!response.ok) {
    let message = `${response.status} ${response.statusText}`;
    try {
      const body = (await response.json()) as { error?: string };
      if (body.error) message = body.error;
    } catch {
      /* Not the JSON error envelope; keep the status line. */
    }
    throw new OpsApiError(response.status, message);
  }
  return (await response.json()) as T;
}

const get = <T>(path: string): Promise<T> => request<T>(path);

// The server accepts only same-origin JSON writes, so a form post from another site cannot trigger one.
const post = <T>(path: string, body: unknown): Promise<T> =>
  request<T>(path, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  });

const query = (params: Record<string, string | number | undefined>): string => {
  const search = new URLSearchParams();
  for (const [name, value] of Object.entries(params))
    if (value !== undefined && value !== '') search.set(name, String(value));
  return search.size ? `?${search}` : '';
};

export const opsApi = {
  jobs: () => get<JobView[]>('/api/ops/jobs'),
  runs: (job?: string, limit = 200) => get<RunView[]>(`/api/ops/runs${query({ job, limit })}`),
  startRun: (job: string | null) => post<RunStarted>('/api/ops/jobs/run', { job }),
  runOutput: (job: string, runId: string) =>
    get<RunOutput>(`/api/ops/runs/${encodeURIComponent(job)}/${encodeURIComponent(runId)}/output`),
  telemetry: () => get<TelemetryView>('/api/ops/telemetry/status'),
  traces: (days: number, service?: string) =>
    get<TraceListView>(`/api/ops/telemetry/traces${query({ days, service })}`),
  decisions: () => get<DecisionFeed>('/api/ops/decisions'),
  disk: () => get<DiskUsage>('/api/ops/estate/disk'),
  trim: (refresh: boolean) =>
    get<TrimScan>(`/api/ops/estate/trim${query({ refresh: refresh ? 'true' : undefined })}`),
  applyTrim: (paths: string[]) => post<TrimResult[]>('/api/ops/estate/trim/apply', { paths }),
  explore: (params?: { q?: string; policy?: string; enabled?: string }) =>
    get<ExploreSnapshotView>(`/api/ops/explore${query(params ?? {})}`),
  saveExploreSource: (payload: ExploreSourcePayload) =>
    post<ExploreSourceView>('/api/ops/explore/sources', payload),
  toggleExploreSource: (id: string, enabled: boolean) =>
    post<ExploreSourceView>('/api/ops/explore/sources/toggle', { id, enabled }),
  resetExploreSourceDue: (id: string) =>
    post<ExploreSourceView>('/api/ops/explore/sources/reset-due', { id }),
  deleteExploreSource: (id: string) =>
    post<{ id: string; deleted: boolean }>('/api/ops/explore/sources/delete', { id }),
  seedExploreSources: () => post<ExploreSeedResult>('/api/ops/explore/sources/seed', {}),
  updateExploreUrlPolicy: (payload: {
    normalized_url: string;
    recheck_policy?: string;
    verdict?: string;
    reason?: string;
  }) => post<ExploredUrlView>('/api/ops/explore/urls/policy', payload),
  saveExploreSyncPeer: (peerUrl: string | null) =>
    post<ExploreSyncStateView>('/api/ops/explore/sync/peer', { peer_url: peerUrl }),
  runExploreSync: (peerUrl?: string | null) =>
    post<ExploreSyncResultView>('/api/ops/explore/sync/run', peerUrl ? { peer_url: peerUrl } : {}),
  discoverExploreSources: (payload: ExploreDiscoverRequest) =>
    post<ExploreDiscoverResponseView>('/api/ops/explore/discover', payload),
};

export interface TraceLinks {
  primary: string;
  hyperdx: string;
  aspire: string;
}

// The server hands out URL templates, so only the browser combines a trace id with an explorer.
// HyperDX is preferred because it keeps history; Aspire is offered only while it answers, since it holds live data only.
export function traceLinks(explorers: ExplorerStatus | undefined, traceId: string): TraceLinks {
  if (!explorers || !traceId) return { primary: '', hyperdx: '', aspire: '' };
  const fill = (template: string) => template.replaceAll('{trace_id}', encodeURIComponent(traceId));
  const hyperdx = explorers.hyperdx_trace_url ? fill(explorers.hyperdx_trace_url) : '';
  const aspire =
    explorers.aspire_trace_url && explorers.aspire_reachable ? fill(explorers.aspire_trace_url) : '';
  const primary = explorers.hyperdx_reachable && hyperdx ? hyperdx : aspire || hyperdx;
  return { primary, hyperdx, aspire };
}

export interface AttentionItem {
  kind: 'job-failed' | 'decision';
  title: string;
  detail: string;
  job: string;
  runId: string;
  command: string;
}

// What needs a person: every job whose last run failed, then every open decision.
export function attentionItems(
  jobs: JobView[],
  runs: RunView[],
  feed: DecisionFeed,
): AttentionItem[] {
  const latest = new Map<string, RunView>();
  for (const run of runs) if (!latest.has(run.job)) latest.set(run.job, run);
  const failed = jobs.flatMap((job): AttentionItem[] =>
    job.last && !job.last.ok
      ? [
          {
            kind: 'job-failed',
            title: `${job.name} failed`,
            detail:
              job.last.error ?? `exit ${job.last.returncode ?? '?'} on the ${job.last.trigger} run`,
            job: job.name,
            runId: latest.get(job.name)?.run_id ?? '',
            command: '',
          },
        ]
      : [],
  );
  const decisions = feed.decisions.map(
    (decision): AttentionItem => ({
      kind: 'decision',
      title: `${decision.kind}: ${decision.repo}`,
      detail: `${decision.reason} (${decision.path})`,
      job: '',
      runId: '',
      command: decision.command,
    }),
  );
  return [...failed, ...decisions];
}
