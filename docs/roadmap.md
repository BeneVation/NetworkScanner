# Roadmap

What NetworkScanner does today is in the [README](../README.md), and what has been tested in
[test-results.md](test-results.md). This page lists what is missing, and why some things work the way they do.

## Next: control who gets in

- Block a device, pause it, or give it a schedule, also for groups of devices
- Keep unknown devices out until you approve them. This starts as "notify only", so nothing is cut off by surprise.
- The router does the blocking. OPNsense comes first; OpenWrt, FRITZ!Box, UniFi and MikroTik may follow. OPNsense can
  also deliver names and MAC addresses from all VLANs, which a scan from another VLAN cannot see.

The router, the agent and the device you use for control can never be blocked, and every action is written to a log.

## Later: several sites

- One place to see several networks, hosted by yourself. Agents connect outwards, so no port forwarding is needed.
- Accounts with different rights

## Smaller gaps

- Installer for Windows, and signed programs
- Pairing by QR code. Today you compare a check code.
- SYN scan with Npcap, as an option
- On Linux: Wi-Fi view and IPv6 neighbours

## Not planned

- **Guessing passwords.** The router check gives advice on default passwords, but never tries them.
- **iOS.** It needs a Mac to build, and Apple's approval to search the network.
- **Google Play.** The app declares Android API 29 to read MAC addresses, which the store does not accept.

## Limits of the systems

| Limit | What it means |
|---|---|
| Android hides MAC addresses from apps made for API 30 or later. | The app declares API 29. Where a phone still hides them, a paired agent delivers them. |
| Android restricts work in the background. | Continuous watching is the job of the agent. |
| Windows does not send TCP packets through raw sockets. | Port scans use normal connections, which need no special rights. |
| Phones often use a random MAC address for each network. | A MAC address is not a permanent identity, so the app also compares names and services. |
| An IPv6 network has too many addresses to try them all. | IPv6 devices are found by multicast, the neighbour table and mDNS. |
| Docker Desktop containers do not sit directly in the network. | The agent in Docker needs Linux and `--network host`. |
