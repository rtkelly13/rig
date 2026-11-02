import { Badge, Button, Input } from '@rtkelly-labs/design-system';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { age, filterEntries, inView, isUnread, readiness, ref, reviewState, when } from './model';
import type { Entry } from './model';
import { itemUrl, navigate, updateQuery } from './router';
import type { QueueView, Route } from './router';
import type { QueueState } from './useQueue';
import { Detail } from './Detail';
import { Icon } from './Icon';

const titles: Record<QueueView, string> = {
  inbox: 'Review inbox',
  pulls: 'Review inbox',
  issues: 'Issues',
  waiting: 'Waiting',
  snoozed: 'Snoozed',
  done: 'Done',
  history: 'History',
};
export function Queue({ route, state }: { route: Route; state: QueueState }) {
  const columns = useRef<HTMLDivElement>(null);
  const [listWidth, setListWidth] = useState(() => {
    try {
      const saved = Number(localStorage.getItem('rig:queue-width'));
      return Number.isFinite(saved) && saved >= 22 && saved <= 60 ? saved : 34;
    } catch {
      return 34;
    }
  });
  const resize = (width: number) => {
    const next = Math.max(22, Math.min(60, width));
    setListWidth(next);
    try {
      localStorage.setItem('rig:queue-width', String(next));
    } catch {
      /* Storage may be disabled. */
    }
  };
  const view = route.page as QueueView;
  const selected = state.entries.find((entry) => ref(entry.item) === route.selected);
  const selectedKey = selected ? ref(selected.item) : '';
  const selectedItem = selected?.item;
  const selectedRef = useRef(selectedItem);
  useEffect(() => {
    selectedRef.current = selectedItem;
  }, [selectedItem]);
  const logged = useRef('');
  const entries = useMemo(
    () => filterEntries(state.entries, view, route.query),
    [state.entries, view, route.query],
  );
  const all = state.entries.filter((entry) => inView(entry, view));
  const repos = [...new Set(all.map((entry) => entry.item.repo))].sort();
  const activePrs = state.entries.filter((entry) => inView(entry, 'inbox'));
  const { perform } = state;

  useEffect(() => {
    if (!selectedKey || state.pending) return;
    const current = selectedRef.current;
    if (!current || logged.current === selectedKey) return;
    logged.current = selectedKey;
    void perform('/interact', {
      repo: current.repo,
      number: current.number,
      head: current.head,
      action: 'opened',
      note: '',
    }).then((saved) => {
      if (saved && selectedRef.current && ref(selectedRef.current) === selectedKey) {
        void perform('/watch', { repo: current.repo, number: current.number });
      }
    });
  }, [selectedKey, perform, state.pending]);
  useEffect(() => {
    const timer = setInterval(() => {
      const current = selectedRef.current;
      if (!document.hidden && current && current.state === 'OPEN')
        void perform('/watch', { repo: current.repo, number: current.number });
    }, 30000);
    return () => clearInterval(timer);
  }, [perform]);

  const select = useCallback(
    (entry: Entry) => navigate(itemUrl(view, entry.item.repo, entry.item.number, route.query)),
    [view, route.query],
  );
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      const target = event.target;
      if (
        (target instanceof Element && target.closest('dialog')) ||
        event.ctrlKey ||
        event.metaKey ||
        event.altKey ||
        target instanceof HTMLInputElement ||
        target instanceof HTMLTextAreaElement ||
        target instanceof HTMLSelectElement ||
        (target instanceof HTMLElement && target.isContentEditable)
      )
        return;
      if (event.key === '/') {
        event.preventDefault();
        document.getElementById('queue-search')?.focus();
      }
      if (!['j', 'k'].includes(event.key) || !entries.length) return;
      event.preventDefault();
      const index = entries.findIndex((entry) => ref(entry.item) === route.selected);
      const next =
        entries[Math.min(entries.length - 1, Math.max(0, index + (event.key === 'j' ? 1 : -1)))];
      if (next) select(next);
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [entries, route.selected, select]);

  return (
    <section className="triage-page" aria-labelledby="queue-title">
      <div className="page-heading">
        <div>
          <span className="eyebrow">Your development estate</span>
          <h1 id="queue-title">
            {titles[view]} <span>{all.length}</span>
          </h1>
          <p>
            {view === 'pulls' || view === 'inbox'
              ? 'New work and new changes that need your attention.'
              : view === 'issues'
                ? 'Find the next useful action across your repositories.'
                : view === 'waiting'
                  ? 'Decisions made. Select an item to watch, or refresh for updates.'
                  : view === 'snoozed'
                    ? 'Set aside until you explicitly resume it.'
                    : 'Archived, merged and closed work. Your history stays intact.'}
          </p>
        </div>
        <Button
          size="sm"
          variant="inverse"
          className="quiet-button refresh-button"
          pending={state.pending === '/refresh'}
          pendingLabel="Refreshing managed repositories"
          disabled={Boolean(state.pending && state.pending !== '/refresh')}
          onClick={() => state.perform('/refresh', {}, 'All managed repositories refreshed.')}
        >
          <Icon name="refresh" />
          Refresh estate
        </Button>
      </div>
      {view === 'pulls' || view === 'inbox' ? (
        <nav className="readiness-strip" aria-label="Filter by readiness">
          <button
            className={!route.query.get('status') && !route.query.get('read') ? 'selected' : ''}
            onClick={() =>
              navigate(
                `${location.pathname}${route.query.get('repo') ? '?repo=' + encodeURIComponent(route.query.get('repo')!) : ''}`,
              )
            }
          >
            All inbox <span>{activePrs.length}</span>
          </button>
          <button
            className={route.query.get('read') === 'unread' ? 'selected' : ''}
            onClick={() =>
              updateQuery('read', route.query.get('read') === 'unread' ? '' : 'unread')
            }
          >
            Unread <span>{activePrs.filter(isUnread).length}</span>
          </button>
          {readiness.map((label, index) => (
            <button
              key={label}
              className={route.query.get('status') === String(index) ? 'selected' : ''}
              onClick={() => updateQuery('status', String(index))}
            >
              <span className={`status-dot status-${index}`} />
              {label}
              <span>{activePrs.filter((entry) => entry.item.readiness === index).length}</span>
            </button>
          ))}
        </nav>
      ) : null}
      <div className="queue-tools">
        <div className="search-field">
          <Icon name="search" />
          <Input
            id="queue-search"
            aria-label="Search queue"
            placeholder="Search titles, repositories or #number…"
            value={route.query.get('q') || ''}
            onChange={(event) => updateQuery('q', event.target.value, true)}
          />
          <kbd>/</kbd>
        </div>
        <label className="select-field">
          <span>Repository</span>
          <select
            aria-label="Repository"
            value={route.query.get('repo') || ''}
            onChange={(event) => updateQuery('repo', event.target.value)}
          >
            <option value="">All repositories</option>
            {repos.map((repo) => (
              <option key={repo}>{repo}</option>
            ))}
          </select>
        </label>
      </div>
      <div className="queue-status">
        <span>
          {entries.length} {entries.length === 1 ? 'item' : 'items'}
          {entries.length !== all.length ? ` of ${all.length}` : ''}
          <span className="status-separator">/</span>Priority → readiness → size → age
        </span>
        <span>
          {state.pending === '/watch'
            ? 'Checking GitHub…'
            : state.checked
              ? `${state.checkedScope === 'estate' ? 'Estate refreshed' : 'Selected checked'} ${when(state.checked)}`
              : 'Saved queue'}
          <span className="keyboard-hint">j / k to navigate</span>
        </span>
      </div>
      {state.error ? (
        <div role="alert" className="operation-message error-message">
          <strong>Could not complete the operation.</strong> {state.error} Your saved history is
          retained.
        </div>
      ) : null}
      {state.notice ? (
        <p role="status" className="operation-message success-message">
          {state.notice}
        </p>
      ) : null}
      <div
        ref={columns}
        className="triage-columns"
        style={{ gridTemplateColumns: `minmax(240px, ${listWidth}%) 8px minmax(0, 1fr)` }}
      >
        <div className="queue-list" aria-label="Triage queue" aria-busy={state.loading}>
          {state.loading ? (
            <div className="empty-state">Loading your saved queue…</div>
          ) : (
            <ol>
              {entries.map((entry, index) => (
                <li key={ref(entry.item)}>
                  <a
                    href={itemUrl(view, entry.item.repo, entry.item.number, route.query)}
                    aria-current={route.selected === ref(entry.item) ? 'true' : undefined}
                    onClick={(event) => {
                      if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
                      event.preventDefault();
                      select(entry);
                    }}
                    className={`queue-row ${isUnread(entry) ? 'is-unread' : 'is-read'}`}
                  >
                    <span className="queue-rank">
                      {isUnread(entry) ? (
                        <span className="unread-dot" aria-label="Unread" />
                      ) : (
                        index + 1
                      )}
                    </span>
                    <div className="queue-row-content">
                      <div className="queue-row-title">
                        <Icon name={entry.item.kind === 'pr' ? 'pull' : 'issue'} />
                        <strong>{entry.item.title}</strong>
                        {entry.item.priority < 4 ? (
                          <Badge accent={entry.item.priority === 0 ? 'danger' : 'quiet'}>
                            P{entry.item.priority}
                          </Badge>
                        ) : null}
                      </div>
                      <div className="queue-row-repo">
                        {entry.item.repo}
                        <span>#{entry.item.number}</span>
                        <time dateTime={entry.item.created}>{age(entry.item.created)}</time>
                      </div>
                      <div className="queue-row-state">
                        <span className={`status-dot status-${entry.item.readiness}`} />
                        <span>
                          {!['inbox', 'pulls', 'issues'].includes(view)
                            ? reviewState(entry)
                            : entry.item.kind === 'pr'
                              ? readiness[entry.item.readiness]
                              : reviewState(entry)}
                        </span>
                        {entry.item.kind === 'pr' ? (
                          <span>{entry.item.lines.toLocaleString()} lines</span>
                        ) : null}
                        {entry.events.some((event) => event.action === 'note') ? (
                          <span className="has-notes">Has notes</span>
                        ) : null}
                      </div>
                    </div>
                  </a>
                </li>
              ))}
            </ol>
          )}
          {!state.loading && !entries.length ? (
            <div className="empty-state">
              <Icon name="queue" />
              <h2>{all.length ? 'No matching items' : 'This queue is clear'}</h2>
              <p>
                {all.length
                  ? 'Try a different search or repository filter.'
                  : 'Refresh the estate to discover new work.'}
              </p>
              {all.length ? (
                <button className="text-button" onClick={() => navigate(`/triage/${view}`)}>
                  Clear filters
                </button>
              ) : null}
            </div>
          ) : null}
        </div>
        <div
          className="column-resizer"
          role="separator"
          tabIndex={0}
          aria-label="Resize item list"
          aria-orientation="vertical"
          aria-valuemin={22}
          aria-valuemax={60}
          aria-valuenow={Math.round(listWidth)}
          onDoubleClick={() => resize(34)}
          onKeyDown={(event) => {
            if (['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) {
              event.preventDefault();
              resize(
                event.key === 'Home'
                  ? 22
                  : event.key === 'End'
                    ? 60
                    : listWidth + (event.key === 'ArrowLeft' ? -2 : 2),
              );
            }
          }}
          onPointerDown={(event) => {
            event.currentTarget.setPointerCapture(event.pointerId);
            event.preventDefault();
          }}
          onPointerMove={(event) => {
            if (!event.currentTarget.hasPointerCapture(event.pointerId)) return;
            const bounds = columns.current?.getBoundingClientRect();
            if (bounds) resize(((event.clientX - bounds.left) / bounds.width) * 100);
          }}
          onPointerUp={(event) => {
            if (event.currentTarget.hasPointerCapture(event.pointerId))
              event.currentTarget.releasePointerCapture(event.pointerId);
          }}
        />
        {selected ? (
          <Detail
            key={ref(selected.item)}
            entry={selected}
            state={state}
            allActivity={route.query.get('activity') === 'all'}
          />
        ) : (
          <div className="detail-placeholder">
            <Icon name="pull" />
            <h2>{route.selected ? 'Item not in the saved queue' : 'Choose your next review'}</h2>
            <p>
              {route.selected
                ? 'Refresh the estate to fetch this item, or select another from the queue.'
                : 'Select a PR to see the current head, record a decision and follow what changes.'}
            </p>
            {entries[0] ? (
              <Button variant="primary" size="sm" onClick={() => select(entries[0]!)}>
                Start with the first item <Icon name="arrow" />
              </Button>
            ) : null}
          </div>
        )}
      </div>
    </section>
  );
}
