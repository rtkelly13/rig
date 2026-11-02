import { Badge, Button } from '@rtkelly-labs/design-system';
import { createRoot } from 'react-dom/client';
import { useEffect, useState } from 'react';
import { Icon } from './Icon';
import type { IconName } from './Icon';
import { Queue } from './Queue';
import { References } from './References';
import { inView } from './model';
import { navigate, useRoute } from './router';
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
  const [theme, setTheme] = useState(() => {
    try {
      return localStorage.getItem('rig:theme') === 'sketch' ? 'sketch' : 'midnight';
    } catch {
      return 'midnight';
    }
  });
  const legacy = ['estate', 'studio', 'optical'].includes(route.page);
  useEffect(() => {
    const abort = new AbortController();
    void fetch('/api/status', { signal: abort.signal })
      .then((response) => response.json())
      .then((data: { is_preview: boolean }) => setEnvironment(data.is_preview ? 'Preview' : 'Production'))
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
    document.title = `Rig / ${route.page === 'references' ? 'UI references' : legacy ? route.page : 'Triage'}`;
    const workspace = document.getElementById('legacy-workspace');
    if (workspace) {
      workspace.hidden = !legacy;
      workspace.dataset.view = route.page;
    }
    document.body.classList.toggle('legacy-route', legacy);
    let cancelled = false;
    if (legacy)
      void loadLegacy()
        .then(() => {
          if (!cancelled)
            window.dispatchEvent(
              new CustomEvent('rig:view', { detail: route.page === 'studio' ? 'workbench' : route.page }),
            );
        })
        .catch((error: Error) => {
          if (!cancelled) setLegacyError(error.message);
        });
    return () => {
      cancelled = true;
    };
  }, [route.page, legacy]);
  const count = (view: Parameters<typeof inView>[1]) =>
    state.entries.filter((entry) => inView(entry, view)).length;
  const nav = (href: string, label: string, icon: IconName, active: boolean, count?: number) => (
    <a
      key={href}
      href={href}
      aria-label={label}
      aria-current={active ? 'page' : undefined}
      onClick={(event) => {
        if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        navigate(href);
      }}
    >
      <Icon name={icon} />
      <span>{label}</span>
      {count !== undefined ? <small>{count}</small> : null}
    </a>
  );
  return (
    <>
      <a className="skip-link" href="#main-content">
        Skip to content
      </a>
      <header className="app-masthead">
        <a
          className="app-brand"
          aria-label="Rig inbox"
          href="/triage/inbox"
          onClick={(event) => {
            if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
            event.preventDefault();
            navigate('/triage/inbox');
          }}
        >
          <span className="brand-mark">
            r<span>_</span>
          </span>
          <span>rig</span>
        </a>
        <div className="app-breadcrumb">
          Workspace<span>/</span>
          {legacy ? (route.page === 'studio' ? 'Asset studio' : route.page) : 'Triage'}
          {route.page === 'references' ? (
            <>
              <span>/</span>References
            </>
          ) : null}
        </div>
        <div className="app-header-end">
          <Badge accent="quiet">{environment}</Badge>
          <button
            className="text-button theme-toggle"
            onClick={() => setTheme(theme === 'midnight' ? 'sketch' : 'midnight')}
          >
            {theme === 'midnight' ? 'Sketch theme' : 'Midnight theme'}
          </button>
        </div>
      </header>
      <aside className="app-sidebar">
        <div className="workspace-label">
          <span className="workspace-avatar">RK</span>
          <div>
            Personal estate<small>Development workspace</small>
          </div>
        </div>
        <nav aria-label="Rig navigation">
          <div className="nav-section-label">Workspace</div>
          {nav('/estate', 'Estate', 'grid', route.page === 'estate')}
          <div className="nav-group-label">
            <Icon name="queue" />
            Triage
          </div>
          {nav('/triage/inbox', 'Inbox', 'queue', ['inbox', 'pulls'].includes(route.page), count('inbox'))}
          {nav('/triage/issues', 'Issues', 'issue', route.page === 'issues', count('issues'))}
          {nav('/triage/waiting', 'Waiting', 'history', route.page === 'waiting', count('waiting'))}
          {nav('/triage/snoozed', 'Snoozed', 'history', route.page === 'snoozed', count('snoozed'))}
          {nav('/triage/done', 'Done', 'check', ['done', 'history'].includes(route.page), count('done'))}
          <div className="nav-section-label">Tools</div>
          {nav('/studio', 'Asset studio', 'grid', route.page === 'studio')}
          {nav('/optical', 'Optical studio', 'grid', route.page === 'optical')}
          <div className="nav-section-label">Design library</div>
          {nav('/triage/references', 'UI references', 'book', route.page === 'references')}
        </nav>
        <div className="sidebar-footer">
          <span className="status-dot status-0" />
          Local workspace<small>Decisions stay in rig.</small>
        </div>
      </aside>
      <main id="main-content" className={`app-content ${legacy ? 'legacy-active' : ''}`} tabIndex={-1}>
        {legacy ? (
          legacyError ? (
            <div role="alert" className="operation-message error-message">
              {legacyError}
            </div>
          ) : null
        ) : route.page === 'references' ? (
          <References route={route} />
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
