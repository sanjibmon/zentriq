| S01 | Install previous release 1.1.1.188 | **PASS** | schema 61 |
| S03 | Enroll previous agent 1.1.1.188 | **PASS** | agent cfce668d-de21-4e50-913a-00e53516653f |
| S02 | Upgrade 1.1.1.188 -> 1.1.1.189 in place keeps data, sign-in and trial (30 devices) | **PASS** | schema 61; Programs and Features: one entry 'Zentriq 1.1.1.189' |
| S05 | New features work after the update | **PASS** | activity log 200, software uninstall 400, agent update 400, dashboard overview 200; dashboard layout saved and read back |
| S04 | Agent 1.1.1.188 -> 1.1.1.189 updated in place (no enrollment code) | **PASS** | old agent checked in to the upgraded server; same registration cfce668d-de21-4e50-913a-00e53516653f and certificate; console updates now available; one 'Zentriq Agent' entry (1.1.1.189); service running |
