import { useEffect, useState } from 'react';

const matches = (q: string) => typeof window.matchMedia === 'function' && window.matchMedia(q).matches;

/** True while the media query matches. */
export function useMedia(query: string): boolean {
  const [on, setOn] = useState(() => matches(query));
  useEffect(() => {
    if (typeof window.matchMedia !== 'function') return;
    const m = window.matchMedia(query);
    const f = () => setOn(m.matches);
    f();
    m.addEventListener('change', f);
    return () => m.removeEventListener('change', f);
  }, [query]);
  return on;
}
