# Phase 3.1: repository assessment

Date: 2027-01-01. Branch `dev/phase3.1-enhancements`, created from `e65940d` (Phase 3 complete, build 187 in release). Working
tree clean. Written before any Phase 3.1 code. Based on the source code and the Phase 1 to 3 reports (Phase 0 produced an audit,
not a report in this repository).

## Result

All five enhancements are possible **without a change to the database schema**. Every API change adds something; no address, parameter
or field is removed or renamed. The daily snapshots (proposal 4) need a new table and wait for approval. Proposal 7 stays deferred.

## 1. The seven proposals checked against the code

| No. | Proposal | What the code shows | Decision |
| --- | --- | --- | --- |
| 1 | Filters | No dashboard API accepts device filters except the software list (department, location, platform). Each API has its own SQL. | Implement, see section 2 |
| 2 | Devices with a security problem | The data is there: findings, baseline scores, missing updates, inventory and local administrators. No API counts different devices across them. | Implement, new read-only API |
| 3 | USB coverage | Policies are stored for all devices and for device groups; the strictest group policy wins. `agent_registrations.secpack_revision` shows which policy revision a device has **fetched**; it does not prove that the device applied it. Evidence of enforcement is only in the USB events that devices report (`blocked`, `readonly`, `allowed`, `failed`). | Implement, with "received" and "enforced" kept apart |
| 4 | Daily asset snapshots | `kpi_snapshots` stores one value per figure and day for the whole organisation. It has no columns for department, location or category. | Design only: a new table is better. **Corrects the Phase 3 report,** which proposed the existing table |
| 5 | "Other" | Confirmed, and worse than reported: see section 3 | Fix |
| 6 | SaaS by owner | `webapps.owner` is free text. The list API cannot filter by owner. | Implement, compared without regard to case and outer spaces |
| 7 | Automatic matches | The resolver stores the last decision on the asset (`assets.identity`), not a count of matches. | Deferred; recommendation only |

## 2. Filters: options and choice

| Option | Assessment |
| --- | --- |
| Filter in the browser | Wrong totals. The APIs return sums, not devices. |
| Reuse the row-level security of the data scope | The limits are in database functions that read a user's roles. A filter would need new functions: a schema change. It would also mix a display filter with a security control. |
| Write the filter into each of about 60 queries by hand | Possible, but one forgotten query gives a wrong figure without any error. |
| **Chosen:** one filter class that limits every device table of a query | The same rule as the data scope: `assets` and every table with an `asset_id`. Without a filter the SQL is not touched at all. |

Properties of the chosen way:

- **It can only narrow.** The data scope stays in PostgreSQL and applies to the filtered query as well.
- **New parameters** `deviceDepartment`, `deviceLocation`, `deviceCategory`, `deviceOs`, next to the existing ones. Existing calls give the same answer
  as before. Filtering needs `assets.view`, because it reveals attributes of devices.
- **Strong check:** the filter "location X" of an administrator must give the same answers as a user whose role is limited to location X.
  The first is the new code, the second is PostgreSQL's row-level security.

What cannot be filtered by device: licences and licence products, the SaaS catalogue and accounts, discovery scans, the audit log, policies. These
cards stay and say "Not filtered".

## 3. "Other" in departments and locations

Three separate errors:

1. **Different cut.** The chart shows the 12 largest departments or locations and sums the rest as Other. The list behind Other leaves out the
   7 largest only. With more than 7 departments the list is longer than the figure.
2. **A department that is really called "Other"** is added to the rest in the chart, and its devices are missing in the list.
3. **Devices of other statuses.** The list for Other first includes retired devices; a later condition removes them. No wrong result, no change.

*Unassigned* (no department) is counted correctly and is never part of Other, unless it is not among the 12 largest. A department that is really
called "Unassigned" would be added to it. The data itself is correct: no asset has to be changed. The correction is in the query only.

The same list code serves operating systems and manufacturers, where the cut is 7 in both places. The second error exists there too: devices whose
system is unknown are shown as "Other" in the operating system chart, and the list behind it is empty. *(Corrected during the work: the first version of
this assessment called operating systems correct. The comparison of old and new server answers showed the error.)*

## 4. Dashboards and their APIs

| Dashboard | APIs | Can be filtered |
| --- | --- | --- |
| Executive | 13 | all but licences, scans, audit log |
| IT Operations | 14 | all but scans, deployment jobs |
| Security & Compliance | 8 | all but policies |
| Asset Intelligence | 15 | all but licences, SaaS |

Reusable parts: `AssetFacets` (one definition per chart and list), `DataScopeFilter` (scoped connections), `SecurityPackStore` (policy of a device),
`sources.ts` and `store.tsx` (one request for each API in the console), the real-server check `dashboard-check.mjs`.

## 5. Start page

`/` opens the existing Dashboard; `/dashboard` is an alias of the same page. Change: `/` chooses the start page, and the menu entry *Dashboard* opens
`/dashboard`. Both addresses stay valid. Users without the dashboard permission start on the same page as today.

## 6. Executive Summary and Executive Dashboard

| Figure | Executive Summary | Executive Dashboard today | Change |
| --- | --- | --- | --- |
| Goal and status | yes | patch compliance shows its goal | Goals only on the Summary |
| Change in 30 days | yes, with 12 months | three figures | Trends only on the Summary |
| Current values | yes | yes | Stay: the Dashboard shows the state now, with details and links |

## 7. Risks

| Risk | Measure |
| --- | --- |
| A query without the filter | The comparison with a limited user covers every filtered API |
| Slower with a filter | Measured with a larger data set |
| Large device groups make USB coverage slow | One query for all devices instead of one for each device; measured |
| The security figure depends on the rights of the user | The card names the areas it counted |
