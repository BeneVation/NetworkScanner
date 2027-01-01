<img src="docs/icon.svg" alt="" width="96">

# NetworkScanner

Finds the devices on a local network and shows their open ports. Runs on Windows and Android. An optional
[agent](docs/agent.md) for Windows and Linux watches the network around the clock and sends alerts.

**Scan only networks you own or are permitted to test.**

## What it does

- Finds devices by ARP, ping, TCP, mDNS, UPnP, ONVIF, NetBIOS and SNMP, and guesses what each one is
- Scans TCP ports. UDP ports are not checked.
- Keeps an inventory with names and notes, and exports it as CSV, JSON or PDF
- Tools: ping, traceroute, DNS, WHOIS, Wi-Fi list, Wake-on-LAN, speed test, router check
- With the agent: continuous search, event timeline, and alerts by ntfy, webhook, MQTT or email

Networks behind a router or VPN can be added under **More**, **Network**. MAC addresses and vendors do not cross a
router, so they are missing there.

Milestones 1 to 5 of the [plan](implementationplan.md) are built; the plan lists what is missing. Blocking devices and
managing several sites are not built. What has been tested, and what has not: [docs/test-results.md](docs/test-results.md).
The design is a [clickdummy](docs/clickdummy/index.html) with made-up devices; open the file in a browser.

## Build

You need the .NET SDK version from [global.json](global.json). The Android app also needs the `android` workload,
OpenJDK 21 and the Android SDK (platform 36, build-tools 36).

`env.ps1` is for a toolchain without admin rights under `%USERPROFILE%\tools`, in the folders `dotnet`, `jdk` and
`android-sdk`. Dot-source it first if yours is there, and skip it otherwise.

Run these in PowerShell from the repository root:

```powershell
. .\env.ps1
dotnet build NetworkScanner.slnx
dotnet test tests\NetworkScanner.Core.Tests
dotnet test tests\NetworkScanner.Integration.Tests       # starts an agent on 127.0.0.1:18443 and opens every page
dotnet run --project src\NetworkScanner.Desktop          # Windows app
dotnet run --project src\NetworkScanner.Agent            # agent in the console
dotnet run --project prototypes\ProbeCli -- find         # scan engine in the console; without arguments it lists its commands
.\deploy\package.ps1                                     # everything that can be installed, into "artifacts"
```

Set `NS_SHOTS` to a folder to get a picture of every page from the integration tests.

## Install on Android

Connect a phone with USB debugging enabled:

```powershell
.\deploy\package.ps1 -Only Android
adb install -r artifacts\NetworkScanner.apk
```

Watch the phone while installing: Google Play Protect may ask for a confirmation. Xiaomi phones also need "Install via
USB" in the developer options.

The app declares Android API 29 on purpose, because Android hides MAC addresses from newer apps. The APK is signed with
the debug key of the computer that built it, so it is not meant for a store.

## Packages from GitHub

The workflow **Release** builds all packages on GitHub:

- **Test build:** open **Actions**, **Release**, **Run workflow**. The files are attached to the run.
- **Release:** raise `ApplicationVersion` and `ApplicationDisplayVersion` in
  [NetworkScanner.Android.csproj](src/NetworkScanner.Android/NetworkScanner.Android.csproj), then push a tag such as `v0.2`.

Android installs an update only if it is signed with the same key as the installed app. Store your key once as the
repository secret `ANDROID_KEYSTORE`. This copies it to the clipboard as text:

```powershell
[Convert]::ToBase64String([IO.File]::ReadAllBytes("$env:LOCALAPPDATA\Xamarin\Mono for Android\debug.keystore")) | Set-Clipboard
```

Keep the key file private and keep a backup. Whoever has it can sign updates for your app.

## Privacy

Devices, names and results stay on your device, and on your agent if you use one. Only WHOIS, the speed test, traceroute
and the vendor list update contact the internet. Alerts go to the services you set up.

Exported scans describe a real network in detail: addresses, device names and serial numbers. Do not attach them to
issues. Git ignores files named `network-*.csv`, `.json` and `.pdf`.

## Data files

`data\update-data.py` turns the vendor list (IEEE) and the port names (IANA) into the built-in lists.
`data\fingerprints.json` holds the rules for device types; edit it to teach the scanner new devices.

## License

[MIT](LICENSE)
