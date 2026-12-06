| S01 | Install previous release 1.1.1.163 | **PASS** | schema 52 |
| S03 | Enroll previous agent 1.1.1.163 | **PASS** | agent 5bd377b3-b8b1-47ce-879f-9d9121860cd7 |
| S02 | Upgrade 1.1.1.163 -> 1.1.1.164 in place keeps data, sign-in and trial (30 devices) | **PASS** | schema 53; Programs and Features: one entry 'Zentriq 1.1.1.164' |
| S05 | New features work after the update | **PASS** | activity log 200, software uninstall 400, agent update 400, dashboard overview 200; dashboard layout saved and read back |
| S04 | Agent 1.1.1.163 -> 1.1.1.164 updated in place (no enrollment code) | **PASS** | old agent checked in to the upgraded server; same registration 5bd377b3-b8b1-47ce-879f-9d9121860cd7 and certificate; console updates now available; one 'Zentriq Agent' entry (1.1.1.164); service running |
