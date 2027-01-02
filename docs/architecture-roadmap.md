# Architecture roadmap

Requirements for later phases. **Nothing on this page is implemented or being built.** It is here so that decisions of today do not stand in the way.

## AR-1: Hub and spoke

Recorded on 2027-01-02. State: requirement accepted, no design, no date.

```mermaid
flowchart TB
  CA[Central administrators] --> H[Central hub<br/>whole organisation]
  H <-->|secured synchronisation| S1[Spoke, location A]
  H <-->|secured synchronisation| S2[Spoke, location B]
  LA[Administrator of A] --> S1
  LB[Administrator of B] --> S2
  S1 --- D1[Devices of A]
  S2 --- D2[Devices of B]
```

| No. | Requirement |
| --- | --- |
| 1 | A central hub with administration of the whole organisation |
| 2 | An independent local server (spoke) at each location |
| 3 | A spoke works on without the connection to the hub |
| 4 | Secured synchronisation between hub and spokes |
| 5 | Central administrators keep authorised control over every spoke |
| 6 | Administrators of a location stay limited to their location |

### What exists today and what does not

| Subject | Today | Gap |
| --- | --- | --- |
| Servers | One server and one database for each organisation | No second server, no synchronisation |
| Agents | Keep their inventory while the server cannot be reached | Know one installation |
| Limited users | By department and location, enforced in the database | Inside one installation only |
| Device IDs | Random, so two servers do not create the same one | The same device at two locations gets two records |
| Audit log | Hash chain for each installation | Joining several chains |
| Licence | Bound to one installation | Licence for hub and spokes |

### Questions for the design

- **Who is right** when hub and spoke change the same device while they are disconnected?
- **Central control without connection:** which orders wait, and when do they expire? Can a location refuse one?
- **Devices that move** between locations: identity, history and custody must move with them.
- **Daily snapshots:** every location has its own midnight. The total of the organisation needs a rule, and a spoke that reports late must not look like zero devices.
- **Personal data:** periods, holds and removed names ([TD-10](modernization/td-10-lifecycle-retention-design.md)) must reach every spoke and the hub, also after a restore.
- **Trust:** how a spoke is enrolled, how its access is withdrawn, and what a stolen spoke server can see.
- **Versions:** hub and spokes will not be updated at the same moment.

### Rules for changes until then

1. No new number or name that is unique only within one server, if it may leave the server.
2. New tables with times store them with time zone.
3. New settings: note whether they are for the organisation or for the location.
4. Changes as events that are only added, where possible. They can be synchronised most easily.
