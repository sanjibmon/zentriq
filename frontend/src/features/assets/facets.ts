// Links from charts to the device list (used by the Dashboard and the dashboards of phase 3).
import type { KC } from '../../api/types';
import type { Slice } from '../../components/charts';

/** Key of the bar that adds up the smaller values. A department, location or system can itself have the name "Other". */
const REST = '\u2026rest';

/** A row of the overview as a bar. */
const kcSlice = (r: KC, label: (k: string) => string, color?: (k: string) => string | undefined): Slice =>
  (r.rest ? { key: REST, label: 'All others', value: r.count } : { key: r.key, label: label(r.key), value: r.count, color: color?.(r.key) });

/** The rows of the overview as bars, the added-up rest last. */
export const kcSlices = (rows: KC[], label: (k: string) => string, color?: (k: string) => string | undefined): Slice[] =>
  [...rows.filter((r) => !r.rest), ...rows.filter((r) => r.rest)].map((r) => kcSlice(r, label, color));

export const facet = (f: string, value: string, label: string) => `/assets?facet=${encodeURIComponent(f)}&value=${encodeURIComponent(value)}&label=${encodeURIComponent(label)}`;

/** The devices behind one bar of a chart made with kcSlices. */
export const facetOf = (f: string, s: Slice, prefix: string) =>
  (s.key === REST ? `${facet(f, 'Other', `${prefix}: ${s.label}`)}&rest=true` : facet(f, s.key, `${prefix}: ${s.label}`) + (s.key === 'Other' ? '&rest=false' : ''));
