| H01 | Install previous release 1.1.1 | **PASS** | schema 6 |
| H06 | Install v1.1.1-build.29 over it | **PASS** | half-updated (new console pages, old server: /activity 404); 1 'Zentriq' entry in Apps and Features |
| H03 | Enroll previous agent 1.1.1 | **PASS** | agent 5892165d-58be-40f5-8cb5-b0df805978b1 |
| H02 | Upgrade 1.1.1 -> 1.1.1.189 in place keeps data, sign-in and trial (30 devices) | **PASS** | schema 61; Programs and Features: one entry 'Zentriq 1.1.1.189' |
| H05 | New features work after the update | **PASS** | activity log 200, software uninstall 400, agent update 400, dashboard overview 200; dashboard layout saved and read back |
| H04 | Agent 1.1.1 -> 1.1.1.189 updated in place (no enrollment code) | **PASS** | old agent checked in to the upgraded server; same registration 5892165d-58be-40f5-8cb5-b0df805978b1 and certificate; console updates now available; one 'Zentriq Agent' entry (1.1.1.189); service running |
