# NetworkScanner: Implementation Plan

Status: milestones 1 to 5 built, 2026-12-23. "Built" does not mean that a milestone's "Done when" test has passed;
see [docs/test-results.md](docs/test-results.md).

| Milestone | Built | Missing |
|---|---|---|
| M0 | Yes | Android 17 permission on a real device |
| M1 | Yes | Windows package is a zip with one program file, not an installer. APK is signed with the debug key. |
| M2 | Yes | |
| M3 | Yes | Wi-Fi view on Linux |
| M4 | Yes | QR code (the app compares a check code instead), SYN scan with Npcap, IPv6 neighbours on Linux |
| M5 | Yes | |
| M6 | No | Decided on 2026-12-23: OPNsense is the first router, see section 11 |
| M7 | No | |

## 1. Goal and scope

NetworkScanner finds every reachable device on the local network and shows the open ports of selected devices. It must run on Windows and Android. Identification, diagnostics, monitoring, access control, security checks and integrations build on that core.

| Priority | Platforms |
|---|---|
| Required | Windows 10/11 desktop app, Android app |
| Needed for 24/7 features | Headless agent: Windows service, Linux (including Raspberry Pi), Docker on Linux |
| Later | macOS agent, iOS app |

The feature list mentions iOS, but the stated requirement is Windows and Android. iOS is therefore last. It needs a Mac to build and Apple's approval for multicast access.

**First usable release: milestone 1.** It scans the network and the ports of selected devices on both required platforms.

## 2. Platform limits that shape the design

An ordinary Android app cannot deliver the whole feature list. Android hides other devices' MAC addresses, blocks raw sockets and restricts background work. Features that depend on these run on the agent, and the Android app controls them remotely.

| Limit | Consequence |
|---|---|
| Android blocks reading the ARP table for apps targeting API 30 or higher. The [kernel policy change](https://android.googlesource.com/kernel/common/+/bdf56fbea560eea1e9c2793d69ba13cca2596d7d) covers the neighbour-table query. | **Changed on 2026-12-23:** the app is installed directly, so it declares API 29 and may read the table. On a phone where this is refused, the old limit applies: Android alone cannot reliably show MAC addresses or vendors. It uses names, services and ports instead, or gets MACs from a paired agent. |
| Android 17 adds a [local network permission](https://developer.android.com/privacy-and-security/local-network-permission), enforced for apps targeting API 37. | The app needs a permission screen and a useful state when permission is refused. |
| Android limits [`dataSync` foreground services](https://developer.android.com/develop/background-work/services/fg-service-timeout) to 6 hours in 24 (apps targeting Android 15+). Periodic WorkManager jobs run at most every 15 minutes. | Continuous monitoring runs on the agent. Android alone offers occasional checks only. |
| Windows does not allow sending TCP packets through raw sockets. | SYN scans on Windows need the Npcap driver. Connect scans need no driver or admin rights and are the default. |
| The free Npcap edition [may not be bundled or silently installed](https://npcap.com/oem/redist) without a paid licence. | Npcap is optional. Users install it themselves, and the app detects it. |
| An IPv6 /64 subnet has too many addresses to sweep. | IPv6 devices are found through multicast, neighbour tables and mDNS. |
| Phones often use a random MAC address per network. | A MAC is not a permanent identity. Vendor lookup, presence and auto-block must account for this. |
| A switched network does not deliver other devices' traffic to the scanner. | HTTP User-Agents and DHCP options are visible only in some cases, so they are supporting evidence and never required. |
| Docker Desktop containers do not sit directly on the LAN. | The Docker agent is supported on Linux with host networking. Windows uses the native service. |

## 3. Technology

| Area | Choice | Reason |
|---|---|---|
| Language and runtime | C# on .NET 10 LTS | One language and one scan engine for Windows, Android, Linux and Docker. Direct access to Windows network APIs. |
| UI | Avalonia, MVVM | Shared UI for desktop and mobile |
| Agent | ASP.NET Core with a hosted worker | Runs as a Windows service, systemd unit or container |
| Storage | SQLite, numbered SQL migrations | No server required |
| API | REST with OpenAPI, WebSocket for live events | Suits home automation and the app itself |
| Packet capture | SharpPcap (Npcap or libpcap), optional | SYN scan, DHCP observation, ARP features |
| PDF export | PDFsharp/MigraDoc | Permissive licence |
| Tests | xUnit, containers as scan targets | Repeatable results |

Alternatives considered:

- **Flutter with a Rust or Go engine:** strong mobile UI, but two languages and a native bridge to maintain.
- **Kotlin Multiplatform:** best Android integration, but weaker access to Windows network APIs.

.NET 11 is current but is a standard-term release. Stay on .NET 10 unless Android API 37 tooling requires .NET 11. Milestone 0 checks this, together with Avalonia's Android support.

## 4. Architecture

```
 Windows app            Android app
     |                      |
     +---- shared UI (Avalonia) ----+
                    |
              IScanBackend
              /          \
     LocalBackend      RemoteBackend --- HTTPS/WebSocket ---> Agent
          |                                                     |
          +-------------------- Core engine -------------------+
                                    |
                  Platform adapters: Windows / Android / Linux
```

- **Core engine:** platform-independent scanning, fingerprinting, change detection and storage.
- **Platform adapters:** everything that differs by OS. Each adapter reports its capabilities, such as `CanReadMac`, `CanSynScan` and `CanBlock`.
- **Backends:** the UI works the same against the local engine or a paired agent.
- **Capability-driven UI:** an unavailable feature is shown with the reason and the fix, for example "Needs a paired agent".

### Project layout

```
src/
  NetworkScanner.Core/              models, scan pipeline, fingerprinting, events
  NetworkScanner.Data/              SQLite repositories and migrations
  NetworkScanner.Platform.Windows/  SendARP, neighbour table, WLAN API, Npcap
  NetworkScanner.Platform.Android/  multicast lock, Wi-Fi, permissions
  NetworkScanner.Platform.Linux/    netlink, raw sockets, nl80211
  NetworkScanner.Client/            REST/WebSocket client, RemoteBackend
  NetworkScanner.UI/                shared views and view models
  NetworkScanner.Desktop/           Windows entry point
  NetworkScanner.Android/           Android entry point
  NetworkScanner.Agent/             service, scheduler, REST API
tests/
  NetworkScanner.Core.Tests/
  NetworkScanner.Integration.Tests/
data/                               OUI, port and fingerprint data
```

### Main data model

| Entity | Key fields |
|---|---|
| Network | id, name, subnet, gateway IP and MAC, SSID, known BSSIDs |
| Device | id, network, custom name, icon, location, notes, type, OS, vendor, trust state, critical flag, first seen, last seen, online |
| DeviceIdentifier | device, kind (MAC, mDNS name, UPnP UUID, hostname), value, is-random flag |
| DeviceAddress | device, IP, first seen, last seen |
| PortResult | device, port, protocol, state, service, banner, scan time |
| ScanRun | type, start, end, options, outcome |
| Event | time, type, severity, device, details |
| Person | name, assigned devices, presence history |
| Rule | target device or group, action, schedule |
| Measurement | type (ping, speed test), target, values, time |

Devices have several identifiers because neither IP nor MAC is stable. Matching uses the strongest available identifier. Uncertain matches are offered to the user as a merge suggestion and are never merged silently.

## 5. Core scan design

### Device discovery

1. Read active interfaces, addresses, prefix and gateway. Let the user choose when there are several (VPN, Hyper-V, Wi-Fi).
2. Calculate the address range. Warn before scanning anything larger than /22.
3. Run these probes in parallel, with limited concurrency:
   - ARP (Windows `SendARP`, Linux raw ARP)
   - ICMP echo
   - TCP connect to a few common ports. A refused connection also proves that the host is alive.
   - mDNS, SSDP and NetBIOS queries
   - IPv6 multicast ping to `ff02::1` and a neighbour-table read
4. Merge the responses into devices and show each one immediately.
5. Enrich in the background: reverse DNS, vendor, service details, device type.

A device that answers none of these probes cannot be detected. The UI should say "devices found", not promise a complete list.

### Port scan

- The user selects one or more devices and a profile: **Quick** (about 100 common ports), **Standard** (1-1024 plus common high ports), **Full** (1-65535) or **Custom**.
- The default method is TCP connect. SYN is offered only where the adapter supports it.
- Results are open, closed or filtered (no answer).
- Concurrency and timeouts adapt to measured latency. Starting limits are 200 connections on Windows and 64 on Android, to be tuned by testing.
- Open ports are mapped to service names from the IANA registry, then checked with a light banner, HTTP or TLS probe.
- Scans can be cancelled at any time and keep partial results.

### Fingerprinting

Each clue adds a weighted vote for a device type and OS: vendor, open ports, mDNS services, UPnP description, SNMP `sysDescr`, HTTP headers, TTL and, when available, DHCP options. The UI shows the result with its confidence and evidence. Rules live in a data file so they can change without a code release. A user's manual choice always wins.

## 6. Milestones

Sizes are relative (S, M, L, XL). Each milestone ends with something usable.

### M0: Setup and technical proof (M)

- Install the .NET 10 SDK, Android workload, JDK and Android SDK.
- Create the Git repository, solution, CI build and formatting rules.
- Build small prototypes for the risky points:
  - Avalonia app starting on Windows and on a physical Android phone
  - Ping, TCP connect and mDNS on Android, including the multicast lock
  - ARP lookup on Windows without admin rights
  - Local network permission on Android 17

**Done when:** both apps start, and each prototype has a recorded result. If Avalonia fails on Android, choose the UI alternative here, before feature work starts.

### M1: Find devices and scan ports (L), first usable release

- Interface selection, discovery pipeline and live device list
- Port scan for selected devices with profiles, progress and cancel
- MAC and vendor on Windows, with OUI data built in
- SQLite storage of devices and scan results
- Android permission flow
- Installable Windows package and signed Android APK

**Done when:**
- On a test /24 network, Windows finds every device that answers at least one probe. Target time is under 30 seconds.
- Android finds the same devices, except those that answer only ARP. Target time is under 60 seconds.
- Port results for a known test host match Nmap's connect scan on both platforms.

### M2: Identification and inventory (L)

- mDNS, SSDP/UPnP, NetBIOS and SNMP inspection
- Device type and OS fingerprinting with confidence
- Custom name, icon, location, notes, first and last seen, online status
- Device matching across IP changes and random MACs
- OUI database updates
- CSV and JSON export

**Done when:** at least 80% of a labelled set of test devices get the right type, and metadata survives an IP change.

### M3: Diagnostics (M)

- Ping monitor with RTT, jitter and packet loss
- Traceroute
- Forward and reverse DNS, plus WHOIS with RDAP preferred
- Wi-Fi signal and channel view. Both systems may require location permission, and Android limits scan frequency.
- Wake-on-LAN. Android needs a MAC from the agent or manual entry.
- Speed test with history, using LibreSpeed-compatible servers that the user can configure

**Done when:** each tool works on both platforms or explains why it cannot, and results agree with the system's own tools.

### M4: Agent, monitoring and alerts (XL)

- Agent as Windows service, systemd unit and Docker image (x64 and ARM64)
- Pairing by QR code, encrypted connection, access tokens
- REST API, WebSocket events and OpenAPI documentation
- Scheduled discovery and change detection: joined, left, IP or MAC changed, packet loss
- Searchable event timeline
- Alerts by webhook, MQTT, email and mobile push
- People and home/away status
- PDF export

A device is marked offline only after several missed checks and a grace period, because sleeping phones often stop answering.

Mobile push through Firebase needs a small relay service. Self-hosted ntfy is the first option because it avoids that dependency.

**Done when:** the agent runs for 7 days without a crash or steady memory growth, and an unknown device triggers an alert within two scan intervals.

### M5: Security checks (M)

- Gateway check: exposed HTTP, HTTPS, Telnet, SSH and UPnP IGD, plus outdated TLS and unencrypted login pages
- Camera and IoT detection by vendor, RTSP/ONVIF ports and responses
- Alerts for gateway MAC changes, duplicate ARP answers and unknown access points using a known SSID

The tool reports "possible camera", never certainty. A camera that is offline or on another network cannot be found. Password guessing is excluded. The gateway check gives advice on default credentials but does not try them.

**Done when:** simulated ARP spoofing and a test access point both raise alerts, and a normal mesh network raises none after setup.

### M6: Access control (L)

- **Router integration first.** Define one adapter interface and start with OPNsense. Later candidates are OpenWrt, FRITZ!Box, UniFi and MikroTik.
- **ARP isolation second**, on the agent only, off by default, and only for networks the user confirms they administer.
- Block, pause, schedules and device groups
- Quarantine of unknown devices until approved

Safeguards:
- The gateway, the agent and the controlling device can never be blocked.
- ARP isolation restores correct entries when it stops. A watchdog does the same after a crash.
- Quarantine starts in "notify only" mode, so existing devices are not cut off.
- Every action is written to the audit log.

ARP isolation is not a security boundary. IPv6, static ARP entries and protected switches can defeat it, and random MACs can evade per-device rules.

**Done when:** block, pause and schedules work through one real router, and stopping the agent abruptly restores connectivity.

### M7: Multiple sites and further platforms (XL)

- Self-hostable hub (ASP.NET Core, PostgreSQL). Agents connect outwards, so no port forwarding is needed.
- Inventory sync across sites and VLANs, with one agent per network segment
- Accounts with Owner, Admin and Viewer roles
- macOS agent and iOS app

**Done when:** two sites sync after being offline, and tests confirm that each role can do only what it should.

## 7. Feature coverage

"Agent" means that the app shows or controls the feature through a paired agent. The agent can run on the same Windows PC.

| Feature | Windows | Android | Milestone |
|---|---|---|---|
| **1. Discovery** | | | |
| Subnet and Wi-Fi scanning | Yes | Yes, without ARP | M1 |
| Hardware identification | Yes | Limited; full with agent | M1 |
| OS and device type | Yes | Yes, fewer clues | M2 |
| Service inspection | Yes | Yes | M2 |
| Inventory and metadata | Yes | Yes | M2 |
| **2. Diagnostics** | | | |
| Port scan, connect | Yes | Yes | M1 |
| Port scan, SYN | Optional, with Npcap | Agent | M4 |
| Ping and latency | Yes | Yes | M3 |
| Traceroute | Yes | Yes, to be proven | M3 |
| DNS, WHOIS, Wi-Fi analysis | Yes | Yes | M3 |
| Wake-on-LAN | Yes | Yes, MAC required | M3 |
| Speed test | Yes | Yes | M3 |
| **3. Monitoring** | | | |
| Background polling | Agent | Agent | M4 |
| Change detection | Agent | Agent | M4 |
| Event timeline | Agent | Agent | M4 |
| Notifications | Agent | Agent | M4 |
| Presence | Agent | Agent | M4 |
| **4. Access control** | | | |
| Block device | Agent | Agent | M6 |
| Auto-block quarantine | Agent | Agent | M6 |
| Pause and schedules | Agent | Agent | M6 |
| **5. Security** | | | |
| Router check | Yes | Yes | M5 |
| Camera and IoT scan | Yes | Yes, vendor clue needs agent | M5 |
| Evil twin and ARP spoofing | Yes; continuous with agent | Access point check only; rest by agent | M5 |
| **6. Platform** | | | |
| Clients and headless agent | Yes | Yes | M1, M4; iOS and macOS in M7 |
| Multi-network and cloud sync | Yes | Yes | M7 |
| REST API and webhooks | Agent | Agent | M4 |
| CSV and JSON export | Yes | Yes | M2 |
| PDF export | Yes | Yes | M4 |

## 8. Security and privacy of the tool itself

- The agent API requires authentication from the first version and listens only on the chosen network interface.
- The app pins the agent's certificate during pairing.
- Tokens and router passwords are kept in the operating system's secure storage. On Linux, they are in a file readable only by the service account.
- Packet-level functions run with the fewest rights possible. The desktop app never needs to run as administrator.
- Names, banners and descriptions received from devices are untrusted input. Limit their size, parse XML without external entities and escape them in every export.
- Presence history is personal data. It is off by default, has a retention limit and can be deleted.
- Before the first scan, the app tells users to scan only networks they own or are permitted to test.

## 9. Testing

| Level | Content |
|---|---|
| Unit | Address ranges, protocol parsers, fingerprint rules, device matching, state changes |
| Parser robustness | Malformed mDNS, SSDP, SNMP and NetBIOS packets |
| Integration | Containers with known open ports and services |
| Real devices | Windows 10 and 11, at least three Android versions including 17, a Raspberry Pi |
| Network | /24 network, VPN active, guest Wi-Fi with client isolation, IPv6 |
| Reference | Results compared with Nmap |

CI runs unit and integration tests on every change. Real-device tests run before each release.

## 10. Main risks

| Risk | Response |
|---|---|
| Avalonia on Android is not good enough | Test in M0. The core engine does not depend on the UI, so only the UI would change. |
| Users expect MAC addresses on Android | Declare API 29, which Google Play would refuse. Where Android still hides them, explain and offer agent pairing. |
| Google Play rejects the app. Its [policy](https://support.google.com/googleplay/android-developer/answer/16559646?hl=en) forbids unauthorised interference with other devices and networks. | Keep blocking out of the Play version at first, and offer an APK as well |
| Antivirus software flags the scanner | Sign releases, keep Npcap optional, report false positives |
| Fragile devices react badly to scans | Conservative defaults and a per-device "do not scan" option |
| Scope grows too large | Release after each milestone and review priorities before M4, M6 and M7 |

## 11. Open decisions

Work can start with the defaults below.

| Decision | Default | Needed by |
|---|---|---|
| Private use or public release? | Private use, APK installed directly | M1 |
| Oldest supported Android version | Android 10 (API 29) | M0 |
| Where will the agent run? | Windows service first, then Raspberry Pi/Docker | M4 |
| Which router should be supported first? | **Decided: OPNsense.** Its API should also be used to read the ARP table and DHCP leases, because they give names and MAC addresses for all VLANs, which a scan from another VLAN cannot see. | M6 |
| Self-hosted hub or hosted cloud? | Self-hosted | M7 |
| Is iOS really required? | **Decided: no** | M7 |

## 12. First steps

1. Install the toolchain and create the repository and solution.
2. Run the four M0 prototypes on a real Android phone and a Windows PC.
3. Record the results and confirm the UI choice.
4. Build the discovery pipeline in `Core` with the Windows adapter and a simple device list.
5. Add the connect port scan, then the Android adapter.
