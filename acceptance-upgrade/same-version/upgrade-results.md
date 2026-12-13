| S01 | Install previous release 1.1.1.171 | **PASS** | schema 55 |
| S03 | Enroll previous agent 1.1.1.171 | **PASS** | agent 3d45f6db-96ac-433b-9041-ab289eb111f9 |
| S02 | Upgrade 1.1.1.171 -> 1.1.1.172 in place keeps data, sign-in and trial (30 devices) | **PASS** | schema 55; Programs and Features: one entry 'Zentriq 1.1.1.172' |
| S05 | New features work after the update | **PASS** | activity log 200, software uninstall 400, agent update 400, dashboard overview 200; dashboard layout saved and read back |
| S04 | Agent 1.1.1.171 -> 1.1.1.172 updated in place (no enrollment code) | **PASS** | old agent checked in to the upgraded server; same registration 3d45f6db-96ac-433b-9041-ab289eb111f9 and certificate; console updates now available; one 'Zentriq Agent' entry (1.1.1.172); service running |
