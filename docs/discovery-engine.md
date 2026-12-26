# Network discovery engine

From build 173 a scan probes every address with several methods at once and records how each address answered.
A device is never treated as offline only because it does not answer ping.

## What a scan does

1. **Targets.** IPv4 addresses, CIDR networks (`192.168.1.0/24`, `10.10.0.0/16`), ranges (`10.20.1.10-10.20.1.50`)
   and host names, one per line or separated by commas, plus any number of saved **network ranges**. Several subnets,
   VLANs and sites can be scanned in one scan. Every target must be inside the approved scan scopes (*System Settings ›
   Discovery*), at most 65,536 addresses per scan, no network broader than /16. IPv6 addresses are refused with a clear
   message: the engine and database store IPv6, but scanning IPv6 ranges is not offered yet.
2. **Local segment query.** When a target is on a subnet the server is directly connected to and the port profile uses
   mDNS or SSDP, the scan first asks the local network once (mDNS `224.0.0.251`, SSDP `239.255.255.250`) and listens
   for 3 seconds. Only answers from scan targets are used.
3. **Probing.** Every address is probed at once with every method of the port profile:

   | Method | What it sends | What it proves |
   |---|---|---|
   | ICMP | echo request (ping) | the host answers ping; a router's "host unreachable" marks it offline |
   | TCP | a connect to each port of the profile, closed at once | open ports; a refused connection proves something answers |
   | UDP: SNMP | read-only GET of the system description (scan communities, `public` when allowed); SNMPv3 engine discovery | an SNMP agent and its description |
   | UDP: NetBIOS | node status query (137) | Windows / Samba computer name, workgroup and MAC address |
   | UDP: mDNS | reverse-name and service query (5353) | `.local` name and announced services (printers, Apple, NAS, cameras) |
   | UDP: SSDP | M-SEARCH (1900) | UPnP server software (routers, NAS, TVs) |
   | UDP: DNS / NTP | root-server query (53) / time request (123) | DNS and time servers |
   | ARP | nothing: the server's ARP table after probing | MAC address of devices on directly connected subnets, even with every port blocked |
   | DNS | forward lookup of host-name targets, reverse lookup of answering addresses | host names |
   | HTTP(S) | GET `/` on web ports, no sign-in | page title, server software, certificate names |

   A device's own "port unreachable" answer to a UDP probe also proves it is there. ARP entries that carry a gateway's
   MAC address are ignored for other addresses (proxy ARP, cloud networks).
4. **Inventory.** With credentials the scan collects inventory as before (WinRM, DCOM/WMI, SSH, SNMP). SNMP credentials
   are tried only on devices that answered the SNMP probe.
5. **Identification.** Without inventory the device type comes from the web page, SNMP description, SSDP server,
   mDNS services and open ports.
6. **Neighbours and switch ports** as before: LLDP/CDP neighbours are followed (2 hops, 256 devices) and devices are
   linked to the switch ports they are connected to.

## Reachability

| Reachability | Meaning |
|---|---|
| Online | answered on a service (TCP port, UDP service, mDNS, SSDP, NetBIOS) and is identified by name, MAC address, recognised type or inventory |
| Partially identified | answered, but nothing identifies the device; or only refused connections answered (a host, or a router or firewall answering for the address) |
| Filtered | present (answered ARP or ping, or a router reports it administratively prohibited) but every probed port is blocked |
| Unresponsive | nothing answered; the device may be off or a firewall may drop every probe. **Not** offline |
| Offline | a definite negative: no ARP answer on a directly connected subnet, or a router answered "host unreachable" |
| Discovery error | the address could not be probed (for example a host name that does not resolve) |

Each result also shows the methods that produced evidence, the response time, open ports and identified services,
host name and MAC address. *Discovery › Addresses* keeps the latest evidence for every address with **first seen**
(the first time anything answered), **last seen** and **last checked**.

## Port profiles

*Discovery › Port profiles* sets which TCP ports and UDP probes a scan uses and whether it pings. Scans never probe
every port. Built-in profiles (read-only; copy them to change):

| Profile | TCP ports | UDP | Use |
|---|---|---|---|
| Standard (default) | 44: remote administration, file sharing, directory, database, web, network management, printing, virtualization, storage, remote access | SNMP, NetBIOS, mDNS, SSDP | everyday discovery |
| Quick | 8: 22, 80, 135, 443, 445, 3389, 5985, 9100 | NetBIOS, mDNS, SSDP | a first look at a large network |
| Infrastructure | 23: network, storage and virtualization equipment | SNMP, DNS, NTP, SSDP, mDNS | switches, routers, firewalls, hypervisors, NAS, SAN |
| Servers | 21: directory, database, file and remote administration | NetBIOS, DNS, NTP | Windows and Linux servers |

A custom profile takes single ports and small ranges (`8000-8010`), at most 1,024 ports (setting
`discovery.max_profile_ports`). Any profile can be made the default.

## Network ranges, profiles and schedules

* **Network ranges** (*Discovery › Network ranges*): a name, targets and exclusions, with location, VLAN and segment.
  Pick them when starting a scan or in a profile. They are checked against the approved scopes when saved and again
  when a scan starts.
* **Profiles & schedules** (*Discovery › Profiles & schedules*): saved scans (targets, ranges, port profile, methods,
  credentials) that run on demand (*Run now*) or on a schedule: every 1–24 hours, daily at a time, or weekly on chosen
  days, in the time zone of the browser that saved it. The worker checks every minute; a run is skipped while the
  profile's previous scan is still running, and each scheduled scan is in the audit log.

## Engine behaviour

* Asynchronous: scans run in the Zentriq Worker service, never in the web application.
* Concurrency (default 32 addresses at a time, at most 128), per-probe timeout (default 1,500 ms) and retries for ICMP
  and UDP probes (default 1, setting `discovery.retries`, 0–3).
* Live progress: addresses processed, devices found, errors and the current phase, refreshed every few seconds.
* Stop: *Cancel* stops a running scan; every address not yet probed is recorded as *Cancelled*.
* Persistence: results are written as each address finishes. A scan interrupted by a worker restart resumes where it
  stopped, and each address has exactly one result per scan.
* Retention: finished scans are kept until deleted, unless `discovery.scan_retention_days` is set above 0.

## Devices and duplicates

An IP address is evidence, never the identity of a device. A scan matches a device by MAC address first, then by
address (any adapter the device reported, or its primary address) or name, and **does not** use an address whose
device has different MAC addresses: when another device takes over an address, it becomes its own record. Two
addresses of one device found in the same scan create one record. Devices found only by refused connections are
listed in the results but not added to the inventory. Scans of earlier builds, re-run, keep their earlier behaviour.

## Requirements

* The Zentriq server sends ICMP, TCP and UDP from its own addresses; firewalls between the server and the targets must
  allow the probes of the chosen port profile.
* No administrator rights or raw sockets are needed on the server.
* Intrusion detection systems may report a scan. Use a smaller port profile, fewer addresses at a time or exclusions.
