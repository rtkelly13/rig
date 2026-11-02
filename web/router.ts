import { useMemo, useSyncExternalStore } from 'react';

export type QueueView = 'inbox' | 'pulls' | 'issues' | 'waiting' | 'snoozed' | 'done' | 'history';
export type Page = QueueView | 'references' | 'estate' | 'studio' | 'optical' | 'missing';
export interface Route {
  page: Page;
  selected: string;
  query: URLSearchParams;
}

export function parseRoute(value: string): Route {
  const url = new URL(value, 'http://rig.local');
  let parts: string[];
  try {
    parts = url.pathname.split('/').filter(Boolean).map(decodeURIComponent);
  } catch {
    return { page: 'missing', selected: '', query: url.searchParams };
  }
  if (!parts.length || url.pathname === '/index.html')
    return { page: 'inbox', selected: '', query: url.searchParams };
  if (['estate', 'studio', 'optical'].includes(parts[0] ?? '') && parts.length === 1) {
    return { page: parts[0] as Page, selected: '', query: url.searchParams };
  }
  const page = parts[1] || 'inbox';
  if (
    parts[0] !== 'triage' ||
    !['inbox', 'pulls', 'issues', 'waiting', 'snoozed', 'done', 'history', 'references'].includes(page) ||
    (parts.length !== 2 && parts.length !== 1 && parts.length !== 5) ||
    (page === 'references' && parts.length > 2)
  ) {
    return { page: 'missing', selected: '', query: url.searchParams };
  }
  const selected = parts.length === 5 ? `${parts[2]}/${parts[3]}#${parts[4]}` : '';
  return { page: page as Page, selected, query: url.searchParams };
}

export function itemUrl(
  page: QueueView,
  repo: string,
  number: number,
  query = new URLSearchParams(),
): string {
  const suffix = query.size ? `?${query}` : '';
  return `/triage/${page}/${repo}/${number}${suffix}`;
}

export function navigate(value: string, replace = false): void {
  if (`${location.pathname}${location.search}` === value) return;
  history[replace ? 'replaceState' : 'pushState'](null, '', value);
  window.dispatchEvent(new PopStateEvent('popstate'));
}

const subscribe = (listener: () => void) => {
  window.addEventListener('popstate', listener);
  return () => window.removeEventListener('popstate', listener);
};
const snapshot = () => `${location.pathname}${location.search}`;
export function useRoute(): Route {
  const value = useSyncExternalStore(subscribe, snapshot);
  return useMemo(() => parseRoute(value), [value]);
}

export function updateQuery(name: string, value: string, replace = false): void {
  const query = new URLSearchParams(location.search);
  value ? query.set(name, value) : query.delete(name);
  navigate(`${location.pathname}${query.size ? `?${query}` : ''}`, replace);
}
