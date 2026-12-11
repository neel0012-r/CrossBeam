<div align="center">

<img src="assets/icon-512.png" alt="CrossBeam Icon" width="96" height="96" />

# CrossBeam

**Zero-install PC ↔ Phone file & text portal for Windows 10/11 — drag anything to your screen edge to beam it to your phone.**

[![Release](https://img.shields.io/badge/Version-1.0.0-38BDF8?style=flat-square)](#)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64)-0A84FF?style=flat-square)](#)
[![Runtime](https://img.shields.io/badge/.NET%2010-WinUI%203%20%2B%20Mica-38BDF8?style=flat-square)](#)
[![License](https://img.shields.io/badge/License-MIT-10E88A?style=flat-square)](LICENSE)

</div>

---

## Install (Windows 10/11 x64)

Download **`CrossBeamSetup.exe`** (`< 1 MB` online installer) from [GitHub Releases](https://github.com/neel0012-r/CrossBeam/releases):

1. Run `CrossBeamSetup.exe` — it fetches the latest verified release archive (`CrossBeam-win-x64.zip` + SHA-256) directly from GitHub Releases.
2. Enables **Startup with Windows** by default (`0%` idle CPU listener), creates Desktop & Start Menu shortcuts, and launches CrossBeam.
3. CrossBeam automatically checks for updates once per day (or manually from the sidebar / **Privacy & security** tab).

---

## Why CrossBeam?

Sending a photo, APK, ZIP, movie, or link between your Windows PC and phone shouldn't require messaging yourself on WhatsApp, installing bloated companion apps, or opening upload websites every time.

- **Two-Stage Screen-Edge Trigger:** Stays completely invisible at rest. Hold & drag any file, folder, image, or link near your screen edge (`Right` default, or `Left` / `Top`) to peek out a slim edge handle bar — glide onto it and the Win11-style drop pill expands smoothly.
- **Pair Once for a Lifetime (Zero Phone App):** Scan the QR code on Home once in Chrome/Safari and **Add to Home Screen**. Uses a 256-bit cryptographic bond + `<pc-name>.local` mDNS + fixed port (`58921`) with a Raw IP fallback QR.
- **Bidirectional Pocket & Clean Item Removal:** Phone UI (`All` / `From PC` / `Sent`) shows files and text in both directions, with 1-tap **Remove** controls on both PC and phone.
- **0.0% Idle CPU & 0.0 MB UI RAM When Closed:**
  - `CrossBeam.UI.exe` uses **WinUI 3 (`Microsoft.WindowsAppSDK 2.3.1`) + MicaBackdrop** with a clean Windows 11 Settings sidebar, and **exits completely (`0.0 MB`)** when closed.
  - `CrossBeam.Worker.exe` is a headless `WinExe` (zero WinUI/XAML loaded) woken solely by Windows COM `IDropTarget` (`RegisterDragDrop`), `RegisterHotKey` (`Ctrl+Alt+B`), and async `TcpListener` sockets — trimming its working set when idle.
- **All File Types & Multi-GB Streaming:** Supports every file format, auto-zips dropped folders, handles clipboard images/text, and streams multi-GB files in 64 KB chunks without buffering files in RAM.
- **Up to 3 Bonded Devices:** Choose **Send to default phone**, **Send to all phones**, or **Ask every time on drop** directly on the Drop Pill.

---

## Security & Privacy

- **Zero Cloud / Zero Telemetry:** Strictly binds to private LAN / loopback interfaces with zero external web CDNs (GitHub is contacted solely for optional release update checks).
- **DPAPI Secret Protection:** Bonded device records are encrypted at rest via Windows `CryptProtectData` (`CurrentUser` scope) in `%LocalAppData%\CrossBeam\bonds.dat`.
- **Constant-Time Auth:** Every API, SSE, upload, and download call validates a 256-bit Bearer secret using `CryptographicOperations.FixedTimeEquals`.
- **Path Traversal Defense:** `FilenameSanitizer` strips directory segments, reserved Windows device names (`CON`, `NUL`, `COM1`...), and guarantees all received files remain inside your configured download folder.

---

## Architecture

| Project | Responsibility | Runtime Footprint |
|---|---|---|
| `CrossBeam.Core` | Security, DPAPI bond store, `PocketStore`, QR encoder, `TcpListener` HTTP/SSE server, mDNS responder, Update checker, embedded PWA assets | Shared library |
| `CrossBeam.Worker` | Headless `WinExe` tray icon, `WH_MOUSE_LL` drag-proximity handle + COM `IDropTarget` strip, smooth animated GDI+ layered drop pill, `Ctrl+Alt+B` hotkey, User-SID Named Pipe IPC | `0.0%` idle CPU, trimmed working set |
| `CrossBeam.UI` | WinUI 3 + `MicaBackdrop` Windows 11 Settings-style desktop dashboard, first-run walkthrough & auto-updater | Exits completely (`0.0 MB` when closed) |
| `installer/CrossBeamSetup.cs` | Standalone `< 1 MB` online GitHub Releases installer & uninstaller (`csc.exe` / WPF) | On-demand setup only |
| `CrossBeam.Tests` | xUnit security, streaming HTTP, sanitizer, QR, edge geometry, update checker & IPC tests | Test suite |

---

## Build & Package Release

Requires **.NET 10 SDK** and Windows 10/11 (x64):

```powershell
# Build entire solution
dotnet build CrossBeam.sln -p:Platform=x64 -c Release

# Run all automated tests
dotnet test tests/CrossBeam.Tests/CrossBeam.Tests.csproj -p:Platform=x64 -c Release

# Build CrossBeam-win-x64.zip + CrossBeam-win-x64.zip.sha256 + CrossBeamSetup.exe into .\publish\
.\build-release.ps1
```

Upload `publish\CrossBeamSetup.exe`, `publish\CrossBeam-win-x64.zip`, and `publish\CrossBeam-win-x64.zip.sha256` to a GitHub Release tagged `v1.0.0`.

> **Firewall Note:** On first LAN use, click **Allow Firewall** on the Home tab (or **Allow in Windows Firewall** in Settings) so Windows permits incoming connections from your phone on port `58921`.

---

## License

Released under the [MIT License](LICENSE).
