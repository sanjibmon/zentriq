import { useEffect } from 'react';
import { useRouter } from '../../app/router';
import { EmptyState } from '../../components/ds';
import { PageHead } from '../../components/ui';
import { useMyDashboards } from './parts';

/** /dashboards: opens the first dashboard the role and the licence allow (executive, operations, security, assets). */
export function DashboardsStart() {
  const first = useMyDashboards()[0];
  const { navigate } = useRouter();
  useEffect(() => { if (first) navigate(first.path, true); }, [first, navigate]);
  return first ? null : <><PageHead title="Dashboards" /><EmptyState icon="lock" title="No access">Your role does not include any dashboard. Ask an administrator if you need one.</EmptyState></>;
}
