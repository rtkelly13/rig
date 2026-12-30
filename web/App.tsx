import { Button, EmptyState, IndexShell, LinkProvider, ShellPage } from '@rtkelly-labs/design-system';
import { createRoot } from 'react-dom/client';
import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { destinations, menuId, RouterLink } from './navigation';
import { Queue } from './Queue';
import { TabTriage } from './TabTriage';
import { Estate } from './Estate';
import { References } from './References';
import { OpsAttention } from './OpsAttention';
import { OpsDecisions, OpsTrim } from './OpsEstate';
import { OpsExplore } from './OpsExplore';
import { OpsJobs, OpsRuns } from './OpsJobs';
import { OpsTelemetry } from './OpsTelemetry';
import { isOpsPage, OPS_TITLES, useRoute } from './router';
import { useQueue } from './useQueue';

let legacyLoaded: Promise<void> | undefined;
function loadLegacy() {
  legacyLoaded ??= new Promise<void>((resolve, reject) => {
    const script = document.createElement('script');
    script.type = 'module';
    script.src = '/static/studio.js';
    script.onload = () => resolve();
    script.onerror = () => reject(new Error('Could not load the studio. Reload to try again.'));
    document.body.append(script);
  });
  return legacyLoaded;
}
/**
 * A page index.html draws and studio.js runs. Its markup is moved into the page
 * while it shows, and back out before React takes the page down.
 */
function LegacyPage({ page }: { page: 'studio' | 'operations' }) {
  const host = useRef<HTMLDivElement>(null);
  const [error, setError] = useState('');
  useLayoutEffect(() => {
    const workspace = document.getElementById('legacy-workspace');
    if (!workspace) return;
    host.current?.append(workspace);
    workspace.hidden = false;
    return () => {
      workspace.hidden = true;
      document.body.append(workspace);
    };
  }, []);
  useEffect(() => {
    const workspace = document.getElementById('legacy-workspace');
    if (workspace) workspace.dataset.view = page === 'operations' ? 'estate' : page;
    let cancelled = false;
    void loadLegacy()
      .then(() => {
        if (!cancelled)
          window.dispatchEvent(
            new CustomEvent('rig:view', { detail: page === 'studio' ? 'workbench' : 'estate' }),
          );
      })
      .catch((reason: Error) => {
        if (!cancelled) setError(reason.message);
      });
    return () => {
      cancelled = true;
    };
  }, [page]);
  return (
    <ShellPage title={page === 'studio' ? 'Asset studio' : 'Estate operations'} layout="panes">
      {error ? (
        <div role="alert" className="operation-message error-message">
          {error}
        </div>
      ) : null}
      <div ref={host} className="legacy-host" />
    </ShellPage>
  );
}
function App() {
  const route = useRoute();
  const state = useQueue();
  const [environment, setEnvironment] = useState('Local');
  const [theme, setTheme] = useState(() => {
    try {
      return localStorage.getItem('rig:theme') === 'sketch' ? 'sketch' : 'slate';
    } catch {
      return 'slate';
    }
  });
  useEffect(() => {
    const abort = new AbortController();
    void fetch('/api/status', { signal: abort.signal })
      .then((response) => response.json())
      .then((data: { is_preview: boolean }) =>
        setEnvironment(data.is_preview ? 'Preview' : 'Production'),
      )
      .catch(() => {
        /* Keep local label. */
      });
    return () => abort.abort();
  }, []);
  useEffect(() => {
    document.documentElement.dataset.theme = theme;
    try {
      localStorage.setItem('rig:theme', theme);
    } catch {
      /* Storage may be disabled. */
    }
  }, [theme]);
  const legacy = route.page === 'studio' || route.page === 'operations';
  useEffect(() => {
    document.title = `Rig / ${route.page === 'references' ? 'UI references' : route.page === 'tabs' ? 'Chrome tabs' : route.page === 'estate' ? 'Estate' : isOpsPage(route.page) ? `Operations / ${OPS_TITLES[route.page]}` : legacy ? route.page : 'Triage'}`;
  }, [route.page, legacy]);
  return (
    <LinkProvider component={RouterLink}>
      <IndexShell
        label="Rig menu"
        groups={destinations(route, state.entries)}
        activeId={menuId(route.page)}
        show={['icon', 'status']}
        searchPlaceholder="Find a page or repository…"
        settings={[
          {
            label: 'Theme',
            value: theme,
            onValueChange: setTheme,
            choices: [
              { value: 'slate', label: 'Slate' },
              { value: 'sketch', label: 'Sketch' },
            ],
          },
        ]}
        // A preview must not pass for the real thing, so it alone is coloured.
        facts={[
          { label: 'Environment', value: environment, intent: environment === 'Preview' ? 'warning' : undefined },
        ]}
        data-type-set="dense"
      >
        {route.page === 'studio' || route.page === 'operations' ? (
          <LegacyPage page={route.page} />
        ) : route.page === 'estate' ? (
          <Estate route={route} state={state} />
        ) : route.page === 'tabs' ? (
          <TabTriage route={route} />
        ) : route.page === 'references' ? (
          <References route={route} />
        ) : route.page === 'ops' ? (
          <OpsAttention />
        ) : route.page === 'ops-jobs' ? (
          <OpsJobs />
        ) : route.page === 'ops-runs' ? (
          <OpsRuns route={route} />
        ) : route.page === 'ops-telemetry' ? (
          <OpsTelemetry route={route} />
        ) : route.page === 'ops-decisions' ? (
          <OpsDecisions />
        ) : route.page === 'ops-trim' ? (
          <OpsTrim />
        ) : route.page === 'ops-explore' ? (
          <OpsExplore />
        ) : route.page === 'missing' ? (
          <ShellPage title="Page not found">
            <EmptyState
              title="Nothing is at this address"
              action={
                <Button href="/triage/inbox" variant="primary">
                  Return to triage
                </Button>
              }
            />
          </ShellPage>
        ) : (
          <Queue route={route} state={state} />
        )}
      </IndexShell>
    </LinkProvider>
  );
}
const root = document.getElementById('rig-app');
if (root) createRoot(root).render(<App />);
