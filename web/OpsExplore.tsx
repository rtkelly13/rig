import {
  AlertDialog,
  Badge,
  Button,
  Card,
  DataTable,
  EmptyState,
  Input,
  Select,
  StatCard,
  ToastProvider,
  usePolledResource,
  useToast,
} from '@rtkelly-labs/design-system';
import { useEffect, useMemo, useState } from 'react';
import {
  opsApi,
  type ExploreDiscoveryCandidateView,
  type ExploreDiscoveryMode,
  type ExploreDiscoveryStatsView,
  type ExploredUrlView,
  type ExploreSourcePayload,
  type ExploreSourceView,
} from './opsApi';
import { ago, when } from './opsFormat';
import { OpsPage, PanelState, Toolbar } from './OpsCommon';

type SourceFilter = 'all' | 'active' | 'disabled' | 'due';

const KIND_OPTIONS = [
  { value: 'feed', label: 'Feed' },
  { value: 'releases', label: 'Releases' },
  { value: 'changelog', label: 'Changelog' },
  { value: 'blog', label: 'Blog' },
  { value: 'docs', label: 'Docs' },
];

const CADENCE_OPTIONS = [
  { value: 'hourly', label: 'Hourly' },
  { value: 'every-6h', label: 'Every 6 hours' },
  { value: 'daily', label: 'Daily' },
  { value: 'weekdays', label: 'Weekdays (Mon–Fri)' },
  { value: 'weekly', label: 'Weekly' },
  { value: 'monthly', label: 'Monthly' },
  { value: 'manual', label: 'Manual only' },
];

const PRIORITY_OPTIONS = [
  { value: 'high', label: 'High' },
  { value: 'normal', label: 'Normal' },
  { value: 'low', label: 'Low' },
];

const POLICY_OPTIONS = [
  { value: 'once', label: 'Once' },
  { value: 'daily', label: 'Daily' },
  { value: 'weekly', label: 'Weekly' },
  { value: 'monthly', label: 'Monthly' },
  { value: 'always', label: 'Always' },
];

const POLICY_FILTER_OPTIONS = [{ value: 'all', label: 'All policies' }, ...POLICY_OPTIONS];

const DISCOVER_MODE_OPTIONS = [
  { value: 'explored', label: 'Explored URLs' },
  { value: 'vault', label: 'Vault folder' },
  { value: 'url', label: 'Blogroll URL' },
];

interface SourceFormState {
  id: string;
  name: string;
  url: string;
  machine_url: string;
  kind: string;
  cadence: string;
  schedule_cron: string;
  timezone: string;
  priority: string;
  max_items: string;
  topics: string;
  notes: string;
  enabled: boolean;
}

const EMPTY_FORM: SourceFormState = {
  id: '',
  name: '',
  url: '',
  machine_url: '',
  kind: 'blog',
  cadence: 'weekly',
  schedule_cron: '',
  timezone: 'Europe/London',
  priority: 'normal',
  max_items: '10',
  topics: '',
  notes: '',
  enabled: true,
};

function formFromSource(source: ExploreSourceView): SourceFormState {
  return {
    id: source.id,
    name: source.name,
    url: source.url,
    machine_url: source.machine_url ?? '',
    kind: source.kind,
    cadence: source.cadence,
    schedule_cron: source.schedule_cron ?? '',
    timezone: source.timezone || 'Europe/London',
    priority: source.priority || 'normal',
    max_items: String(source.max_items || 10),
    topics: source.topics,
    notes: source.notes,
    enabled: source.enabled,
  };
}

export function OpsExplore() {
  return (
    <ToastProvider>
      <ExplorePage />
    </ToastProvider>
  );
}

function ExplorePage() {
  const toast = useToast();
  const [sourceFilter, setSourceFilter] = useState<SourceFilter>('all');
  const [urlQuery, setUrlQuery] = useState('');
  const [policyFilter, setPolicyFilter] = useState('all');
  const [formOpen, setFormOpen] = useState(false);
  const [editingId, setEditingId] = useState<string | null>(null);
  const [form, setForm] = useState<SourceFormState>(EMPTY_FORM);
  const [busy, setBusy] = useState<string | null>(null);
  const [pendingDelete, setPendingDelete] = useState<ExploreSourceView | null>(null);
  const [peerInput, setPeerInput] = useState('');
  const [peerDirty, setPeerDirty] = useState(false);
  const [discoverOpen, setDiscoverOpen] = useState(false);
  const [discoverMode, setDiscoverMode] = useState<ExploreDiscoveryMode>('explored');
  const [discoverVaultPath, setDiscoverVaultPath] = useState('');
  const [discoverUrl, setDiscoverUrl] = useState('');
  const [discoverProbeFeeds, setDiscoverProbeFeeds] = useState(true);
  const [discoveredCandidates, setDiscoveredCandidates] = useState<ExploreDiscoveryCandidateView[]>(
    [],
  );
  const [discoverStats, setDiscoverStats] = useState<ExploreDiscoveryStatsView | null>(null);
  const [hasDiscovered, setHasDiscovered] = useState(false);

  const state = usePolledResource(
    () =>
      opsApi.explore({
        q: urlQuery.trim() || undefined,
        policy: policyFilter === 'all' ? undefined : policyFilter,
      }),
    { intervalMs: 30_000, key: `${urlQuery}|${policyFilter}` },
  );

  const savedPeerUrl = state.data?.sync?.peer_url ?? '';
  useEffect(() => {
    if (!peerDirty) {
      setPeerInput(savedPeerUrl);
    }
  }, [savedPeerUrl, peerDirty]);

  const sources = state.data?.sources ?? [];
  const visibleSources = useMemo(
    () =>
      sources.filter((source) => {
        if (sourceFilter === 'active') return source.enabled;
        if (sourceFilter === 'disabled') return !source.enabled;
        if (sourceFilter === 'due') return source.is_due;
        return true;
      }),
    [sources, sourceFilter],
  );

  const openAdd = () => {
    setEditingId(null);
    setForm(EMPTY_FORM);
    setFormOpen(true);
  };

  const openEdit = (source: ExploreSourceView) => {
    setEditingId(source.id);
    setForm(formFromSource(source));
    setFormOpen(true);
  };

  const closeForm = () => {
    setFormOpen(false);
    setEditingId(null);
    setForm(EMPTY_FORM);
  };

  const handleSave = () => {
    const parsedMax = Number.parseInt(form.max_items, 10);
    if (Number.isNaN(parsedMax) || parsedMax < 1 || parsedMax > 500) {
      toast.show({
        title: 'Invalid max items',
        description: 'Max items must be a whole number between 1 and 500.',
        intent: 'danger',
      });
      return;
    }

    const payload: ExploreSourcePayload = {
      id: editingId ?? (form.id.trim() || null),
      name: form.name.trim(),
      url: form.url.trim(),
      machine_url: form.machine_url.trim() || null,
      kind: form.kind,
      cadence: form.cadence,
      schedule_cron: form.schedule_cron.trim() || null,
      timezone: form.timezone.trim() || 'Europe/London',
      priority: form.priority,
      max_items: parsedMax,
      enabled: form.enabled,
      topics: form.topics.trim(),
      notes: form.notes.trim(),
    };

    setBusy('save');
    opsApi
      .saveExploreSource(payload)
      .then((saved) => {
        toast.show({
          title: editingId ? `Updated ${saved.name}` : `Added ${saved.name}`,
          description: saved.schedule_cron
            ? `Schedule: ${saved.schedule_cron} (${saved.timezone})`
            : `Cadence: ${saved.cadence}`,
          intent: 'success',
        });
        closeForm();
        state.reload();
      })
      .catch((reason: unknown) =>
        toast.show({
          title: 'Could not save website',
          description: reason instanceof Error ? reason.message : String(reason),
          intent: 'danger',
        }),
      )
      .finally(() => setBusy(null));
  };

  const handleToggle = (source: ExploreSourceView) => {
    setBusy(`toggle:${source.id}`);
    opsApi
      .toggleExploreSource(source.id, !source.enabled)
      .then((updated) => {
        toast.show({
          title: updated.enabled ? `Activated ${updated.name}` : `Deactivated ${updated.name}`,
          intent: 'success',
        });
        state.reload();
      })
      .catch((reason: unknown) =>
        toast.show({
          title: 'Could not update source state',
          description: reason instanceof Error ? reason.message : String(reason),
          intent: 'danger',
        }),
      )
      .finally(() => setBusy(null));
  };

  const handleResetDue = (source: ExploreSourceView) => {
    setBusy(`due:${source.id}`);
    opsApi
      .resetExploreSourceDue(source.id)
      .then((updated) => {
        toast.show({
          title: `${updated.name} marked due now`,
          description: 'The next exploration run will check this source immediately.',
          intent: 'success',
        });
        state.reload();
      })
      .catch((reason: unknown) =>
        toast.show({
          title: 'Could not reset due status',
          description: reason instanceof Error ? reason.message : String(reason),
          intent: 'danger',
        }),
      )
      .finally(() => setBusy(null));
  };

  const handleDelete = () => {
    if (!pendingDelete) return;
    const target = pendingDelete;
    setPendingDelete(null);
    setBusy(`delete:${target.id}`);
    opsApi
      .deleteExploreSource(target.id)
      .then(() => {
        toast.show({
          title: `Removed ${target.name}`,
          intent: 'success',
        });
        if (editingId === target.id) closeForm();
        state.reload();
      })
      .catch((reason: unknown) =>
        toast.show({
          title: 'Could not delete website',
          description: reason instanceof Error ? reason.message : String(reason),
          intent: 'danger',
        }),
      )
      .finally(() => setBusy(null));
  };

  const handleSeed = () => {
    setBusy('seed');
    opsApi
      .seedExploreSources()
      .then((result) => {
        toast.show({
          title: `Seeded ${result.added} default website(s)`,
          description: `${result.skipped} existing source(s) preserved untouched.`,
          intent: 'success',
        });
        state.reload();
      })
      .catch((reason: unknown) =>
        toast.show({
          title: 'Seed failed',
          description: reason instanceof Error ? reason.message : String(reason),
          intent: 'danger',
        }),
      )
      .finally(() => setBusy(null));
  };

  const handlePolicyChange = (item: ExploredUrlView, nextPolicy: string) => {
    setBusy(`policy:${item.normalized_url}`);
    opsApi
      .updateExploreUrlPolicy({
        normalized_url: item.normalized_url,
        recheck_policy: nextPolicy,
      })
      .then((updated) => {
        toast.show({
          title: `Updated recheck policy to ${updated.recheck_policy}`,
          description: updated.normalized_url,
          intent: 'success',
        });
        state.reload();
      })
      .catch((reason: unknown) =>
        toast.show({
          title: 'Could not update URL policy',
          description: reason instanceof Error ? reason.message : String(reason),
          intent: 'danger',
        }),
      )
      .finally(() => setBusy(null));
  };

  const handleSavePeer = () => {
    const trimmed = peerInput.trim();
    if (!trimmed) return;
    setBusy('sync:peer');
    opsApi
      .saveExploreSyncPeer(trimmed)
      .then((saved) => {
        setPeerDirty(false);
        setPeerInput(saved.peer_url ?? '');
        toast.show({
          title: 'Saved sync peer',
          description: saved.peer_url ?? undefined,
          intent: 'success',
        });
        state.reload();
      })
      .catch((reason: unknown) =>
        toast.show({
          title: 'Could not save sync peer',
          description: reason instanceof Error ? reason.message : String(reason),
          intent: 'danger',
        }),
      )
      .finally(() => setBusy(null));
  };

  const handleClearPeer = () => {
    setBusy('sync:clear');
    opsApi
      .saveExploreSyncPeer(null)
      .then(() => {
        setPeerDirty(false);
        setPeerInput('');
        toast.show({
          title: 'Cleared sync peer',
          intent: 'success',
        });
        state.reload();
      })
      .catch((reason: unknown) =>
        toast.show({
          title: 'Could not clear sync peer',
          description: reason instanceof Error ? reason.message : String(reason),
          intent: 'danger',
        }),
      )
      .finally(() => setBusy(null));
  };

  const handleSyncNow = () => {
    const override = peerDirty && peerInput.trim() ? peerInput.trim() : undefined;
    setBusy('sync:run');
    opsApi
      .runExploreSync(override)
      .then((result) => {
        if (result.status === 'ok') {
          const local = result.local_stats;
          const localChanges =
            local.sources_added +
            local.sources_updated +
            local.sources_tombstoned +
            local.urls_added +
            local.urls_updated;
          toast.show({
            title: `Synced with ${result.peer_url}`,
            description:
              localChanges > 0
                ? `Merged +${local.sources_added}/~${local.sources_updated}/-${local.sources_tombstoned} sources, +${local.urls_added}/~${local.urls_updated} URLs.`
                : 'Already up to date.',
            intent: 'success',
          });
        } else {
          toast.show({
            title: 'Sync failed',
            description: result.error ?? `Could not sync with ${result.peer_url}`,
            intent: 'danger',
          });
        }
        state.reload();
      })
      .catch((reason: unknown) =>
        toast.show({
          title: 'Sync failed',
          description: reason instanceof Error ? reason.message : String(reason),
          intent: 'danger',
        }),
      )
      .finally(() => setBusy(null));
  };

  const handleDiscover = () => {
    setBusy('discover');
    opsApi
      .discoverExploreSources({
        mode: discoverMode,
        vault_path: discoverMode === 'vault' ? discoverVaultPath.trim() : undefined,
        url: discoverMode === 'url' ? discoverUrl.trim() : undefined,
        probe_feeds: discoverProbeFeeds,
      })
      .then((result) => {
        setDiscoveredCandidates(result.candidates);
        setDiscoverStats(result.stats);
        setHasDiscovered(true);
        toast.show({
          title: `Discovered ${result.candidates.length} candidate(s)`,
          description:
            result.stats.feeds_detected > 0
              ? `${result.stats.feeds_detected} RSS/Atom feed(s) detected.`
              : `Scanned ${result.stats.scanned_items} item(s).`,
          intent: 'success',
        });
      })
      .catch((reason: unknown) =>
        toast.show({
          title: 'Discovery failed',
          description: reason instanceof Error ? reason.message : String(reason),
          intent: 'danger',
        }),
      )
      .finally(() => setBusy(null));
  };

  const handleAddCandidate = (candidate: ExploreDiscoveryCandidateView, enabled: boolean) => {
    const normalizeExactUrl = (raw: string | null | undefined): string | null => {
      if (!raw || !raw.trim()) return null;
      try {
        const parsed = new URL(raw.trim());
        const path = parsed.pathname === '/' ? '' : parsed.pathname.replace(/\/+$/, '');
        return `${parsed.protocol.toLowerCase()}//${parsed.host.toLowerCase()}${path}${parsed.search}`;
      } catch {
        return raw.trim();
      }
    };
    const candidateFeed = normalizeExactUrl(candidate.feed_url);
    const duplicate = candidateFeed
      ? sources.find(
          (source) =>
            normalizeExactUrl(source.url) === candidateFeed ||
            normalizeExactUrl(source.machine_url) === candidateFeed,
        )
      : undefined;
    if (duplicate) {
      toast.show({
        title: `Feed already tracked by ${duplicate.name}`,
        description: candidate.feed_url ?? candidate.candidate_url,
        intent: 'danger',
      });
      return;
    }

    setBusy(`discover-add:${candidate.host}`);
    const fallbackId = candidate.host
      .trim()
      .toLowerCase()
      .replaceAll('.', '_')
      .replace(/[^a-z0-9_-]+/g, '-')
      .replace(/^[-_]+|[-_]+$/g, '')
      .slice(0, 100);
    const payload: ExploreSourcePayload = {
      id: candidate.suggested_id || fallbackId || null,
      name: candidate.display_name || candidate.host,
      url: candidate.candidate_url,
      machine_url: candidate.feed_url ?? null,
      kind: candidate.feed_detected && candidate.feed_url ? 'feed' : 'blog',
      cadence: 'weekly',
      priority: 'normal',
      enabled,
      topics: candidate.topics.join(','),
      notes: candidate.rationale,
      create_only: true,
    };
    opsApi
      .saveExploreSource(payload)
      .then((saved) => {
        setDiscoveredCandidates((current) =>
          current.filter((item) => item.host !== candidate.host),
        );
        toast.show({
          title: enabled ? `Added ${saved.name} (active)` : `Added ${saved.name} (paused)`,
          description: saved.url,
          intent: 'success',
        });
        state.reload();
      })
      .catch((reason: unknown) =>
        toast.show({
          title: `Could not add ${candidate.display_name || candidate.host}`,
          description: reason instanceof Error ? reason.message : String(reason),
          intent: 'danger',
        }),
      )
      .finally(() => setBusy(null));
  };

  return (
    <OpsPage
      title="Explore"
      lede="Configure online exploration websites, per-source schedules, and indexed visited-URL recheck policies."
    >
      <PanelState state={state}>
        {(snapshot) => (
          <div className="flex flex-col gap-6">
            <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-5">
              <StatCard
                title="Active sources"
                value={String(snapshot.stats.active_sources)}
                subtitle="enabled websites"
                accent="primary"
              />
              <StatCard
                title="Due now"
                value={String(snapshot.stats.due_sources)}
                subtitle="ready for next run"
                accent={snapshot.stats.due_sources > 0 ? 'warning' : 'success'}
              />
              <StatCard
                title="Paused"
                value={String(snapshot.stats.disabled_sources)}
                subtitle="deactivated sources"
                accent="quiet"
              />
              <StatCard
                title="Tracked URLs"
                value={String(snapshot.stats.tracked_urls)}
                subtitle={`${snapshot.stats.due_urls} due for recheck`}
                accent="secondary"
              />
              <StatCard
                title="Next scheduled"
                value={
                  snapshot.stats.next_scheduled_check
                    ? when(snapshot.stats.next_scheduled_check)
                    : '—'
                }
                subtitle="earliest upcoming check"
                accent="quiet"
              />
            </div>

            <Card className="p-4">
              <div className="flex flex-wrap items-end gap-3">
                <div className="min-w-64 grow">
                  <Input
                    label="Sync peer"
                    placeholder="http://dev-linux:8090"
                    value={peerInput}
                    onChange={(event) => {
                      setPeerInput(event.target.value);
                      setPeerDirty(true);
                    }}
                  />
                </div>
                <Button
                  size="sm"
                  variant="secondary"
                  onClick={handleSavePeer}
                  disabled={busy !== null || !peerInput.trim()}
                >
                  Save peer
                </Button>
                {snapshot.sync?.peer_url ? (
                  <Button
                    size="sm"
                    variant="tertiary"
                    onClick={handleClearPeer}
                    disabled={busy !== null}
                  >
                    Clear
                  </Button>
                ) : null}
                <Button
                  size="sm"
                  variant="primary"
                  onClick={handleSyncNow}
                  disabled={busy !== null || (!peerInput.trim() && !snapshot.sync?.peer_url)}
                >
                  Sync now
                </Button>
              </div>
              <div className="mt-2 flex flex-wrap items-center gap-2 text-caption text-content-muted">
                <Badge
                  accent={
                    snapshot.sync?.last_status === 'ok'
                      ? 'success'
                      : snapshot.sync?.last_status === 'error'
                        ? 'danger'
                        : 'quiet'
                  }
                >
                  {snapshot.sync?.last_status === 'ok'
                    ? 'Synced'
                    : snapshot.sync?.last_status === 'error'
                      ? 'Sync failed'
                      : snapshot.sync?.peer_url
                        ? 'Configured'
                        : 'No peer'}
                </Badge>
                {snapshot.sync?.last_synced_at ? (
                  <span>Last synced {ago(snapshot.sync.last_synced_at)}</span>
                ) : snapshot.sync?.peer_url ? (
                  <span>Not synced yet</span>
                ) : (
                  <span>Configure a Tailscale rig-web peer URL for bidirectional sync.</span>
                )}
                {snapshot.sync?.last_error ? (
                  <span className="font-mono">{snapshot.sync.last_error}</span>
                ) : null}
              </div>
            </Card>

            <div className="flex flex-col gap-4">
              <Toolbar onRefresh={state.reload} loading={state.loading}>
                <div className="flex flex-wrap gap-2" role="group" aria-label="Filter websites">
                  {(
                    [
                      ['all', `All (${sources.length})`],
                      ['active', `Active (${snapshot.stats.active_sources})`],
                      ['due', `Due now (${snapshot.stats.due_sources})`],
                      ['disabled', `Paused / Proposed (${snapshot.stats.disabled_sources})`],
                    ] as [SourceFilter, string][]
                  ).map(([key, label]) => (
                    <Button
                      key={key}
                      size="sm"
                      variant={sourceFilter === key ? 'primary' : 'tertiary'}
                      onClick={() => setSourceFilter(key)}
                    >
                      {label}
                    </Button>
                  ))}
                </div>
                <Button
                  size="sm"
                  variant={discoverOpen ? 'primary' : 'secondary'}
                  onClick={() => setDiscoverOpen((open) => !open)}
                  disabled={busy !== null}
                >
                  Discover sources
                </Button>
                <Button size="sm" variant="primary" onClick={openAdd} disabled={busy !== null}>
                  Add website
                </Button>
                <Button size="sm" variant="secondary" onClick={handleSeed} disabled={busy !== null}>
                  Seed defaults
                </Button>
              </Toolbar>

              {discoverOpen ? (
                <Card className="p-4">
                  <div className="mb-3 flex items-center justify-between gap-3">
                    <div>
                      <h2 className="text-lg font-semibold">Discover sources</h2>
                      <p className="text-caption text-content-muted">
                        Mine explored URLs, an Obsidian vault folder, or a blogroll page for new
                        sources. Existing and tombstoned sources are excluded automatically.
                      </p>
                    </div>
                    <Button size="sm" variant="tertiary" onClick={() => setDiscoverOpen(false)}>
                      Hide
                    </Button>
                  </div>
                  <div className="flex flex-wrap items-end gap-3">
                    <div className="w-48">
                      <Select
                        label="Discovery mode"
                        options={DISCOVER_MODE_OPTIONS}
                        value={discoverMode}
                        onValueChange={(value) => setDiscoverMode(value as ExploreDiscoveryMode)}
                      />
                    </div>
                    {discoverMode === 'vault' ? (
                      <div className="min-w-64 grow">
                        <Input
                          label="Vault folder path"
                          placeholder="/path/to/obsidian-vault"
                          value={discoverVaultPath}
                          onChange={(event) => setDiscoverVaultPath(event.target.value)}
                        />
                      </div>
                    ) : null}
                    {discoverMode === 'url' ? (
                      <div className="min-w-64 grow">
                        <Input
                          label="Blogroll URL"
                          placeholder="https://example.com/blogroll"
                          value={discoverUrl}
                          onChange={(event) => setDiscoverUrl(event.target.value)}
                        />
                      </div>
                    ) : null}
                    <label className="flex items-center gap-2 self-end pb-2 text-sm">
                      <input
                        type="checkbox"
                        checked={discoverProbeFeeds}
                        onChange={(event) => setDiscoverProbeFeeds(event.target.checked)}
                      />
                      Probe RSS feeds
                    </label>
                    <Button
                      size="sm"
                      variant="primary"
                      onClick={handleDiscover}
                      disabled={
                        busy !== null ||
                        (discoverMode === 'vault' && !discoverVaultPath.trim()) ||
                        (discoverMode === 'url' && !discoverUrl.trim())
                      }
                    >
                      {busy === 'discover' ? 'Discovering…' : 'Discover'}
                    </Button>
                  </div>

                  {hasDiscovered ? (
                    <div className="mt-4 flex flex-col gap-3">
                      {discoverStats ? (
                        <div className="flex flex-wrap items-center gap-2 text-caption text-content-muted">
                          <Badge accent="secondary">
                            {discoveredCandidates.length} candidate(s)
                          </Badge>
                          <span>Scanned {discoverStats.scanned_items} item(s)</span>
                          {discoverStats.feeds_detected > 0 ? (
                            <span>· {discoverStats.feeds_detected} feed(s) detected</span>
                          ) : null}
                          {discoverStats.excluded_existing > 0 ? (
                            <span>· {discoverStats.excluded_existing} already tracked/tombstoned</span>
                          ) : null}
                        </div>
                      ) : null}

                      {discoveredCandidates.length === 0 ? (
                        <EmptyState
                          title="No new candidate sources found"
                          description="Every discovered host is already configured, tombstoned, or filtered as a generic platform."
                        />
                      ) : (
                        <div className="flex flex-col gap-2">
                          {discoveredCandidates.map((candidate) => (
                            <div
                              key={candidate.host}
                              className="flex flex-wrap items-start justify-between gap-3 rounded-md border border-border-subtle p-3"
                            >
                              <div className="flex min-w-64 flex-1 flex-col gap-1">
                                <div className="flex flex-wrap items-center gap-2">
                                  <span className="font-semibold">{candidate.display_name}</span>
                                  <span className="font-mono text-caption text-content-muted">
                                    {candidate.host}
                                  </span>
                                  <Badge accent="quiet">
                                    {candidate.mentions} mention(s) · score {candidate.score}
                                  </Badge>
                                  {candidate.feed_detected && candidate.feed_url ? (
                                    <Badge accent="success">RSS/Atom feed</Badge>
                                  ) : (
                                    <Badge accent="secondary">{candidate.kind}</Badge>
                                  )}
                                </div>
                                <div className="flex flex-wrap items-center gap-2">
                                  <a
                                    href={candidate.candidate_url}
                                    target="_blank"
                                    rel="noreferrer"
                                    className="font-mono text-caption text-content-secondary break-all"
                                  >
                                    {candidate.candidate_url}
                                  </a>
                                  {candidate.feed_url ? (
                                    <a
                                      href={candidate.feed_url}
                                      target="_blank"
                                      rel="noreferrer"
                                      title={candidate.feed_url}
                                      className="inline-flex items-center rounded border border-border-subtle px-1.5 py-0.5 font-mono text-caption text-content-muted hover:text-content-primary"
                                    >
                                      feed
                                    </a>
                                  ) : null}
                                </div>
                                {candidate.topics.length > 0 ? (
                                  <div className="flex flex-wrap gap-1">
                                    {candidate.topics.map((topic) => (
                                      <Badge key={topic} accent="quiet">
                                        {topic}
                                      </Badge>
                                    ))}
                                  </div>
                                ) : null}
                                {candidate.sample_notes.length > 0 ? (
                                  <span className="text-caption text-content-muted">
                                    Samples: {candidate.sample_notes.join(', ')}
                                  </span>
                                ) : null}
                              </div>
                              <div className="flex flex-wrap gap-2">
                                <Button
                                  size="sm"
                                  variant="primary"
                                  aria-label={`Add active ${candidate.display_name}`}
                                  onClick={() => handleAddCandidate(candidate, true)}
                                  disabled={busy !== null}
                                >
                                  Add active
                                </Button>
                                <Button
                                  size="sm"
                                  variant="secondary"
                                  aria-label={`Add paused ${candidate.display_name}`}
                                  onClick={() => handleAddCandidate(candidate, false)}
                                  disabled={busy !== null}
                                >
                                  Add paused
                                </Button>
                              </div>
                            </div>
                          ))}
                        </div>
                      )}
                    </div>
                  ) : null}
                </Card>
              ) : null}

              {formOpen ? (
                <Card className="p-4">
                  <div className="mb-3 flex items-center justify-between gap-3">
                    <h2 className="text-lg font-semibold">
                      {editingId ? `Edit website: ${editingId}` : 'Add exploration website'}
                    </h2>
                    <Button size="sm" variant="tertiary" onClick={closeForm}>
                      Cancel
                    </Button>
                  </div>
                  <div className="grid gap-4 md:grid-cols-2 lg:grid-cols-3">
                    <Input
                      label="Name"
                      value={form.name}
                      placeholder="Hacker News"
                      onChange={(event) => setForm({ ...form, name: event.target.value })}
                    />
                    <Input
                      label="Homepage URL"
                      value={form.url}
                      placeholder="https://news.ycombinator.com/"
                      onChange={(event) => setForm({ ...form, url: event.target.value })}
                    />
                    <Input
                      label="Machine URL (RSS / Atom / API)"
                      value={form.machine_url}
                      placeholder="https://example.com/feed.xml (optional)"
                      onChange={(event) => setForm({ ...form, machine_url: event.target.value })}
                    />
                    <Input
                      label="ID (optional)"
                      value={form.id}
                      disabled={editingId !== null}
                      placeholder="auto-generated from name"
                      onChange={(event) => setForm({ ...form, id: event.target.value })}
                    />
                    <Select
                      label="Kind"
                      options={KIND_OPTIONS}
                      value={form.kind}
                      onValueChange={(value) => setForm({ ...form, kind: value })}
                    />
                    <Select
                      label="Schedule preset"
                      options={CADENCE_OPTIONS}
                      value={form.cadence}
                      onValueChange={(value) => setForm({ ...form, cadence: value })}
                    />
                    <Input
                      label="Cron override (optional)"
                      value={form.schedule_cron}
                      placeholder="0 9 * * 1-5"
                      onChange={(event) => setForm({ ...form, schedule_cron: event.target.value })}
                    />
                    <Input
                      label="Timezone"
                      value={form.timezone}
                      placeholder="Europe/London"
                      onChange={(event) => setForm({ ...form, timezone: event.target.value })}
                    />
                    <Select
                      label="Priority"
                      options={PRIORITY_OPTIONS}
                      value={form.priority}
                      onValueChange={(value) => setForm({ ...form, priority: value })}
                    />
                    <Input
                      label="Max items per run"
                      type="number"
                      min={1}
                      max={500}
                      value={form.max_items}
                      onChange={(event) => setForm({ ...form, max_items: event.target.value })}
                    />
                    <Input
                      label="Topics (comma-separated)"
                      value={form.topics}
                      placeholder="engineering,ai,systems"
                      onChange={(event) => setForm({ ...form, topics: event.target.value })}
                    />
                    <Input
                      label="Notes"
                      value={form.notes}
                      placeholder="What to scan on this source"
                      onChange={(event) => setForm({ ...form, notes: event.target.value })}
                    />
                    <label className="flex items-center gap-2 self-end pb-2 text-sm">
                      <input
                        type="checkbox"
                        checked={form.enabled}
                        onChange={(event) => setForm({ ...form, enabled: event.target.checked })}
                      />
                      Active (included in scheduled runs)
                    </label>
                  </div>
                  <div className="mt-4 flex justify-end gap-2">
                    <Button size="sm" variant="tertiary" onClick={closeForm}>
                      Cancel
                    </Button>
                    <Button
                      size="sm"
                      variant="primary"
                      onClick={handleSave}
                      disabled={busy !== null || !form.name.trim() || !form.url.trim()}
                    >
                      {editingId ? 'Save changes' : 'Add website'}
                    </Button>
                  </div>
                </Card>
              ) : null}

              {visibleSources.length === 0 ? (
                <EmptyState
                  title="No websites match this filter"
                  description="Click Seed defaults to load the curated starter catalog, or Add website to configure your own."
                />
              ) : (
                <DataTable<ExploreSourceView>
                  caption="Configured exploration websites and schedules"
                  data={visibleSources}
                  keyExtractor={(source) => source.id}
                  columns={[
                    {
                      header: 'Website',
                      rowHeader: true,
                      enableSorting: true,
                      sortValue: (source) => source.name,
                      accessor: (source) => (
                        <div className="flex flex-col gap-1">
                          <span className="font-semibold">{source.name}</span>
                          <div className="flex flex-wrap items-center gap-2">
                            <a
                              href={source.url}
                              target="_blank"
                              rel="noreferrer"
                              className="font-mono text-caption text-content-secondary break-all"
                            >
                              {source.url}
                            </a>
                            {source.machine_url ? (
                              <a
                                href={source.machine_url}
                                target="_blank"
                                rel="noreferrer"
                                title={source.machine_url}
                                aria-label={`Feed URL for ${source.name}`}
                                className="inline-flex items-center rounded border border-border-subtle px-1.5 py-0.5 font-mono text-caption text-content-muted hover:text-content-primary"
                              >
                                feed
                              </a>
                            ) : null}
                          </div>
                          {source.topics ? (
                            <span className="flex flex-wrap gap-1">
                              {source.topics
                                .split(',')
                                .map((topic) => topic.trim())
                                .filter(Boolean)
                                .map((topic) => (
                                  <Badge key={topic} accent="quiet">
                                    {topic}
                                  </Badge>
                                ))}
                            </span>
                          ) : null}
                          {source.notes ? (
                            <span className="text-caption text-content-muted">{source.notes}</span>
                          ) : null}
                        </div>
                      ),
                    },
                    {
                      header: 'Kind / Priority',
                      accessor: (source) => (
                        <span className="flex flex-wrap gap-1">
                          <Badge accent="secondary">{source.kind}</Badge>
                          <Badge
                            accent={
                              source.priority === 'high'
                                ? 'warning'
                                : source.priority === 'low'
                                  ? 'quiet'
                                  : 'info'
                            }
                          >
                            {source.priority}
                          </Badge>
                        </span>
                      ),
                    },
                    {
                      header: 'Schedule',
                      accessor: (source) => (
                        <div className="flex flex-col gap-1">
                          <span className="flex flex-wrap items-center gap-1">
                            <Badge accent="quiet">{source.cadence}</Badge>
                            {source.schedule_cron ? (
                              <code className="font-mono text-caption">{source.schedule_cron}</code>
                            ) : null}
                          </span>
                          <span className="text-caption text-content-muted">
                            {source.timezone} · max {source.max_items}
                          </span>
                        </div>
                      ),
                    },
                    {
                      header: 'Status',
                      accessor: (source) => (
                        <div className="flex flex-col gap-1">
                          <span className="flex flex-wrap gap-1">
                            <Badge
                              accent={
                                !source.enabled ? 'quiet' : source.is_due ? 'warning' : 'success'
                              }
                            >
                              {!source.enabled ? 'paused' : source.is_due ? 'due now' : 'scheduled'}
                            </Badge>
                            {!source.enabled && source.notes.startsWith('Proposed by factory:') ? (
                              <Badge accent="info">proposed</Badge>
                            ) : null}
                          </span>
                          <span className="text-caption text-content-muted">
                            Last: {source.last_checked_at ? ago(source.last_checked_at) : 'never'}
                          </span>
                          <span className="text-caption text-content-muted">
                            Next:{' '}
                            {source.next_check_at
                              ? when(source.next_check_at)
                              : source.enabled && source.cadence !== 'manual'
                                ? 'now'
                                : '—'}
                          </span>
                        </div>
                      ),
                    },
                    {
                      header: 'Actions',
                      accessor: (source) => (
                        <div className="flex flex-wrap gap-2">
                          <Button
                            size="sm"
                            variant={source.enabled ? 'tertiary' : 'primary'}
                            aria-label={`${source.enabled ? 'Deactivate' : 'Activate'} ${source.name}`}
                            onClick={() => handleToggle(source)}
                            disabled={busy !== null}
                          >
                            {source.enabled ? 'Deactivate' : 'Activate'}
                          </Button>
                          <Button
                            size="sm"
                            variant="tertiary"
                            aria-label={`Edit ${source.name}`}
                            onClick={() => openEdit(source)}
                            disabled={busy !== null}
                          >
                            Edit
                          </Button>
                          <Button
                            size="sm"
                            variant="tertiary"
                            aria-label={`Reset due now for ${source.name}`}
                            onClick={() => handleResetDue(source)}
                            disabled={
                              busy !== null ||
                              !source.enabled ||
                              (source.cadence === 'manual' && !source.schedule_cron)
                            }
                          >
                            Due now
                          </Button>
                          <Button
                            size="sm"
                            variant="tertiary"
                            aria-label={`Delete ${source.name}`}
                            onClick={() => setPendingDelete(source)}
                            disabled={busy !== null}
                          >
                            Delete
                          </Button>
                        </div>
                      ),
                    },
                  ]}
                />
              )}
            </div>

            <div className="flex flex-col gap-3">
              <div className="flex flex-wrap items-end gap-3">
                <h2 className="text-xl font-semibold">Visited URLs</h2>
                <span className="grow" />
                <div className="w-64">
                  <Input
                    label="Search URLs"
                    placeholder="Filter by URL, host, or reason"
                    value={urlQuery}
                    onChange={(event) => setUrlQuery(event.target.value)}
                  />
                </div>
                <div className="w-48">
                  <Select
                    label="Recheck policy"
                    options={POLICY_FILTER_OPTIONS}
                    value={policyFilter}
                    onValueChange={setPolicyFilter}
                  />
                </div>
              </div>

              {snapshot.urls.length === 0 ? (
                <EmptyState
                  title="No visited URLs recorded yet"
                  description="Visits recorded via `rig explore record <url>` appear here with O(1) deduplication and inline recheck policies."
                />
              ) : (
                <DataTable<ExploredUrlView>
                  caption="Indexed visited URLs, most recently seen first"
                  data={snapshot.urls}
                  pageSize={25}
                  keyExtractor={(item) => item.normalized_url}
                  columns={[
                    {
                      header: 'URL',
                      rowHeader: true,
                      accessor: (item) => (
                        <div className="flex flex-col gap-1">
                          <a
                            href={item.raw_url}
                            target="_blank"
                            rel="noreferrer"
                            className="font-mono text-caption break-all"
                          >
                            {item.normalized_url}
                          </a>
                          <span className="text-caption text-content-muted">
                            {item.host}
                            {item.source_id ? ` · source: ${item.source_id}` : ''}
                            {item.note_path ? ` · note: ${item.note_path}` : ''}
                          </span>
                        </div>
                      ),
                    },
                    {
                      header: 'Visits',
                      enableSorting: true,
                      sortValue: (item) => item.visit_count,
                      accessor: (item) => (
                        <div className="flex flex-col gap-1">
                          <span>{item.visit_count}</span>
                          <span className="text-caption text-content-muted">
                            {ago(item.last_seen_at)}
                          </span>
                        </div>
                      ),
                    },
                    {
                      header: 'Verdict',
                      accessor: (item) => (
                        <div className="flex flex-col gap-1">
                          {item.verdict ? (
                            <Badge
                              accent={
                                item.verdict === 'kept' || item.verdict === 'saved'
                                  ? 'success'
                                  : item.verdict === 'dropped'
                                    ? 'quiet'
                                    : 'secondary'
                              }
                            >
                              {item.verdict}
                            </Badge>
                          ) : (
                            <span className="text-content-muted">—</span>
                          )}
                          {item.reason ? (
                            <span className="text-caption text-content-muted">{item.reason}</span>
                          ) : null}
                        </div>
                      ),
                    },
                    {
                      header: 'Next check',
                      accessor: (item) =>
                        item.recheck_policy === 'always'
                          ? 'every run'
                          : item.next_check_at
                            ? when(item.next_check_at)
                            : 'never (once)',
                    },
                    {
                      header: 'Recheck policy',
                      accessor: (item) => (
                        <div className="w-36">
                          <Select
                            label={`Recheck policy for ${item.normalized_url}`}
                            options={POLICY_OPTIONS}
                            value={item.recheck_policy}
                            disabled={busy !== null}
                            onValueChange={(next) => handlePolicyChange(item, next)}
                          />
                        </div>
                      ),
                    },
                  ]}
                />
              )}
            </div>
          </div>
        )}
      </PanelState>

      <AlertDialog
        open={pendingDelete !== null}
        onOpenChange={(open) => {
          if (!open) setPendingDelete(null);
        }}
        onConfirm={handleDelete}
        title={pendingDelete ? `Delete ${pendingDelete.name}?` : 'Delete website?'}
        confirmLabel="Delete"
      >
        This removes the source configuration from rig.db. Previously tracked URLs remain in history.
      </AlertDialog>
    </OpsPage>
  );
}
