import type { IndexShellGroup, IndexShellPage } from '@rtkelly-labs/design-system';
import { forwardRef } from 'react';
import type { AnchorHTMLAttributes } from 'react';
import { Icon } from './Icon';
import type { IconName } from './Icon';
import { inView } from './model';
import type { Entry } from './model';
import { navigate, OPS_TITLES, queueUrl } from './router';
import type { OpsPage, Page, Route } from './router';

/** An icon the menu can draw, which it does by passing a class. */
const icon = (name: IconName) =>
  function MenuIcon({ className }: { className?: string }) {
    return (
      <span className={className}>
        <Icon name={name} />
      </span>
    );
  };
const icons = {
  alert: icon('alert'),
  book: icon('book'),
  check: icon('check'),
  clock: icon('clock'),
  external: icon('external'),
  folder: icon('folder'),
  grid: icon('grid'),
  history: icon('history'),
  issue: icon('issue'),
  link: icon('link'),
  queue: icon('queue'),
  review: icon('review'),
  search: icon('search'),
  stack: icon('stack'),
};

const OPS_ICONS: Record<OpsPage, keyof typeof icons> = {
  ops: 'alert',
  'ops-jobs': 'clock',
  'ops-runs': 'history',
  'ops-telemetry': 'search',
  'ops-decisions': 'review',
  'ops-trim': 'folder',
  'ops-explore': 'link',
};

/** The menu entry a page is found under. */
export function menuId(page: Page): string | undefined {
  if (page === 'missing') return undefined;
  if (page === 'pulls') return 'inbox';
  if (page === 'history') return 'done';
  return page;
}

/** Every place in rig. Triage keeps the queue's repository. */
export function destinations(route: Route, entries: Entry[]): IndexShellGroup[] {
  const queue = (
    page: 'inbox' | 'issues' | 'waiting' | 'snoozed' | 'done',
    label: string,
    name: keyof typeof icons,
    keywords?: string,
  ): IndexShellPage => ({
    id: page,
    label,
    href: queueUrl(page, route.repository),
    icon: icons[name],
    note:
      entries.filter(
        (entry) => (!route.repository || entry.item.repo === route.repository) && inView(entry, page),
      ).length || undefined,
    keywords,
  });
  const repositories = [...new Set(entries.map((entry) => entry.item.repo))].sort();
  return [
    {
      label: 'Triage',
      items: [
        queue('inbox', 'Inbox', 'queue', 'review pull requests prs'),
        queue('issues', 'Issues', 'issue'),
        queue('waiting', 'Waiting', 'history'),
        queue('snoozed', 'Snoozed', 'clock'),
        queue('done', 'Done', 'check', 'history archived'),
        { id: 'tabs', label: 'Chrome tabs', href: '/triage/tabs', icon: icons.external },
      ],
    },
    {
      label: 'Operations',
      items: (Object.keys(OPS_TITLES) as OpsPage[]).map((page) => ({
        id: page,
        label: OPS_TITLES[page],
        href: page === 'ops' ? '/ops' : page.replace('ops-', '/ops/'),
        icon: icons[OPS_ICONS[page]],
      })),
    },
    {
      label: 'Estate',
      items: [
        { id: 'estate', label: 'Repositories', href: '/estate', icon: icons.folder, keywords: 'graph connectivity' },
        { id: 'operations', label: 'Estate operations', href: '/estate/operations', icon: icons.clock, keywords: 'backup' },
      ],
    },
    {
      label: 'Library',
      items: [
        { id: 'studio', label: 'Asset studio', href: '/studio', icon: icons.grid, keywords: 'design images' },
        { id: 'references', label: 'UI references', href: '/triage/references', icon: icons.book, keywords: 'design' },
        { id: 'c4', label: 'C4 architecture', href: '/c4/', icon: icons.stack, keywords: 'diagram' },
      ],
    },
    // Too many to list unasked, so they only answer a search.
    ...(repositories.length
      ? [
          {
            label: 'Repository inboxes',
            searchOnly: true,
            items: repositories.map((repo) => ({
              id: `repo:${repo}`,
              label: repo,
              href: queueUrl('inbox', repo),
              icon: icons.folder,
            })),
          },
        ]
      : []),
  ];
}

/** The design system's links, given to rig's router. The C4 viewer is its own document, so it is a full load. */
export const RouterLink = forwardRef<HTMLAnchorElement, AnchorHTMLAttributes<HTMLAnchorElement> & { href: string }>(
  function RouterLink({ href, onClick, children, ...props }, ref) {
    return (
      <a
        ref={ref}
        href={href}
        {...props}
        onClick={(event) => {
          onClick?.(event);
          if (event.defaultPrevented || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
          if (!href.startsWith('/') || href.startsWith('/c4')) return;
          event.preventDefault();
          navigate(href);
        }}
      >
        {children}
      </a>
    );
  },
);
