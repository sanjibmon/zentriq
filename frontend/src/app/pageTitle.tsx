import { createContext, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';

const Title = createContext<string | null>(null);
const SetTitle = createContext<((t: string | null) => void) | null>(null);

/** The title of the open page, reported by PageHead, for the breadcrumbs and the browser tab. */
export function PageTitleProvider({ children }: { children: ReactNode }) {
  const [title, setTitle] = useState<string | null>(null);
  const set = useMemo(() => (t: string | null) => setTitle(t), []);
  return <SetTitle.Provider value={set}><Title.Provider value={title}>{children}</Title.Provider></SetTitle.Provider>;
}
export const usePageTitle = () => useContext(Title);
export function useReportPageTitle(title: string) {
  const set = useContext(SetTitle);
  useEffect(() => { set?.(title); return () => set?.(null); }, [set, title]);
}
