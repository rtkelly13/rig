import { useMemo, useSyncExternalStore } from 'react';
export type Page = 'estate' | 'studio' | 'optical' | 'missing';
export interface Route { page: Page; query: URLSearchParams }
export function parseRoute(value: string): Route {
  const url = new URL(value, 'http://rig.local');
  const name = url.pathname === '/' || url.pathname === '/index.html' ? 'estate' : url.pathname.slice(1);
  return { page: ['estate', 'studio', 'optical'].includes(name) ? name as Page : 'missing', query: url.searchParams };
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
