# Network Inventory

**Discover & inventory → Network Inventory** lists the network equipment that discovery found. This covers switches (managed and unmanaged), routers, firewalls, wireless access points and controllers, load balancers and VPN appliances; NAS and SAN storage read over SNMP appear in the inventory with their type. For each one you see:

- what it is;
- how it can be managed;
- its ports and what is connected to each port;
- how it links to other devices;
- its VLANs, PoE, modules and firmware.

## How network devices are found

1. **Discovery scan.** Run a scan of your network ranges (Discovery & Scans → New scan).
   - With an **SNMP credential**, Zentriq reads the device's full network inventory. See *SNMP credentials* below for v1, v2c and v3.
   - With **Identify printers, switches, routers…** on, the read-only community `public` is tried, and the device's web page title is read.
2. **Follow network neighbours** (on by default). After the targets are scanned, Zentriq also scans the switches, routers and access points that the devices found report over LLDP/CDP.
   - This only reaches management addresses inside the approved scopes that are not excluded.
   - It goes up to 2 hops and adds at most 256 devices per scan.
3. **Device type.** Each device is typed from what it reports (sysDescr, sysObjectID vendor, sysServices, ipForwarding, BRIDGE-MIB, LLDP capabilities), its interfaces and its web page:
   - **Switch**: it learns MAC addresses (switching table), or LLDP says *bridge*. A layer-3 switch also routes.
   - **Router**: it forwards IP and has no switching table, or LLDP says *router*.
   - **Firewall**: identified by vendor (Fortinet, Palo Alto, Check Point, SonicWall, Sophos, WatchGuard, Barracuda, pfSense/OPNsense).
   - **Wireless controller**: it lists the access points it manages (Cisco AireOS / Catalyst 9800, Aruba mobility controllers), or its vendor profile says so.
   - **Load balancer**, **VPN appliance**, **NAS / storage appliance** and **SAN / storage array** (build 174): from the vendor profile (F5, Citrix, Kemp, A10, Ivanti / Pulse Connect Secure, Synology, QNAP, NetApp, Pure Storage, HPE 3PAR / Primera / Nimble, Dell EMC, Brocade Fibre Channel) or the device's description.
   - **Access point**: it has 802.11 radios and few wired ports, or LLDP says *WLAN access point*. Access points bridge, so without this rule they would look like switches.
   - You can always set the type by hand on the device page.

## SNMP credentials (build 174)

*Discovery & Scans › Credentials › Add credential*:

| Type | Use |
|---|---|
| **SNMP v1** (community) | Old devices that answer nothing newer. No 64-bit counters; one unknown object fails a whole v1 request, so Zentriq asks one object at a time. |
| **SNMP v2c** (community) | Most devices. A v2c community that gets no answer is retried with v1. |
| **SNMP v3** (user) | Recommended. Security level *authPriv* (authentication and encryption), *authNoPriv* or *noAuthNoPriv*; authentication MD5, SHA-1, SHA-256, SHA-384 or SHA-512; privacy DES, 3DES, AES-128, AES-192 or AES-256; optional **context name**. An empty privacy password uses the authentication password. |

Communities and SNMPv3 keys are encrypted (AES-256-GCM), never shown again and never returned by the API. Every SNMP
credential can be limited to the networks it belongs to. Reads are GET and bounded GETBULK / GETNEXT only: Zentriq
never writes over SNMP.

What is read from every device: sysDescr, sysObjectID, sysName, sysLocation, sysContact, up time; interface names,
descriptions (alias), type, admin and link status, speed, duplex, MAC and IP addresses with their subnets; VLANs and the
VLANs of each port; hardware model, serial number and firmware (ENTITY-MIB, else the vendor profile).

## Vendor profiles (build 174)

*Network Inventory › Vendor Profiles* lists what Zentriq reads from each vendor besides the standard MIBs. A device is
matched by its **sysObjectID** (the longest matching prefix wins), else by words in its **sysDescr**, else by an object
only that vendor answers (UniFi access points and Synology NAS report the Linux sysObjectID).

| Profile | Reads |
|---|---|
| Cisco (IOS, IOS XE, NX-OS, ASA, wireless controllers) | firmware from sysDescr; ASA = firewall, controllers = wireless controller; the controller's access-point table (AIRESPACE-WIRELESS-MIB) |
| HPE / Aruba (ArubaOS-Switch, AOS-CX, Aruba controllers) | product number, model and firmware from sysDescr (`revision YA.16.02.0012`, `FL.10.08.1021`); controller access-point table (WLSX-WLAN-MIB) |
| Juniper (EX, QFX, SRX, MX) | model and serial (jnxBoxDescr, jnxBoxSerialNo), Junos version; SRX = firewall, EX / QFX = switch, MX / PTX = router |
| Fortinet (FortiGate, FortiSwitch, FortiAP) | firmware and build (fgSysVersion), serial (fnSysSerial), CPU, memory, HA mode, sessions; product line from sysObjectID |
| Palo Alto Networks | PAN-OS version, hardware version, serial, model (panChassisType), HA state and mode, sessions, GlobalProtect tunnels |
| MikroTik (RouterOS, CRS, wireless) | RouterOS version, RouterBOOT, serial, board name; CRS = switch |
| Ubiquiti (UniFi, EdgeRouter, EdgeSwitch) | UniFi model and version; EdgeOS / EdgeSwitch model and firmware from sysDescr |
| Dell Networking (OS10, OS9 / Force10, N-Series, PowerConnect) | model and OS version from sysDescr |
| Arista, Extreme, Huawei, F5, Citrix, Kemp / A10 / Radware, SonicWall, Check Point, Ivanti / Pulse, Ruckus, Synology, QNAP, NetApp, SAN arrays | model, serial and firmware where the vendor MIB has them; the device type |

**Your own profiles**: *Add profile* with a name, the sysObjectID prefix (`1.3.6.1.4.1.<enterprise>` or a product line
under it), the device type and the objects holding model, serial number and firmware (scalar OIDs), or a pattern that
takes the firmware from sysDescr (`AcmeOS ([0-9.]+)`). Your profile wins over a built-in one of the same prefix length.
Scans read the profiles when they start. *Which profile reads a device?* takes a sysObjectID and sysDescr and shows the
profile, type, model and firmware Zentriq would use. Changing profiles needs *scans.profiles*.

## Topology (build 174)

Links are created **only when evidence supports them**:

| Evidence | Link | Confidence |
|---|---|---|
| LLDP or CDP in **both** devices' neighbour tables, each naming the other and their ports agreeing | switch–switch, router–switch, firewall–switch … | **Confirmed** |
| LLDP or CDP in **one** device's table (the other is not managed over SNMP, not in the inventory, or runs no LLDP) | the same | **Reported** |
| A wireless controller's access-point table | controller–access point | **Reported** |
| The MAC address table: an inventoried device learned on an access port (the edge-most port) | endpoint–switch | **Learned** |

Two devices on the same subnet, or a device in a router's ARP table, are not linked. Ports that contradict each other
(A says B's port 2, B says A's port 9) are two one-sided links, not one guessed link. An IP phone or access point both
reported over LLDP and learned in the MAC table is one link with both pieces of evidence. Each link has the **VLANs**
both ports carry (Q-BRIDGE egress ports or Cisco trunk VLANs, limited to VLANs the device defines) and the native VLAN;
ports that share no VLAN are flagged. Links keep their first-seen and last-seen times and are rebuilt after each scan
and every 30 minutes.

*Network Inventory › Topology*:

- **Map**: firewalls, VPN appliances and load balancers on top, then routers, controllers, switches by their distance
  from the core, access points and (optional) connected endpoints. Solid lines are confirmed, dashed reported, dotted
  learned. Drag to move, wheel to zoom, *Find* a device or IP address. Port names show when zoomed in or on hover.
- **Filters**: VLAN (links that carry it are highlighted), subnet, location, *Connected endpoints*.
- **Device details**: click a device for type, IP, manufacturer, model, serial, firmware, location, contact, up time,
  SNMP version, sysObjectID, vendor profile, ports, VLANs, subnets, vendor values (HA state, sessions …) and its links.
  *Open device* goes to the device page, whose *Network* tab also lists its links with their evidence.
- **Links**: every link with both ends and ports, kind, confidence, evidence, VLANs, speed, first and last seen.
- *Neighbours* shows the devices' own LLDP / CDP / controller tables as reported.

| Endpoint | Returns |
|---|---|
| `GET /api/v1/network/topology?endpoints=&vlan=&subnet=&locationId=` | nodes, links (evidence, confidence, VLANs), VLANs, subnets, locations |
| `GET /api/v1/network/vendor-profiles` · `POST …/vendor-profiles/match` | built-in and custom profiles · which profile a sysObjectID / sysDescr gets |
| `POST` · `PUT /{id}` · `DELETE /{id}` `/api/v1/network/vendor-profiles` | custom profiles (*scans.profiles*, audited) |

## Managed and unmanaged switches

| Management | Meaning |
|---|---|
| **Managed (SNMP)** | Full inventory is read over SNMP: ports, MAC table, VLANs, neighbours, PoE, modules. |
| **Web interface only** | Found and recognised, but SNMP doesn't answer. This is a smart or web-managed switch, or SNMP is disabled. Enable SNMP and add the credential. |
| **No management found** | Recognised as a switch, but no management interface answered. |
| **Unmanaged (suspected)** | Has no IP address. Inferred from the MAC address table of a managed switch (see below). |

Unmanaged switches cannot be scanned, so Zentriq finds them indirectly. A port on a managed switch is flagged **Unmanaged switch?** when all of these are true:

- it is an Ethernet access port with no LLDP/CDP neighbour that is network equipment (an IP phone does not count);
- it is not a trunk (only one VLAN learned) and carries none of the MAC addresses of known network equipment or virtualization hosts;
- it has **two or more** real devices learned on it.

Virtual NICs (VMware, Hyper-V, KVM/QEMU, VirtualBox, Xen) and randomised (locally administered) MAC addresses are not counted, so a hypervisor or a laptop running Docker is not reported. An unknown access point or hub behind a port shows up the same way.

## What is collected (standard MIBs)

| Area | MIBs |
|---|---|
| Ports: name, alias, type, admin/link status, speed, duplex, MTU, errors, last change | IF-MIB, EtherLike-MIB |
| VLANs, access VLAN per port, trunks | Q-BRIDGE-MIB; Cisco VTP / VLAN membership |
| MAC address table (which device is on which port) | Q-BRIDGE-MIB `dot1qTpFdbPort`, BRIDGE-MIB `dot1dTpFdbPort` |
| ARP table (IP of each MAC), routing, route count | IP-MIB, IP-FORWARD-MIB |
| Neighbours / topology | LLDP-MIB (incl. management address and capabilities), CISCO-CDP-MIB |
| Chassis, stack members, modules, power supplies, fans, serials, firmware | ENTITY-MIB |
| PoE budget and use, PoE per port | POWER-ETHERNET-MIB |
| CPU | CISCO-PROCESS-MIB, HOST-RESOURCES-MIB |
| Spanning-tree root | BRIDGE-MIB |
| Port traffic and utilisation (64-bit counters), discards | IF-MIB `ifHCIn/OutOctets`, `ifIn/OutDiscards` |
| Spanning-tree state per port (blocking, forwarding …), link aggregation membership | BRIDGE-MIB `dot1dStpPortState`, IEEE8023-LAG-MIB |
| Memory in use | HOST-RESOURCES-MIB (RAM), CISCO-MEMORY-POOL-MIB |
| Temperature, voltage, current, power, fan speed, transceiver optical levels (dBm) | ENTITY-SENSOR-MIB |
| Fans, power supplies and temperature alarms | CISCO-ENVMON-MIB |
| BGP and OSPF neighbours and their state | BGP4-MIB, OSPF-MIB |
| Transceivers (SFP, SFP+, QSFP …) with model and serial | ENTITY-MIB |

Reads are GET and bounded GETBULK walks only. The row limits are 8,192 MAC entries, 4,096 ARP entries and 1,024 ports per device. A v2c community that gets no answer is retried with SNMPv1 for older devices.

MAC address and ARP tables are stored in their own tables, not in the device document. Each new collection replaces them.

## Traffic and health

**Traffic.** Each collection stores the port counters. From the second collection on, Zentriq shows the average traffic in and out since the previous collection and the utilisation against the port speed. A port above 70 % counts as **busy**. Schedule the network scan regularly, for example every few hours, to keep these figures meaningful.

**Health.** These problems are counted on the page and the dashboard:

- fans, power supplies or temperatures not normal;
- BGP or OSPF neighbours that are not established;
- CPU at 80 % or more, memory at 85 % or more, or temperature at 60 °C or more;
- ports blocked by spanning tree, ports with errors or discards, and ports running half duplex.

## The Network Inventory page

- **Tiles**: network devices, managed switches, suspected unmanaged switches, ports in use, PoE use, VLANs and links. Below them is one line listing what needs a look (alarms, neighbours down, busy ports, errors, half duplex, spanning-tree blocks, high CPU, memory or temperature, devices not seen), each linked to the matching list.
- **Devices**: breakdown by type, management and manufacturer, plus a list with firmware, ports up, VLANs, PoE, CPU, unmanaged switches behind it, and last seen.
- **Switch ports**: the switch port map.
  - Search a **MAC address** (any notation), an **IP address**, a device name or a port to find where a device is connected.
  - Filters: up, not connected, unused, disabled, uplinks, unmanaged, PoE, errors, half duplex.
- **Topology**: the evidence-backed map and list of links (see *Topology* above). Devices not in the inventory are shown faded.
- **Neighbours**: the LLDP / CDP / controller neighbour tables as the devices report them.
- **Vendor Profiles**: built-in and your own SNMP vendor profiles (see above).
- **VLANs**: each VLAN with its name, the switches that carry it, its access ports and the devices on it.
- **Unmanaged switches**: suspected unmanaged switches behind ports, with their MAC addresses and the known devices among them. It also lists switches that cannot be managed over SNMP, with what to do about each.
- **Firmware**: versions in use per manufacturer and model. Mixed versions of the same model are highlighted.

Devices opened from Network Inventory (switches, routers, neighbours, connected devices) **stay in Network Inventory**
(`/network/devices/{id}`, opens on the Network tab, with *All network devices* to go back); the menu keeps Network
Inventory selected.

On a **device page**, the **Network** tab shows:

- for every device, **Connected to**: the switch and port where its MAC address was learned, with the VLAN, and whether it is behind an unmanaged switch;
- for network devices, a summary (CPU, memory, temperature, up time), the ports with traffic and connected devices, neighbours, health (sensors, fans, power supplies), routing neighbours, optical levels, VLANs, and modules and transceivers.

## Connected devices (build 112)

*Network Inventory › Connected Devices* lists every device (MAC address) learned on an access port of a managed
switch — also devices Zentriq does not know yet — with:

* its **IP address** (newest ARP entry of any router, layer-3 switch or firewall), previous address when it changed;
* its **vendor** from the IEEE registration authority (MA-L, MA-M and MA-S registries) — randomised MAC addresses of
  phones and laptops are shown as *Private (randomised address)*;
* a **type** guessed from the vendor and the port (IP phone, camera, printer, IoT device, virtual machine, network
  equipment) when it is not in the inventory;
* the **switch, port and VLAN**, whether it is behind an unmanaged switch, and where it was before when it **moved**;
* first and last seen.

Filters: unknown (not in the inventory), new in 7 days, moved, IP changed, behind an unmanaged switch, randomised MAC,
not seen for 7 days. Select unknown devices and *Mark as Known* (with a note such as "badge reader") so they are not
reported again. A device not in the inventory that appears for the first time raises the integration event
*network.unknown_device* (devices present when the register was first built are not reported).

The vendor registry is downloaded by the worker every week when the server can reach `standards-oui.ieee.org`
(*Vendor List › Download Now*); an offline server imports `oui.csv`, `mam.csv` and `oui36.csv` from the same dialog.

## IP address management (build 112)

*Network Inventory › IP Addresses* lists the subnets — from the interface addresses and masks of routers and layer-3
switches (`ipAdEntNetMask`) and from the approved discovery scopes — with the gateway, VLAN, the addresses in use
(ARP tables, inventoried devices, connected devices), how many are not in the inventory, and the use against the size.
Click a subnet to see every address (free and in use, up to /22) with its device, MAC address, vendor, switch port and
where it was seen.

**IP address conflicts**: one address that the ARP tables give to more than one device. Virtual router addresses
(VRRP, HSRP, GLBP) and several MAC addresses of the same inventoried device are not conflicts.

| Endpoint | Returns |
|---|---|
| `GET /api/v1/network/endpoints?filter=&q=` | Connected devices |
| `POST /api/v1/network/endpoints/acknowledge` | Mark devices as known (*assets.manage*) |
| `GET /api/v1/network/subnets` · `GET /api/v1/network/subnets/ips?cidr=` | Subnets, addresses of one subnet |
| `GET /api/v1/network/conflicts` | IP address conflicts |
| `GET /api/v1/network/vendors/status` · `POST …/vendors/update` · `POST …/vendors/import` | MAC vendor registry |

## Dashboard and reports

**Dashboard widgets.** Customize → Network devices, Switch management, Switch port usage, Network attention. The first three are added to existing dashboards automatically.

**Built-in reports.** Reports & Analytics provides these:

- Network device health
- Busiest switch ports

- Network device register
- Network devices by type and management
- Network firmware by model
- Switch port capacity
- Switch port map
- Suspected unmanaged switches
- Port errors and duplex mismatches
- Network topology (LLDP/CDP links)

The same data is available as report datasets for your own reports: **Network devices**, **Switch ports** and **Network links (LLDP/CDP)**.

## API

| Endpoint | Returns |
|---|---|
| `GET /api/v1/network/summary` | Tiles and breakdowns |
| `GET /api/v1/network/devices?type=&management=&q=` | Network devices |
| `GET /api/v1/network/ports?assetId=&q=&filter=` | Switch port map; `q` takes a MAC, an IP, a name or a port |
| `GET /api/v1/network/neighbors` | LLDP / CDP / controller neighbour tables |
| `GET /api/v1/network/vlans` | VLANs |
| `GET /api/v1/network/unmanaged` | `inferred` and `notManageable` |
| `GET /api/v1/network/firmware` | Firmware versions per model |
| `GET /api/v1/assets/{id}/network` | One device: ports (with their VLANs), neighbours, VLANs, modules, `connectedTo`, `vendor` (sysObjectID, profile, vendor values), `links` (with evidence) |

All endpoints require *assets.view*.

## Keeping it current

- The links between devices and switch ports are recalculated after each collection and at the end of each scan.
- They are also recalculated every 30 minutes, so a computer found later by an agent is linked to its port.
- Schedule a recurring discovery scan of the management ranges with the SNMP credential. Port, MAC and neighbour data is only as fresh as the last collection.
