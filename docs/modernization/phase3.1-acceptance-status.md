# Phase 3.1: acceptance status

As of 2027-01-02. Branch `feature/phase-3.1-daily-asset-snapshot`. Product code: commit `e3bd6ef`, unchanged since the accepted reports.

**NOT READY TO MERGE.**

| | Status |
| --- | --- |
| Milestone 1 | Accepted in principle |
| Milestone 2 | Accepted in principle, with the known limits |
| [Night test](phase3.1-night-test.md) | Five nights approved. Kit ready. **Virtual machine not confirmed yet. No night has run** |
| [TD-10](td-10-lifecycle-retention-design.md) | Policy decided: names one year after the recorded return. Design for review, nothing implemented |
| [TD-11](td-11-deleted-device-history-design.md) | Design proposal for review. Implementation deferred until the merge decision |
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
| R1 | [TD-1](technical-debt.md): an older backup cannot be restored over a newer database. This update adds tables, so it is affected |
| R2 | Full installer acceptance and the update from the last published release, with the release build |
| R3 | TD-10: reviewed and decided before May 2027 |
| R4 | The documentation must state that the history of deleted devices is kept |
