import { lazy, type ComponentType, type LazyExoticComponent } from 'react';

const RELOADED = 'zq.chunk.reloaded';

/**
 * Loads a page's script. After an upgrade a browser tab still runs the previous console, whose page files are gone from
 * the server: the first failure reloads the console (once a minute at most) and the tab continues on the new version.
 * When the file still cannot be loaded, the error reaches the page's error boundary.
 */
export async function loadChunk<T>(load: () => Promise<T>, reload: () => void = () => window.location.reload()): Promise<T> {
  try {
    return await load();
  } catch (e) {
    let last = 0;
    try { last = Number(sessionStorage.getItem(RELOADED) ?? 0); } catch { throw e; }
    if (Date.now() - last < 60_000) throw e;
    try { sessionStorage.setItem(RELOADED, String(Date.now())); } catch { throw e; }
    reload();
    return new Promise<T>(() => undefined);   // the page is being replaced
  }
}

type PageOf<C> = C extends ComponentType<infer P> ? ComponentType<P> : never;

/** A page component in a file of its own, downloaded when the page is first opened. */
export function lazyPage<M, K extends keyof M>(load: () => Promise<M>, name: K): LazyExoticComponent<PageOf<M[K]>> {
  return lazy(async () => ({ default: (await loadChunk(load))[name] as PageOf<M[K]> }));
}
