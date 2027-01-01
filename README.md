<div align="center">
  <img src="docs/icon.svg" alt="" width="112">
  <h1>NetworkScanner</h1>
  <p><strong>Do you know what is on your network?</strong><br>
  See every device that answers, find the open doors, and spot the ones you never invited.</p>

  [![CI](https://github.com/BeneVation/NetworkScanner/actions/workflows/ci.yml/badge.svg)](https://github.com/BeneVation/NetworkScanner/actions/workflows/ci.yml)
  [![License: MIT](https://img.shields.io/badge/license-MIT-1C4FD6)](LICENSE)
  ![Windows and Android](https://img.shields.io/badge/runs%20on-Windows%20%7C%20Android-0B1F4B)

  **[Download](https://github.com/BeneVation/NetworkScanner/releases)** · [Get started](#get-started) · [Agent](docs/agent.md)
</div>

![The Windows app shows ten devices. One of them is new: an unknown camera.](docs/screenshots/windows-devices.png)

TVs, speakers, plugs, cameras, the old NAS in the basement: a home network fills up faster than anyone keeps a list.
NetworkScanner makes that list for you. One tap, and you see what is there, who made it and what it offers to the rest
of the network.

Free, open source, no account, no ads, no cloud.

## What you can do with it

- **Find the stranger.** New devices stand out until you approve them. The app tells you what it thinks a device is,
  how sure it is, and why.
- **Close open doors.** Scan one device or all of them for open ports, and see which services are not encrypted.
- **Look for cameras.** Staying in a holiday flat, and the host agrees to a check? See which devices could be a camera.
- **Fix slow Wi-Fi.** Ping, traceroute, a channel view and a speed test with history show where it gets stuck.
- **Keep an inventory.** Give devices names and notes, then export everything as CSV, JSON or PDF.
- **Sleep well.** Put the optional [agent](docs/agent.md) on a computer that stays on. It watches around the clock and
  sends an alert when an unknown device appears.

<div align="center">
  <img src="docs/screenshots/phone-devices.png" alt="Device list on a phone" width="24%">
  <img src="docs/screenshots/phone-ports.png" alt="Open ports of a NAS, two of them not encrypted" width="24%">
  <img src="docs/screenshots/phone-cameras.png" alt="A possible camera, with the reasons" width="24%">
  <img src="docs/screenshots/phone-speed.png" alt="Speed test with earlier results" width="24%">
  <p><em>All devices in these pictures are made up.</em></p>
</div>

## Get started

Get the files from [Releases](https://github.com/BeneVation/NetworkScanner/releases).

| You have | Take | Then |
|---|---|---|
| Windows 10 or 11 | `NetworkScanner-win-x64.zip` | Unpack it and start `NetworkScanner.Desktop.exe`. No installation, no administrator rights. |
| Android 10 or later | `NetworkScanner.apk` | Open the file on the phone and allow the installation. No root. |
| A PC, server or Raspberry Pi that stays on | `NetworkScanner.Agent-...` | Follow the [agent guide](docs/agent.md). |

Windows and Google Play Protect may warn you, because the app is not from a store and its maker is unknown to them. If
you prefer, [build it yourself](#build-it-yourself).

Then tap **Find devices**. A network with 254 addresses took about 8 seconds in our test on Windows.

> **Scan only networks you own or are permitted to test.** Scanning other networks can be illegal.

## What is inside

| Area | Functions |
|---|---|
| Discovery | ARP, ping, TCP, mDNS, UPnP, ONVIF, NetBIOS, SNMP, IPv6 |
| Ports | 111 common ports, 1 to 1024 plus common high ports, all 65,535, or your own choice |
| Tools | Ping monitor, traceroute, DNS, WHOIS, Wi-Fi channels, Wake-on-LAN, speed test |
| Protection | Router check, cameras and smart devices, signs of ARP spoofing and fake access points |
| With the agent | Searches every few minutes, event history, who is home, alerts by ntfy, webhook, MQTT or email, REST API |

**Good to know:**

- A device that answers nothing stays invisible. No scanner can promise a complete list.
- Port scans use TCP. UDP ports are not checked.
- Networks behind a router or VPN can be added under **More**, **Network**. MAC addresses and vendors do not cross a
  router, so they are missing there.
- This is an early version. Blocking devices and managing several sites are planned, but not built. See the
  [plan](implementationplan.md) and [what has been tested](docs/test-results.md).

## Your data stays yours

Devices, names and results stay on your device, and on your agent if you use one. Only WHOIS, the speed test, traceroute
and the vendor list update contact the internet. Alerts go only to the services you set up.

Exported scans describe a real network in detail: addresses, device names and serial numbers. Please do not attach them
to issues. Git ignores files named `network-*.csv`, `.json` and `.pdf`.

## Build it yourself

You need the .NET SDK version from [global.json](global.json). The Android app also needs the `android` workload,
OpenJDK 21 and the Android SDK (platform 36, build-tools 36).

Run these in PowerShell from the repository root:

```powershell
dotnet build NetworkScanner.slnx
dotnet test tests\NetworkScanner.Core.Tests
dotnet test tests\NetworkScanner.Integration.Tests       # starts an agent on 127.0.0.1:18443 and opens every page
dotnet run --project src\NetworkScanner.Desktop          # Windows app
dotnet run --project src\NetworkScanner.Agent            # agent in the console
dotnet run --project prototypes\ProbeCli -- find         # scan engine in the console; without arguments it lists its commands
.\deploy\package.ps1                                     # everything that can be installed, into "artifacts"
```

<details>
<summary>Toolchain without administrator rights</summary>

If your tools are under `%USERPROFILE%\tools`, in the folders `dotnet`, `jdk` and `android-sdk`, run `. .\env.ps1` first.
</details>

<details>
<summary>Install your own Android build</summary>

Connect a phone with USB debugging enabled:

```powershell
.\deploy\package.ps1 -Only Android
adb install -r artifacts\NetworkScanner.apk
```

Watch the phone while installing: Google Play Protect may ask for a confirmation. Xiaomi phones also need "Install via
USB" in the developer options.

The app declares Android API 29 on purpose, because Android hides MAC addresses from newer apps. The APK is signed with
the debug key of the computer that built it, so it is not meant for a store.
</details>

<details>
<summary>Packages and releases from GitHub</summary>

The workflow **Release** builds all packages on GitHub:

- **Test build:** open **Actions**, **Release**, **Run workflow**. The files are attached to the run.
- **Release:** push a tag of the form `v1.2.3`. The files appear under **Releases**, and the programs show that version.

```powershell
git tag v0.1.0
git push origin v0.1.0
```

Android installs an update only if it is signed with the same key as the installed app. Store your key once as the
repository secret `ANDROID_KEYSTORE`. This copies it to the clipboard as text:

```powershell
[Convert]::ToBase64String([IO.File]::ReadAllBytes("$env:LOCALAPPDATA\Xamarin\Mono for Android\debug.keystore")) | Set-Clipboard
```

Keep the key file private and keep a backup. Whoever has it can sign updates for your app.
</details>

<details>
<summary>Data files and pictures</summary>

- `data\update-data.py` turns the vendor list (IEEE) and the port names (IANA) into the built-in lists.
- `data\fingerprints.json` holds the rules for device types. Edit it to teach the scanner new devices.
- Set `NS_SHOTS` to a folder to get a picture of every page from the integration tests. The pictures above come from
  there.
</details>

## License

[MIT](LICENSE), made by [BeneVation](https://github.com/BeneVation)
