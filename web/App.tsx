import { Badge, Button } from '@rtkelly-labs/design-system';
import { createRoot } from 'react-dom/client';
import { useEffect, useState } from 'react';
import { Icon } from './Icon';
import { navigate, useRoute } from './router';

let legacyLoaded: Promise<void> | undefined;
function loadLegacy() {
  legacyLoaded ??= new Promise<void>((resolve, reject) => {
    const script = document.createElement('script');
    script.type = 'module'; script.src = '/static/studio.js';
    script.onload = () => resolve();
    script.onerror = () => reject(new Error('Could not load the studio. Reload to try again.'));
    document.body.append(script);
  });
  return legacyLoaded;
}
function App() {
  const route = useRoute();
  const [environment, setEnvironment] = useState('Local');
  const [error, setError] = useState('');
  const [theme, setTheme] = useState(() => {
    try { return localStorage.getItem('rig:theme') === 'sketch' ? 'sketch' : 'midnight'; }
    catch { return 'midnight'; }
  });
  const legacy = route.page !== 'missing';
  useEffect(() => {
    const abort = new AbortController();
    void fetch('/api/status', { signal: abort.signal }).then(response => response.json())
      .then((data: { is_preview: boolean }) => setEnvironment(data.is_preview ? 'Preview' : 'Production')).catch(() => {});
    return () => abort.abort();
  }, []);
  useEffect(() => {
    document.documentElement.dataset.theme = theme;
    try { localStorage.setItem('rig:theme', theme); } catch { /* Storage may be disabled. */ }
  }, [theme]);
  useEffect(() => {
    document.title = `Rig / ${route.page}`;
    const workspace = document.getElementById('legacy-workspace');
    if (workspace) { workspace.hidden = !legacy; workspace.dataset.view = route.page; }
    let cancelled = false;
    if (legacy) void loadLegacy().then(() => {
      if (!cancelled) window.dispatchEvent(new CustomEvent('rig:view', { detail: route.page === 'studio' ? 'workbench' : route.page }));
    }).catch((error: Error) => { if (!cancelled) setError(error.message); });
    return () => { cancelled = true; };
  }, [route.page, legacy]);
  return <>
    <a className="skip-link" href="#main-content">Skip to content</a>
    <header className="app-masthead"><a className="app-brand" aria-label="Rig workspace" href="/estate" onClick={event => { if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return; event.preventDefault(); navigate('/estate'); }}><span className="brand-mark">r<span>_</span></span><span>rig</span></a>
      <div className="app-breadcrumb">Workspace<span>/</span>{route.page === 'studio' ? 'Asset studio' : route.page}</div>
      <div className="app-header-end"><Badge accent="quiet">{environment}</Badge><button className="text-button" onClick={() => setTheme(theme === 'midnight' ? 'sketch' : 'midnight')}>{theme === 'midnight' ? 'Sketch theme' : 'Midnight theme'}</button></div>
    </header>
    <aside className="app-sidebar"><nav aria-label="Rig navigation">{[
      { path: 'estate', label: 'Estate' }, { path: 'studio', label: 'Asset studio' }, { path: 'optical', label: 'Optical studio' }
    ].map(item => <a href={'/' + item.path} key={item.path} aria-label={item.label} aria-current={route.page === item.path ? 'page' : undefined} onClick={event => { if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return; event.preventDefault(); navigate('/' + item.path); }}><Icon name="grid" /><span>{item.label}</span></a>)}</nav></aside>
    <main id="main-content" className={`app-content ${legacy ? 'legacy-active' : ''}`} tabIndex={-1}>
      {error ? <div role="alert" className="operation-message error-message">{error}</div> : !legacy ? <div className="empty-state"><h1>Page not found</h1><Button href="/estate" variant="primary" onClick={event => { event.preventDefault(); navigate('/estate'); }}>Return to estate</Button></div> : null}
    </main>
  </>;
}
const root = document.getElementById('rig-app');
if (root) createRoot(root).render(<App />);
