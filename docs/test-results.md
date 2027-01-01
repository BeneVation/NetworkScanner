# Test results

Date: 2026-12-23, with additions from 2027-01-01.

## Passed

| Check | Result |
|---|---|
| Unit tests | 92 of 92: address ranges, parsers with broken packets, fingerprints, device matching, storage, port scanner |
| Integration tests | 4 of 4: agent (pairing, wrong certificate, wrong code, live updates, settings, read-only token), speed test against a local 40 Mbit/s server, every page of the app at phone and desktop width |
| Device search on Windows | 5 devices with names, MAC addresses, vendors and IPv6 in about 7.5 s. Only 8 addresses were searched. |
| Search of a full /24 network on Windows | 254 addresses in 7.7 s, 5 devices |
| Port scan on Windows | Standard profile on 127.0.0.1 in 4.1 s |
| DNS, WHOIS, traceroute, Wi-Fi list, router check on Windows | Ran on a real network with plausible results |
| Vendor list update | 40,775 vendors downloaded from the IEEE |
| MAC addresses on Windows | `SendARP` returns them without administrator rights |
| Start on Android | Android 11 and Android 17 |
| PDF report | Created on Windows and looked at |
| Windows packages | App and agent start without an installed SDK. The agent refuses requests without a token and closes its data folder to other accounts. |

## Open

| Check | Why it is open |
|---|---|
| Most functions on an Android phone | Only the start and the device search were tried, see the end of this file |
| Search of a real network behind a VPN or in another VLAN | Tested only against addresses of this computer |
| Local network permission on Android 17 | Not run, see the end of this file |
| Search of a full /24 network in under 60 s on Android | Not measured |
| MAC addresses on Android | The rules of the test phone allow it for apps that declare API 29. Not yet seen in the app. |
| Port results compared with Nmap | Nmap is not installed |
| 80% of a labelled set of devices recognised | No labelled set |
| Alerts by ntfy, webhook, MQTT and email to real servers | No servers set up |
| Speed test against a public server | Not run, to avoid the traffic |
| Wake-on-LAN with a sleeping computer | Not run |
| `install-agent.ps1` | Only its syntax is checked. It needs administrator rights. |
| Agent on Linux, on a Raspberry Pi and in Docker | On GitHub it passes the tests on Linux, and the Docker image starts. It has not run for longer, or on a Raspberry Pi. |
| Agent for 7 days without a crash | Not run |
| Alarm for real ARP spoofing and a real unknown access point | Checked only with made-up data |

## Android phone

A Xiaomi phone with Android 11. `adb install` was refused with `INSTALL_FAILED_USER_RESTRICTED`, so the APK was copied
to the phone and installed by hand. The app started and found devices. Devices appeared only when the search had
ended; this is fixed, and covered by a test. The time of a full search and the other functions have not been recorded
on the phone yet.

## Local network permission on Android 17

Android 17 asks for this permission only if an app targets API 37. The app targets API 29, so it has access without
asking. To test the permission anyway, build a variant:

1. Install `platforms;android-37.0` from the Android SDK and copy it to `platforms\android-37`.
2. Build `src\NetworkScanner.Android` with `-p:TargetApi37=true`. .NET 10 does not officially support API 37, so it warns
   with XA1008.
3. Install it, then run it once with the permission allowed and once with it refused.
