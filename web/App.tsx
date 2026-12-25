import { Button } from '@rtkelly-labs/design-system';
import { createRoot } from 'react-dom/client';
import { useEffect, useState } from 'react';
import { Menu } from './Menu';
import { Queue } from './Queue';
import { TabTriage } from './TabTriage';
import { Estate } from './Estate';
import { References } from './References';
import { OpsAttention } from './OpsAttention';
import { OpsDecisions, OpsTrim } from './OpsEstate';
import { OpsJobs, OpsRuns } from './OpsJobs';
import { OpsTelemetry } from './OpsTelemetry';
import { isOpsPage, navigate, OPS_TITLES, useRoute } from './router';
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
function App() {
  const route = useRoute();
  const state = useQueue();
  const [environment, setEnvironment] = useState('Local');
  const [legacyError, setLegacyError] = useState('');
  const [theme, setTheme] = useState<'midnight' | 'sketch'>(() => {
    try {
      return localStorage.getItem('rig:theme') === 'sketch' ? 'sketch' : 'midnight';
    } catch {
      return 'midnight';
    }
  });
  const legacy = ['studio', 'operations'].includes(route.page);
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
  useEffect(() => {
    document.title = `Rig / ${route.page === 'references' ? 'UI references' : route.page === 'tabs' ? 'Chrome tabs' : route.page === 'estate' ? 'Estate' : isOpsPage(route.page) ? `Operations / ${OPS_TITLES[route.page]}` : legacy ? route.page : 'Triage'}`;
    const workspace = document.getElementById('legacy-workspace');
    if (workspace) {
      workspace.hidden = !legacy;
      workspace.dataset.view = route.page === 'operations' ? 'estate' : route.page;
    }
    document.body.classList.toggle('legacy-route', legacy);
    let cancelled = false;
    if (legacy)
      void loadLegacy()
        .then(() => {
          if (!cancelled)
            window.dispatchEvent(
              new CustomEvent('rig:view', {
                detail:
                  route.page === 'studio'
                    ? 'workbench'
                    : route.page === 'operations'
                      ? 'estate'
                      : route.page,
              }),
            );
        })
        .catch((error: Error) => {
          if (!cancelled) setLegacyError(error.message);
        });
    return () => {
      cancelled = true;
    };
  }, [route.page, legacy]);
  return (
    <>
      <a className="skip-link" href="#main-content">
        Skip to content
      </a>
      <Menu
        route={route}
        entries={state.entries}
        environment={environment}
        theme={theme}
        onThemeChange={setTheme}
      />
      <main
        id="main-content"
        className={`app-content ${legacy ? 'legacy-active' : ''}`}
        tabIndex={-1}
      >
        {legacy ? (
          legacyError ? (
            <div role="alert" className="operation-message error-message">
              {legacyError}
            </div>
          ) : null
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
        ) : route.page === 'missing' ? (
          <div className="empty-state">
            <h1>Page not found</h1>
            <Button
              href="/triage/inbox"
              variant="primary"
              onClick={(event) => {
                if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
                event.preventDefault();
                navigate('/triage/inbox');
              }}
            >
              Return to triage
            </Button>
          </div>
        ) : (
          <Queue route={route} state={state} />
        )}
      </main>
    </>
  );
}
const root = document.getElementById('rig-app');
if (root) createRoot(root).render(<App />);
