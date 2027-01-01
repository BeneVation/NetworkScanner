# M0 results

Date: 2026-12-22

## Summary

| Item | Status |
|---|---|
| Toolchain installed | Done |
| Git repository, solution, formatting rules | Done |
| CI build | Passed on GitHub on 2027-01-01 |
| Avalonia app starts on Windows | Passed |
| Avalonia app starts on a physical Android phone | Passed on 2026-12-23, Android 11 |
| Ping, TCP connect, mDNS and multicast lock on Android | The device search works; the single probes were not recorded |
| ARP lookup on Windows without admin rights | Passed |
| Local network permission on Android 17 | **Pending: needs an Android 17 device** |

The pending row needs an Android 17 device. The UI choice, Avalonia, is confirmed on both platforms.

## Windows prototype results

Run with `dotnet run --project prototypes\ProbeCli` on Windows 11 over Wi-Fi, target
the gateway.

| Probe | Result |
|---|---|
| ARP (`SendARP`) | Returned the gateway MAC while not running as administrator |
| ICMP ping | Success, 3 ms |
| TCP connect (53, 80, 443, 445) | 53 open, the other three filtered |
| mDNS, unicast reply | 2 other hosts answered |
| mDNS, multicast reply on port 5353 | 2 other hosts answered |

The desktop app was started and showed its main window. The probes were run through the console tool,
not through the button in the window.

## .NET 10 or .NET 11

The plan asks M0 to check this.

- .NET 10 Android packs stop at API 36.1. API 37 reference packs ship only in the .NET 11 band (37.2.x).
- The default build therefore targets API 36. On Android 17 such an app gets local network access
  implicitly, according to the
  [Android documentation](https://developer.android.com/privacy-and-security/local-network-permission),
  which calls this temporary.
- For the permission prototype, `-p:TargetApi37=true` raises only `targetSdkVersion` in the manifest.
  It builds on .NET 10 with warning XA1008. This is not a supported configuration and has not been run
  on a device.
- The variant needs `platforms;android-37.0` from the Android SDK, copied to `platforms\android-37`.

**Open decision:** stay on .NET 10 while targeting API 36, or move to .NET 11 (standard-term support) to
target API 37. Targeting 36 is enough for an APK installed directly, which is the plan's default.

## Android test steps

1. Enable USB debugging, connect the phone, confirm the prompt. `adb devices` must list it.
2. Install as described in the [README](../README.md).
3. In the app, confirm that you may scan the network, choose it, and tap **Find devices**.
4. Android 17 only, for the permission: build with `-p:TargetApi37=true`, install, then run once with the permission
   allowed and once with it refused.
