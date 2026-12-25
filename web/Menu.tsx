import { useEffect, useRef, useState } from 'react';
import type { KeyboardEvent, MouseEvent } from 'react';
import { Icon } from './Icon';
import type { IconName } from './Icon';
import { inView } from './model';
import type { Entry } from './model';
import { navigate, OPS_TITLES, queueUrl } from './router';
import type { OpsPage, Route } from './router';

interface Destination {
  label: string;
  href: string;
  icon: IconName;
  current?: boolean;
  count?: number;
  /** Words that find it besides its label and group. */
  also?: string;
  /** Another document, not a page of the SPA. */
  external?: boolean;
}
interface Group {
  name: string;
  items: Destination[];
}

const OPS_ICONS: Record<OpsPage, IconName> = {
  ops: 'alert',
  'ops-jobs': 'clock',
  'ops-runs': 'history',
  'ops-telemetry': 'search',
  'ops-decisions': 'review',
  'ops-trim': 'folder',
};

/** Every place in rig, ordered so the menu's two columns come out even. Triage keeps the queue's repository. */
function destinations(route: Route, entries: Entry[]): Group[] {
  const queue = (
    page: 'inbox' | 'issues' | 'waiting' | 'snoozed' | 'done',
    label: string,
    icon: IconName,
    alias = '',
  ): Destination => ({
    label,
    icon,
    href: queueUrl(page, route.repository),
    current: route.page === page || route.page === alias,
    count: entries.filter(
      (entry) => (!route.repository || entry.item.repo === route.repository) && inView(entry, page),
    ).length,
  });
  return [
    {
      name: 'Triage',
      items: [
        { ...queue('inbox', 'Inbox', 'queue', 'pulls'), also: 'review pull requests prs' },
        queue('issues', 'Issues', 'issue'),
        queue('waiting', 'Waiting', 'history'),
        queue('snoozed', 'Snoozed', 'clock'),
        { ...queue('done', 'Done', 'check', 'history'), also: 'history archived' },
        { label: 'Chrome tabs', href: '/triage/tabs', icon: 'external', current: route.page === 'tabs' },
      ],
    },
    {
      name: 'Estate',
      items: [
        { label: 'Repositories', href: '/estate', icon: 'folder', current: route.page === 'estate', also: 'graph connectivity' },
        { label: 'Estate operations', href: '/estate/operations', icon: 'clock', current: route.page === 'operations', also: 'backup' },
      ],
    },
    {
      name: 'Operations',
      items: (Object.keys(OPS_TITLES) as OpsPage[]).map((page) => ({
        label: OPS_TITLES[page],
        href: page === 'ops' ? '/ops' : page.replace('ops-', '/ops/'),
        icon: OPS_ICONS[page],
        current: route.page === page,
      })),
    },
    {
      name: 'Library',
      items: [
        { label: 'Asset studio', href: '/studio', icon: 'grid', current: route.page === 'studio', also: 'design images' },
        { label: 'UI references', href: '/triage/references', icon: 'book', current: route.page === 'references', also: 'design' },
        { label: 'C4 architecture', href: '/c4/', icon: 'stack', external: true, also: 'diagram' },
      ],
    },
  ];
}

/** The groups holding every typed word. Repositories are too many to list unasked, so they only answer a search. */
function search(groups: Group[], entries: Entry[], text: string): Group[] {
  const words = text.toLowerCase().split(/\s+/).filter(Boolean);
  if (!words.length) return groups;
  const repositories = [...new Set(entries.map((entry) => entry.item.repo))].sort();
  return [
    ...groups,
    {
      name: 'Repository inboxes',
      items: repositories.map((repo): Destination => ({ label: repo, href: queueUrl('inbox', repo), icon: 'folder' })),
    },
  ]
    .map((group) => ({
      ...group,
      items: group.items.filter((item) => {
        const haystack = `${group.name} ${item.label} ${item.also ?? ''}`.toLowerCase();
        return words.every((word) => haystack.includes(word));
      }),
    }))
    .filter((group) => group.items.length);
}

const isMac = /Mac|iPhone|iPad/.test(navigator.platform);

/** Rig's only navigation: one control that says where you are and opens everywhere else. */
export function Menu({
  route,
  entries,
  environment,
  theme,
  onThemeChange,
}: {
  route: Route;
  entries: Entry[];
  environment: string;
  theme: 'midnight' | 'sketch';
  onThemeChange: (theme: 'midnight' | 'sketch') => void;
}) {
  const dialog = useRef<HTMLDialogElement>(null);
  const field = useRef<HTMLInputElement>(null);
  const [open, setOpen] = useState(false);
  const [text, setText] = useState('');
  const all = destinations(route, entries);
  const groups = search(all, entries, text);
  const first = text.trim() ? groups[0]?.items[0] : undefined;
  const here = all.find((group) => group.items.some((item) => item.current));
  const page = here?.items.find((item) => item.current);
  const otherTheme = theme === 'midnight' ? 'sketch' : 'midnight';

  useEffect(() => {
    const onKey = (event: globalThis.KeyboardEvent) => {
      const command = isMac ? event.metaKey && !event.ctrlKey : event.ctrlKey && !event.metaKey;
      if (!command || event.altKey || event.shiftKey || event.key.toLowerCase() !== 'k') return;
      event.preventDefault();
      if (dialog.current?.open) dialog.current.close();
      // Another modal keeps the page until it is closed.
      else if (!document.querySelector('dialog[open], [role="dialog"]')) show();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);
  // Back and forward move the page under an open menu, so the menu goes.
  useEffect(() => dialog.current?.close(), [route]);

  function show() {
    setText('');
    setOpen(true);
    dialog.current?.showModal();
    // On a touch screen the field would raise the keyboard over the list.
    if (window.matchMedia('(pointer: coarse)').matches) dialog.current?.focus();
    else field.current?.focus();
  }
  function follow(event: MouseEvent, item: Destination) {
    if (item.external || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    dialog.current?.close();
    navigate(item.href);
  }
  // Up and down walk the links from the field and back; typing on a link returns to the field.
  function onKeyDown(event: KeyboardEvent<HTMLDialogElement>) {
    const links = [...event.currentTarget.querySelectorAll<HTMLAnchorElement>('nav a')];
    const at = links.indexOf(document.activeElement as HTMLAnchorElement);
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault();
      const next = at + (event.key === 'ArrowDown' ? 1 : -1);
      if (next < 0) field.current?.focus();
      else links[Math.min(next, links.length - 1)]?.focus();
    } else if (event.key === 'Enter' && event.target === field.current) {
      event.preventDefault();
      if (first) links[0]?.click();
    } else if (at >= 0 && event.key.length === 1 && event.key !== ' ' && !event.ctrlKey && !event.metaKey && !event.altKey)
      field.current?.focus();
  }

  return (
    <header className="app-bar">
      <button
        className="menu-trigger"
        aria-label={page ? `Rig menu, ${here?.name}, ${page.label}` : 'Rig menu'}
        aria-haspopup="dialog"
        aria-expanded={open}
        aria-keyshortcuts={isMac ? 'Meta+K' : 'Control+K'}
        onClick={show}
      >
        <Icon name="menu" />
        <strong translate="no">[ RIG ]</strong>
        {page ? (
          <span>
            {here?.name} / {page.label}
          </span>
        ) : null}
        <kbd>{isMac ? '⌘\u00a0K' : 'Ctrl\u00a0K'}</kbd>
      </button>
      {/* A preview must not pass for the real thing, so it is the one state the bar shows. */}
      {environment === 'Preview' ? <span className="app-preview">Preview</span> : null}
      <dialog
        ref={dialog}
        className="rig-menu"
        aria-label="Rig menu"
        tabIndex={-1}
        onKeyDown={onKeyDown}
        onClose={() => setOpen(false)}
        // The panel's own content covers all of it, so a click on the dialog itself is on the backdrop.
        onClick={(event) => {
          if (event.target === event.currentTarget) event.currentTarget.close();
        }}
      >
        <div className="menu-panel">
          <div className="menu-search">
            <Icon name="search" />
            {/* Not type="search": there the first Escape clears the text, and one press should close the menu. */}
            <input
              ref={field}
              type="text"
              enterKeyHint="go"
              name="rig-menu-search"
              aria-label="Find a page or repository"
              placeholder="Find a page or repository…"
              autoComplete="off"
              spellCheck={false}
              value={text}
              onChange={(event) => setText(event.target.value)}
            />
            <button className="menu-close" aria-label="Close menu" onClick={() => dialog.current?.close()}>
              Close
            </button>
          </div>
          <nav aria-label="Rig pages" data-searching={text.trim() ? '' : undefined}>
            {groups.map((group) => (
              <section key={group.name}>
                <h2>{group.name}</h2>
                {group.items.map((item) => (
                  <a
                    key={item.href}
                    href={item.href}
                    aria-label={item.label}
                    aria-current={item.current ? 'page' : undefined}
                    data-first={item === first ? '' : undefined}
                    onClick={(event) => follow(event, item)}
                  >
                    <Icon name={item.icon} />
                    <span>{item.label}</span>
                    {item.count ? <small>{item.count}</small> : null}
                  </a>
                ))}
              </section>
            ))}
          </nav>
          <p className="menu-status" role="status">
            {text.trim() && !groups.length ? `Nothing in rig matches “${text.trim()}”.` : ''}
          </p>
          <div className="menu-footer">
            <span>{environment}</span>
            <button onClick={() => onThemeChange(otherTheme)}>
              <Icon name="contrast" />
              Use the {otherTheme} theme
            </button>
          </div>
        </div>
      </dialog>
    </header>
  );
}
