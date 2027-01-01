import { beforeEach, describe, expect, it } from 'vitest';
import { drillDown, keepDeviceFilter, listFilter, readDeviceFilter, setDeviceFilter, takesDeviceFilter } from './deviceFilter';

const at = (p: string) => window.history.replaceState(null, '', p);
beforeEach(() => at('/'));
const F = { deviceDepartment: 'd1', deviceOs: 'windows' };

describe('device filter in addresses', () => {
  it('is written, read and removed without touching other parameters', () => {
    const to = setDeviceFilter('/vulnerabilities?tab=findings&severity=high', F);
    expect(to).toBe('/vulnerabilities?tab=findings&severity=high&deviceDepartment=d1&deviceOs=windows');
    expect(readDeviceFilter(to.split('?')[1]!)).toEqual(F);
    expect(setDeviceFilter(to, {})).toBe('/vulnerabilities?tab=findings&severity=high');
  });
  it('goes along to lists that take it, and only there', () => {
    expect(drillDown('/assets?facet=os&value=A%20%26%20B', F)).toBe('/assets?facet=os&value=A+%26+B&deviceDepartment=d1&deviceOs=windows');
    for (const p of ['/modules/licenses?tab=products', '/modules/webapps?tab=apps', '/discovery', '/audit', '/modules/patch?tab=deployments', '/security-pack/usb?tab=policy', '/assets/123']) expect([p, drillDown(p, F)]).toEqual([p, p]);
    expect(drillDown('/agents', {})).toBe('/agents');
    expect(takesDeviceFilter('/modules/patch?tab=devices')).toBe(true);
  });
  it('stays when a page opens another of its tabs, and goes with the plain address', () => {
    at('/vulnerabilities?deviceOs=linux');
    expect(keepDeviceFilter('/vulnerabilities?tab=findings')).toBe('/vulnerabilities?tab=findings&deviceOs=linux');
    expect(keepDeviceFilter('/vulnerabilities')).toBe('/vulnerabilities');
    expect(keepDeviceFilter('/assets?q=x')).toBe('/assets?q=x');
    expect(keepDeviceFilter('/vulnerabilities?deviceOs=windows')).toBe('/vulnerabilities?deviceOs=windows');
  });
  it('is added to the list requests of the page, never to others', () => {
    at('/vulnerabilities?tab=findings&deviceOs=linux');
    expect(listFilter('/vulnerabilities/findings')).toEqual({ deviceOs: 'linux' });
    for (const p of ['/vulnerabilities/settings', '/dashboard/filters', '/system/notifications', '/assets/123', '/departments']) expect([p, listFilter(p)]).toEqual([p, {}]);
    at('/dashboards/executive?deviceOs=linux'); expect(listFilter('/agents/summary')).toEqual({});
    at('/modules/patch?tab=policies&deviceOs=linux'); expect(listFilter('/patches/summary')).toEqual({});
  });
});
