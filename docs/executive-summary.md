# Executive Summary

**Executive Summary** (build 164, *Overview › Executive Summary*) shows the key figures of IT on one page — where things
stand today, the goal for each, whether it is met and how it moved — for management reviews, printed or e-mailed every
month.

## Key figures

| Area | Figure | Better | Measured |
|---|---|---|---|
| Endpoints & Security | Computers Managed by an Agent | Higher | Computers and servers in the inventory with an active Zentriq Agent |
| | Devices Without Missing Security Updates | Higher | Devices scanned for updates that miss no critical or security update (Patch Management) |
| | Open Critical Vulnerabilities | Lower | Open findings of critical severity on devices in use; how many are known to be exploited |
| | Vulnerabilities Fixed on Time | Higher | Findings fixed in the last 90 days before their due date |
| | Average Security Score | Higher | Average score of the devices against the security baseline (0–100) |
| Software & Licences | Software Products Licensed | Higher | Licensed products with enough licences for what is in use (not under-licensed, not unlicensed) |
| | Saved by Reclaiming Licences (12 Months) | Higher | Value of the unused licences taken back (licence unit costs; the currency with the largest amount) |
| IT Assets & Requests | IT Assets Under Warranty | Higher | Laptops, desktops, mobiles, servers, network devices and printers in use or in stock whose warranty has not ended |
| | Devices Due for Refresh | Lower | IT assets past their refresh age or with an operating system out of support |
| | Missing IT Assets | Lower | Not seen for the configured days, lost or stolen |
| | Days to Fulfil Equipment Requests | Lower | Average days from request to hand-over (last 90 days) |
| | Requests Fulfilled from Stock | Higher | Requests handed over in the last 90 days that never waited for stock |

Each person sees the figures of the modules the licence includes **and** that their role may view (for example
*Patch Management* figures need *View Patch Management*). Clicking a figure opens where it comes from. Users whose
access is limited to part of the devices (data scope) see the values of their devices only, without goals and trends.

## Goals

Administrators (*System Settings* permission) set a goal on each figure: the target (*at least* or *at most*), an
optional date and owner, and a note.

| Status | |
|---|---|
| **Met** | The goal is reached |
| **Close** | Within 5 points (percentages and scores) or 10 % of the goal (at least 1) |
| **Behind** | Further away; **Overdue** when the date has passed |

## Customize and explore (build 166)

* **Customize** lays the page out for you (saved for your account only): tick the figures you want, drag them (or use
  the arrows) into your order, make important ones **wide** (two columns, a taller chart), draw each trend as a **line**,
  **columns** or the **number only**, group by area or show one grid, and show **3, 6 or 12 months** of trend. *Reset to
  Default* brings back every figure. Figures added in later releases appear at the end until you save your layout.
* **Filters**: the chips *All · Met · Close · Behind · No Goal* (with their counts) and the area list show only those
  figures (remembered in your browser).
* **Hover** a trend to see the value of each month and the goal; click a figure's value (or the eye) for its **details**:
  now, goal and status, the change in 30 days, the best value in 12 months and a full 12-month chart with axes (line or
  columns), with *Open the List* and *Set Goal*. The figure's name opens the list it counts.

## Trends

Every hour the worker records today's value of each figure (one value per day, kept three years). Each card shows the
last value of each of the last 12 months and today's as a line, the goal as a dashed line, and the change against
30 days ago (green when it moved the right way).

## Print and e-mail

*Print / PDF* prints the page (A4, three cards per row) or saves it as PDF. *E-mail* (administrators): **E-mail it
every month** sends every figure with its goal, status and the value 30 days before, on the first day of each month
(the first three days if the server was off), to up to 20 recipients — whatever their own permissions in Zentriq — and
*Send Now* sends it at once. It uses the e-mail settings of *System Settings › E-mail* and links to the page.

## Audit

`executive.goal`, `executive.goal_delete`, `executive.settings`, `executive.email`.

## API (`/api/v1/executive`, module *dashboards*, permission *dashboard.view*)

| Method | Path | |
|---|---|---|
| GET | `/executive` | The figures the user may see: value, detail, goal, status, overdue, trend, value 30 days ago; e-mail settings for administrators |
| PUT / DELETE | `/executive/goals/{figure}` | Goal: `target`, `dueDate`, `owner`, `note` (*settings.manage*) |
| PUT | `/executive/settings` | `monthlyEmail`, `recipients` (*settings.manage*) |
| POST | `/executive/email`, `/executive/snapshot` | Send now; record today's values now (*settings.manage*) |
| PUT / DELETE | `/executive/layout` | Your own layout (build 166): `groupByArea`, `months` (3, 6, 12), `items` (`key`, `wide`, `chart` line / bar / number), `seen`; DELETE: back to the default. `GET /executive` returns `layout` and `customized` |

## Tests

Unit tests (status and tolerance, goal validation, formats, figures with valid modules and permissions, the e-mail),
PostgreSQL tests (every figure measured against the schema, agent coverage, snapshots replaced the same day, trend and
the value 30 days ago, goals, settings) and the Windows acceptance test T111 (figures, goals validated and shown with
their status, today's value in the trend, e-mail settings and *Send Now* without a mail server).
