| S01 | Install previous release 1.1.1.152 | **PASS** | schema 50 |
| S03 | Enroll previous agent 1.1.1.152 | **PASS** | agent 2a8f5fdb-6289-48d7-9cac-9155685282ed |
| S02 | Upgrade 1.1.1.152 -> 1.1.1.160 in place keeps data, sign-in and trial (30 devices) | **PASS** | schema 51; Programs and Features: one entry 'Zentriq 1.1.1.160' |
| S05 | New features work after the update | **PASS** | activity log 200, software uninstall 400, agent update 400, dashboard overview 200; dashboard layout saved and read back |
| S04 | Agent 1.1.1.152 -> 1.1.1.160 updated in place (no enrollment code) | **PASS** | old agent checked in to the upgraded server; same registration 2a8f5fdb-6289-48d7-9cac-9155685282ed and certificate; console updates now available; one 'Zentriq Agent' entry (1.1.1.160); service running |
