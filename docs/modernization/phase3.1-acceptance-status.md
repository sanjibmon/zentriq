# Phase 3.1: acceptance status

**2027-01-02, afternoon:** [go or no-go](phase3.1-go-no-go.md): five-night test not started, copy not approved. Handles: almost five hours without a sign of a leak, B2 stays OPEN. Windows Server 2025: night work passed; two faults found in Patch Staging, which is not part of Phase 3.1 (TD-14, TD-15).

As of 2027-01-02. Branch `feature/phase-3.1-daily-asset-snapshot`. Product code: commit `e3bd6ef`, unchanged since the accepted reports.

**NOT READY TO MERGE.**

| | Status |
| --- | --- |
| Milestone 1 | Accepted in principle |
| Milestone 2 | Accepted in principle, with the known limits |
| [Night test](phase3.1-night-test.md) | Five nights approved, on the [existing VMware machine](phase3.1-night-test-existing-vm.md). Kit ready. **Waiting for survey, backup, snapshot and your confirmation. No night has run** |
| [TD-10](td-10-lifecycle-retention-design.md) | Policy, handover and pending return decided. Design version 3 for review, nothing implemented |
| [TD-11](td-11-deleted-device-history-design.md) | First enhancement after the merge, evidence before the page. Design version 2, nothing implemented |
| [Hub and spoke](../architecture-roadmap.md) | Recorded as a future requirement |

## Needed before a merge

| No. | Check | Result |
| --- | --- | --- |
| **B1** | **Worker restart:** automatic start, restart of Windows, interrupted jobs, on one machine over five consecutive nights | **OPEN** |
| **B2** | **Handles and resources** of Worker and API, by the rule fixed before the test | **OPEN** |
| B3 | All other points A to L of the night test | OPEN |
| B4 | Your separate approval of the merge | OPEN |

Each of B1 to B3 is changed to **PASS** only with the evidence of the virtual machine. Runs on the GitHub machines are additional evidence and do not replace it.

## Before a release to customers, in addition

| No. | Subject |
| --- | --- |
| R1 | [TD-1](technical-debt.md): an older backup cannot be restored over a newer database. This update adds tables, so it is affected. Confirmed on Windows with release 188 on 2027-01-02: way back only by snapshot or a new empty server |
| R2 | Full installer acceptance and the update from the last published release, with the release build |
| R3 | TD-10: reviewed and decided before May 2027 |
| R4 | The documentation must state that the history of deleted devices is kept |
| R5 | Right after the installation: a legal hold on all devices as [temporary restriction](td-11-deleted-device-history-design.md#3-temporary-restriction), until TD-11 |
