# Phase 3.1: acceptance status

As of 2027-01-02. Branch `feature/phase-3.1-daily-asset-snapshot`. Product code: commit `e3bd6ef`, unchanged since the accepted reports.

| | Status |
| --- | --- |
| Milestone 1 | **Accepted in principle** on 2027-01-02. Release readiness depends on the Windows night test |
| Milestone 2 | **Accepted in principle** on 2027-01-02, with the known limits: recovered dates show the state at the recovery, trends need time, no console page, technical debt separate |
| [Night test](phase3.1-night-test.md) | Kit and unpublished build ready and rehearsed. Nights not run yet |
| [TD-10](td-10-lifecycle-retention-design.md) | Design proposed. Not approved, nothing implemented |
| [Hub and spoke](../architecture-roadmap.md) | Recorded as a future requirement |

## Before a merge

| No. | Blocker | Who |
| --- | --- | --- |
| B1 | Three consecutive real nights with restarts of Windows, on one machine | You: virtual machine. Then it runs alone |
| B2 | Result of the handle observation of the API | Us |
| B3 | Your separate approval of the merge | You |

## Before a release to customers, in addition

| No. | Subject |
| --- | --- |
| R1 | [TD-1](technical-debt.md): an older backup cannot be restored over a newer database. This update adds tables, so it is affected |
| R2 | Full installer acceptance and the update from the last published release, with the release build. Real-agent test RA-20 covers the update of the database and agents from release 185 on Linux only |
| R3 | TD-10: a decision before May 2027. Until then names in the history stay |
| R4 | The documentation must state that the history of deleted devices is kept |

## Recommendation

**Do not merge yet.** The automatic tests are green and the rehearsals showed no product fault, but B1 and B2 are open.
