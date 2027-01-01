// What the licence and the user's permissions mean for one page. The server enforces both on every request
// (RequireModule, RequireAuthorization); this only decides what the console shows.
import type { LicenseSummary, SectionInfo } from '../api/types';
import type { NavItem } from './nav';

export type Can = (permission: string) => boolean;

const sectionOf = (lic: LicenseSummary, item: NavItem): SectionInfo | undefined => lic.sections?.find((s) => s.id === item.section);

/**
 * The section that keeps this page closed: not installed on this server, or not in the licence. Null when the page opens.
 * While all features are off (trial or licence expired) pages are not locked one by one: the strip at the top explains it.
 */
export function closedSection(lic: LicenseSummary, item: NavItem): SectionInfo | null {
  if (item.admin) return null;
  const sec = sectionOf(lic, item);
  return sec && (!sec.installed || (lic.featuresEnabled && !sec.enabled)) ? sec : null;
}

/** Whether the user's role includes the page. */
export const permitted = (item: NavItem, can: Can) => (!item.permission || can(item.permission)) && (!item.anyPermission || item.anyPermission.some(can));

export interface NavState {
  /** open: normal link. locked: visible with a lock. hidden: no permission, or its section is not installed on this server. */
  state: 'open' | 'locked' | 'hidden';
  /** Short label next to the lock: what the page is sold with. */
  offer?: string;
  /** The explanation (tooltip and screen readers). */
  why?: string;
}

export function navState(lic: LicenseSummary, item: NavItem, can: Can): NavState {
  if (!permitted(item, can)) return { state: 'hidden' };
  const sec = sectionOf(lic, item);
  if (!item.admin && sec && !sec.installed) return { state: 'hidden' };
  if (closedSection(lic, item)) {
    if (sec?.offer === 'addon') return { state: 'locked', offer: 'Add-on', why: 'Not included in your license: needs the add-on' };
    const edition = sec?.offer === 'standard' ? 'Standard' : 'Advanced';
    return { state: 'locked', offer: edition, why: `Not included in your license: requires the ${edition} edition` };
  }
  // A licence with its own module list can include a section only in part: the server refuses the modules it leaves out.
  if (item.module && lic.featuresEnabled && !lic.modules.includes('*') && !lic.modules.includes(item.module))
    return { state: 'locked', offer: 'Upgrade', why: 'Not included in your license' };
  return { state: 'open' };
}
