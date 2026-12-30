# Asset identity, deduplication and reconciliation (build 184)

Zentriq keeps **one record per physical or virtual device**, whichever way the device was seen: by the endpoint agent,
by a credentialed scan (WinRM, SSH, SNMP), by a discovery scan without credentials, from Active Directory or from a
hypervisor or cloud account. Every observation goes through the same identity resolver, which weighs all the evidence
it carries and decides: update an existing record, create a new one, or, when the evidence is unclear, create a
record and ask an administrator. **Unclear evidence is never merged automatically.**

## How a device is identified

Evidence, strongest first:

| Evidence | Weight | Notes |
|---|---|---|
| Endpoint agent identity | 100 | the agent's own ID (and its registration) |
| Hardware (SMBIOS) UUID | 95 | firmware placeholders shared by many machines are ignored |
| Serial number | 90 | per manufacturer; placeholders such as *To be filled by O.E.M.* are ignored |
| UUID and serial together | 100 | |
| Globally unique MAC address | 70 (+5 per further adapter in common, at most 80) | locally administered (VPN, Npcap, randomised Wi-Fi) and multicast addresses are ignored |
| Manufacturer and model | +10 | only confirms other evidence; a different make or model vetoes a weak match |
| Full name (FQDN) / host name | 40 / 35 | generic names (*localhost*, *android*, *printer* …) are ignored |
| IP address | 25 / 20 | short-term evidence only, see below |

**Conflicts veto a match.** A different hardware UUID or a different serial number means a different machine, whatever
else agrees. A different set of network adapters, a different make or model, or another agent of the record that is
still checking in rules out a match that rests on weak evidence (an adapter or a name).

**An IP address is never a permanent identity.** It identifies only:

* a device that has nothing better (no name, adapter, hardware identity or agent: an *unknown device* known by its
  address), or
* a device that stronger evidence tied to that address within the last 24 hours (its own inventory reported the
  address, or a scan saw the device's adapter at it).

Otherwise a scan that sees only an address creates or updates an *unknown device* and, when a known device used the
address, raises a *possible match* for review. When another adapter answers at an address (DHCP gave it to another
device), it is a different device and nothing is asked.

**A name alone** matches only when exactly one active record has the name and nothing contradicts it. Two records
with the same name and no address in common make the observation **ambiguous**.

**The scan target or the agent's registration** (a device scanned on purpose, the device an agent is enrolled to) is
kept unless its hardware disagrees.

The decision and its reasons are stored on the record (*Device › Identity & history*): outcome (*matched*, *new*,
*ambiguous*), confidence and the evidence that agreed.

## Situations

| Situation | What happens |
|---|---|
| Repeated scans and inventories | the same record is updated; its addresses and identities get a new *last seen* |
| Several IP addresses or network interfaces | all addresses belong to the record; any of them, with the adapter or the device's own inventory, finds it |
| DHCP change | the name (or the adapter on the local subnet) finds the device at its new address; the change is in its history |
| Duplicate host names | the hardware decides; with only the name and a new address the observation is ambiguous and goes to review |
| MAC address change (new network card) | the agent and hardware still match; the new adapter is added. An adapter moved from another device follows it |
| Cloned virtual machine | a clone that keeps the UUID and serial but has new adapters and a new name is a new record, flagged *possible cloned machine*; a clone that carries the original's agent identity is a new record, flagged *agent identity reused* (re-enroll its agent) |
| Device replacement (new hardware, same name) | a new record, flagged *same name, other hardware* so it can be confirmed as a replacement |
| Mainboard replaced (same agent, same name) | the same record, flagged *hardware identity changed* |
| Agent reinstalled | the new agent identity is added to the same record (hardware and adapters match); the history shows *Agent reinstalled* |
| Placeholder UUID / serial, shared VPN adapter | ignored as identity; such devices are told apart by their other evidence |
| Containers (Docker, Podman, LXC, WSL) | they report their host's hardware UUID and serial; these are not used as the container's identity, so a container never takes over its host's record (or the reverse) |

## Duplicates

The duplicate check (every 30 minutes, or on request with `POST /api/v1/reconciliation/check`) finds records that
are probably the same device:

* **Conclusive evidence** (same serial number, same globally unique adapter, or an address that is another adapter of
  an inventoried device): merged automatically when *Merge duplicates with conclusive evidence automatically* is on
  (*IT Asset Inventory › Duplicates*), audited as `asset.merge` by `system:duplicates`.
* **A shared name only**: never merged automatically. The pair becomes a *duplicate candidate* for review; it can still
  be merged by hand in *Duplicates* (*needs review*).
* Never linked: records with different hardware UUIDs or different serial numbers, records whose agents both check in,
  and pairs an administrator called *different devices* or a *replacement*.

A merge keeps one record and moves the other's identities, address history, agent registration, remote support link,
actions, change history and lifecycle data to it; the merged record stays as *duplicate* pointing to the kept one, and
the merge is in the kept record's history.

## Asset Reconciliation

*Discovery & Inventory › Asset Reconciliation* shows, for a period (1–90 days) and a staleness threshold:

| Tile / list | What it holds |
|---|---|
| New assets | first seen in the period |
| Updated assets | older records that changed in the period, with what changed |
| Duplicate candidates | open identity reviews (below) |
| Unknown devices | device type not known, or known only by an address |
| Changed IP addresses | main address changed in the period, old → new |
| Changed hardware | hardware changes in the period |
| Stale inventory | not seen, or not inventoried, for longer than the threshold |

Every list shows the four scores of each device; click a row for its identity and history.

### Reviewing ambiguous matches

**Duplicate candidates & reviews** lists what needs a decision:

| Review | Raised when |
|---|---|
| Ambiguous match | the observation fitted several records equally (stored on a new record) |
| Possible match | only an address that a known device used |
| Duplicate candidate | the duplicate check found records that share only a name |
| Possible duplicate | an observation matched one record and another strongly |
| Same name, other hardware | another device with the name, or a replacement |
| Possible cloned machine | same hardware identity, other adapters and name |
| Agent identity reused | the agent's identity on other hardware |
| Hardware identity changed | the agent and name match, the hardware identity changed |

Open a review to compare the two records side by side (name, hardware UUID, serial, make and model, adapters,
addresses of the last 30 days, agent, OS, source, software count, first and last seen, how each was identified;
rows that disagree are highlighted) and decide (permission *assets.manage*):

* **Same device: merge** — keep the selected record;
* **Different devices** — the pair is never merged automatically and not asked again;
* **Replacement** — the older record is retired and linked (*Replaced by*) to the newer one;
* **Dismiss**.

Each decision is in the audit log (`asset.identity_review`, with the note) and in both devices' history. A review
raised again for an open pair only counts up its occurrences.

## A device's identity, history and relationships

*Device › Identity & history*:

* **Scores** — four independent values from 0 to 100, each with the facts that produced it:
  * **Identification confidence** — agent + UUID + serial 100; two of them 95; one 85; adapters 60–70; name only 35;
    address only 10; lowered by 15 per open identity review (at most 30).
  * **Inventory completeness** — the share of the sections expected for the kind of device that were collected
    (computer: make and model, hardware identity, OS, processor and memory, disks, software, adapters, services,
    processes; network device: make and model, serial, firmware, interfaces, MAC; other: type, make and model, name,
    MAC), with what is missing.
  * **Discovery freshness** — last seen and last inventory against the expected interval (the agent's inventory
    interval, or a week for scanned devices); 0 after 30 days.
  * **Agent health** — from the agent's health (healthy 100, warning 70, unhealthy 30, offline 20); *n/a* without an agent.
* **How this device is identified** — the last decision with its reasons, first and last discovered, last inventory.
* **Identity reviews** about the device.
* **Identities** — agent, hardware UUID, serial, adapters, full name, AD object, cloud instance, each with who reported
  it and when it was first and last seen. IP addresses are not identities.
* **IP and MAC address history** — every address with its adapter and interface, first and last seen, how often.
* **Relationships** — host it runs on / virtual machines it hosts, switch ports (both directions), interfaces and their
  addresses, installed software, AI applications, endpoint agents, *replaced by* / *replaces*, merged records.
* **History** — one timeline, filterable: first discovered, hardware, operating system, software installed / removed /
  updated, IP and MAC (address first seen, main address changed, adapter added / moved), AI applications detected /
  changed / removed, agent enrolled / reinstalled / revoked, identity (reviews, merges), status and lifecycle changes.

History is kept with the record and moves with it when records are merged; it is deleted only with the device.

## API

| Method | Path | |
|---|---|---|
| GET | `/api/v1/reconciliation/summary?days=7&staleDays=14` | tile counts and score distribution |
| GET | `/api/v1/reconciliation/lists/{new\|updated\|unknown\|ip_changes\|hardware_changes\|stale\|reviews}` | the lists with scores |
| GET | `/api/v1/reconciliation/reviews?status=open` · `/reviews/{id}` | reviews with both records |
| POST | `/api/v1/reconciliation/reviews/{id}/decide` | `{ decision: merge\|distinct\|replacement\|dismiss, keepId?, note? }` |
| POST | `/api/v1/reconciliation/check` | run the duplicate check now |
| GET | `/api/v1/assets/{id}/identity` | decision, identities, address history, reviews, scores |
| GET | `/api/v1/assets/{id}/timeline?kind=&limit=` | history |
| GET | `/api/v1/assets/{id}/relationships` | relationships |
| POST | `/api/v1/assets/scores` | `{ ids: [...] }` → scores |

## Limitations

* Two devices that report no hardware identity, no globally unique adapter and the same generic setup can only be
  told apart by name and address; such pairs go to review rather than being guessed.
* A cloned machine that keeps the hardware UUID, the serial, the adapters and the name cannot be distinguished from
  the original until something differs.
* An address is used as short-term evidence for 24 hours after stronger evidence tied it to a device.
