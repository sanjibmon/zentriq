import { api } from '../../api/client';
import type { Asset, Paged } from '../../api/types';

type Params = Record<string, string | number | boolean | undefined | null>;

/** The device list a device was opened from, so its page can step to the previous and next device of that list. */
export interface BrowseList {
  /** The list's page (for example /assets); devices open at path/id. */
  path: string;
  /** The list's filters and sort, without page and pageSize. */
  params: Params;
  page: number;
  pageSize: number;
  total: number;
  ids: string[];
  names: string[];
}

const KEY = 'zentriq.deviceBrowse';
const nameOf = (a: Asset) => a.hostname ?? a.ip ?? a.serialNumber ?? 'Device';

export function saveBrowse(list: Omit<BrowseList, 'ids' | 'names'>, rows: Asset[]) {
  try { sessionStorage.setItem(KEY, JSON.stringify({ ...list, ids: rows.map((r) => r.id), names: rows.map(nameOf) })); } catch { /* storage unavailable */ }
}

export function loadBrowse(path: string): BrowseList | null {
  try {
    const v = JSON.parse(sessionStorage.getItem(KEY) ?? 'null') as BrowseList | null;
    return v && v.path === path && Array.isArray(v.ids) ? v : null;
  } catch { return null; }
}

/** Loads another page of the same list (same filters and sort) and remembers it. */
export async function browsePage(list: BrowseList, page: number): Promise<BrowseList> {
  const r = await api.get<Paged<Asset>>('/assets', { ...list.params, page, pageSize: list.pageSize });
  const next: BrowseList = { ...list, page, total: r.total, ids: r.items.map((a) => a.id), names: r.items.map(nameOf) };
  try { sessionStorage.setItem(KEY, JSON.stringify(next)); } catch { /* storage unavailable */ }
  return next;
}
