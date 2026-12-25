import { Button, Tooltip } from '@rtkelly-labs/design-system';
import { createRoot } from 'react-dom/client';
import { useEffect, useRef, useState } from 'react';
import type { MouseEvent } from 'react';
import { Icon } from './Icon';
import type { IconName } from './Icon';
import { Queue } from './Queue';
import { TabTriage } from './TabTriage';
import { Estate } from './Estate';
import { References } from './References';
import { inView } from './model';
import { OpsAttention } from './OpsAttention';
import { OpsDecisions, OpsTrim } from './OpsEstate';
import { OpsJobs, OpsRuns } from './OpsJobs';
import { OpsTelemetry } from './OpsTelemetry';
import { isOpsPage, navigate, OPS_TITLES, queueUrl, useRoute } from './router';
import { useQueue } from './useQueue';

// The tools the masthead switches between. Each one's pages are the sidebar's.
const TOOLS = [
  { name: 'Triage', href: '/triage/inbox' },
  { name: 'Operations', href: '/ops' },
  { name: 'Estate', href: '/estate' },
  { name: 'Design library', href: '/studio' },
] as const;
// A plain click stays in the SPA; a modified one is left to the browser.
function follow(event: MouseEvent, href: string) {
  if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
  event.preventDefault();
  navigate(href);
}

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
  const launcher = useRef<HTMLDialogElement>(null);
  const [compactNavigation, setCompactNavigation] = useState(
    () => window.matchMedia('(max-width: 900px)').matches,
  );
  useEffect(() => {
    const media = window.matchMedia('(max-width: 900px)');
    const update = () => setCompactNavigation(media.matches);
    media.addEventListener('change', update);
    update();
    return () => media.removeEventListener('change', update);
  }, []);
  const [collapsed, setCollapsed] = useState(() => {
    try {
      return localStorage.getItem('rig:sidebar') !== 'expanded';
    } catch {
      return true;
    }
  });
  useEffect(() => {
    document.documentElement.dataset.sidebar = collapsed ? 'collapsed' : 'expanded';
    try {
      localStorage.setItem('rig:sidebar', collapsed ? 'collapsed' : 'expanded');
    } catch {
      /* Storage may be disabled. */
    }
  }, [collapsed]);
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
  const tool = isOpsPage(route.page)
    ? 'Operations'
    : route.page === 'estate' || route.page === 'operations'
      ? 'Estate'
      : route.page === 'studio' || route.page === 'references'
        ? 'Design library'
        : 'Triage';
  const otherTheme = theme === 'midnight' ? 'sketch' : 'midnight';
  const count = (view: Parameters<typeof inView>[1]) =>
    state.entries.filter(
      (entry) => (!route.repository || entry.item.repo === route.repository) && inView(entry, view),
    ).length;
  const nav = (href: string, label: string, icon: IconName, active: boolean, count?: number) => (
    <a
      key={href}
      href={href}
      aria-label={label}
      aria-current={active ? 'page' : undefined}
      onClick={(event) => follow(event, href)}
    >
      <Icon name={icon} />
      <span>{label}</span>
      {count !== undefined ? <small>{count}</small> : null}
    </a>
  );
  const sidebarNav = (
    href: string,
    label: string,
    icon: IconName,
    active: boolean,
    count?: number,
  ) => (
    <Tooltip key={href} content={label} side="right" disabled={!collapsed && !compactNavigation}>
      {nav(href, label, icon, active, count)}
    </Tooltip>
  );
  return (
    <>
      <a className="skip-link" href="#main-content">
        Skip to content
      </a>
      <header className="app-masthead">
        <button
          className="masthead-button sidebar-toggle"
          aria-label={collapsed ? 'Expand sidebar' : 'Collapse sidebar'}
          aria-expanded={!collapsed}
          aria-controls="rig-sidebar"
          onClick={() => setCollapsed(!collapsed)}
        >
          <Icon name="menu" />
        </button>
        <a
          className="app-brand"
          aria-label="Rig inbox"
          href="/triage/inbox"
          onClick={(event) => follow(event, '/triage/inbox')}
        >
          [ RIG ]
        </a>
        <nav className="app-tools" aria-label="Tools">
          {TOOLS.map(({ name, href }) => (
            <a
              key={name}
              href={href}
              aria-current={name === tool ? 'true' : undefined}
              onClick={(event) => follow(event, href)}
            >
              {name}
            </a>
          ))}
        </nav>
        {/* Phones have no room for the tabs: the bar names the tool and the launcher switches it. */}
        <span className="app-current-tool">{tool}</span>
        <div className="app-header-end">
          <span className="app-environment" data-environment={environment.toLowerCase()}>
            {environment}
          </span>
          <Tooltip content={`Switch to ${otherTheme}`} side="bottom">
            <button
              className="masthead-button"
              aria-label={`Switch to ${otherTheme} theme`}
              onClick={() => setTheme(otherTheme)}
            >
              <Icon name="contrast" />
            </button>
          </Tooltip>
          <Tooltip content="All tools" side="bottom">
            <button
              className="masthead-button"
              aria-label="Rig tools"
              onClick={() => launcher.current?.showModal()}
            >
              <Icon name="grid" />
            </button>
          </Tooltip>
        </div>
      </header>
      <aside id="rig-sidebar" className="app-sidebar" data-compact={collapsed || compactNavigation}>
        {/* The sidebar is the current tool's pages; the masthead switches tools. */}
        <nav aria-label="Rig navigation">
          {tool === 'Triage' ? (
            <>
              {route.repository && !collapsed && !compactNavigation ? (
                <div className="border-b border-edge-default px-4 py-3 text-xs text-content-primary">
                  <span className="block truncate font-semibold" title={route.repository}>
                    {route.repository}
                  </span>
                  <a
                    href="/triage/inbox"
                    className="mt-1 flex items-center gap-1.5 text-caption text-content-secondary no-underline hover:text-content-primary [&_svg]:size-3"
                    onClick={(event) => {
                      if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
                      event.preventDefault();
                      navigate('/triage/inbox');
                    }}
                  >
                    <Icon name="folder" />
                    All repositories
                  </a>
                </div>
              ) : null}
              {sidebarNav(
                queueUrl('inbox', route.repository),
                'Inbox',
                'queue',
                ['inbox', 'pulls'].includes(route.page),
                count('inbox'),
              )}
              {sidebarNav(
                queueUrl('issues', route.repository),
                'Issues',
                'issue',
                route.page === 'issues',
                count('issues'),
              )}
              {sidebarNav(
                queueUrl('waiting', route.repository),
                'Waiting',
                'history',
                route.page === 'waiting',
                count('waiting'),
              )}
              {sidebarNav(
                queueUrl('snoozed', route.repository),
                'Snoozed',
                'clock',
                route.page === 'snoozed',
                count('snoozed'),
              )}
              {sidebarNav(
                queueUrl('done', route.repository),
                'Done',
                'check',
                ['done', 'history'].includes(route.page),
                count('done'),
              )}
              {sidebarNav('/triage/tabs', 'Chrome tabs', 'external', route.page === 'tabs')}
            </>
          ) : tool === 'Estate' ? (
            <>
              {sidebarNav('/estate', 'Repositories', 'folder', route.page === 'estate')}
              {sidebarNav('/estate/operations', 'Estate operations', 'clock', route.page === 'operations')}
            </>
          ) : tool === 'Operations' ? (
            <>
              {sidebarNav('/ops', 'Attention', 'alert', route.page === 'ops')}
              {sidebarNav('/ops/jobs', 'Jobs', 'clock', route.page === 'ops-jobs')}
              {sidebarNav('/ops/runs', 'Runs', 'history', route.page === 'ops-runs')}
              {sidebarNav('/ops/telemetry', 'Telemetry', 'search', route.page === 'ops-telemetry')}
              {sidebarNav('/ops/decisions', 'Decisions', 'review', route.page === 'ops-decisions')}
              {sidebarNav('/ops/trim', 'Trim', 'folder', route.page === 'ops-trim')}
            </>
          ) : (
            <>
              {sidebarNav('/studio', 'Asset studio', 'grid', route.page === 'studio')}
              {sidebarNav('/triage/references', 'UI references', 'book', route.page === 'references')}
            </>
          )}
        </nav>
      </aside>
      <dialog
        ref={launcher}
        className="rig-tools-dialog"
        aria-labelledby="tools-title"
        onClick={(event) => {
          const bounds = event.currentTarget.getBoundingClientRect();
          if (
            event.target === event.currentTarget &&
            (event.clientX < bounds.left ||
              event.clientX > bounds.right ||
              event.clientY < bounds.top ||
              event.clientY > bounds.bottom)
          )
            launcher.current?.close();
        }}
      >
        <div className="tools-heading">
          <h2 id="tools-title">Rig tools</h2>
          <Button
            className="quiet-button"
            variant="inverse"
            size="sm"
            onClick={() => launcher.current?.close()}
          >
            Close
          </Button>
        </div>
        <nav
          aria-label="Rig tools"
          onClick={(event) => {
            if (event.target instanceof Element && event.target.closest('a'))
              launcher.current?.close();
          }}
        >
          {nav('/triage/inbox', 'Triage', 'queue', tool === 'Triage')}
          {nav('/ops', 'Operations', 'alert', isOpsPage(route.page))}
          {nav('/estate', 'Estate', 'grid', route.page === 'estate')}
          {nav('/estate/operations', 'Estate operations', 'clock', route.page === 'operations')}
          {nav('/studio', 'Asset studio', 'grid', route.page === 'studio')}
          {nav('/triage/references', 'UI references', 'book', route.page === 'references')}
          {/* The C4 viewer is its own page, served by the Python handler, so this is a full load. */}
          <a href="/c4/" aria-label="C4 architecture">
            <Icon name="stack" />
            <span>C4 architecture</span>
          </a>
        </nav>
      </dialog>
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
