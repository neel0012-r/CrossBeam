<div align="center">

<img src="assets/icon-512.png" alt="CrossBeam Icon" width="104" height="104" />

# CrossBeam

**Drag anything to your Windows screen edge. Beam it straight to your phone.**  
*Ultra-light local Wi-Fi portal for Windows 10/11 — zero cloud, zero phone app install, `0.0%` idle CPU.*

[![Website](https://img.shields.io/badge/Website-Live%20Portal%20%26%20Demo-38BDF8?style=for-the-badge)](https://neel0012-r.github.io/CrossBeam/)
[![Download](https://img.shields.io/badge/Download-CrossBeamSetup.exe-0EA5E9?style=for-the-badge)](https://github.com/neel0012-r/CrossBeam/releases/latest/download/CrossBeamSetup.exe)

[![Version](https://img.shields.io/badge/Version-1.1.1-38BDF8?style=flat-square)](https://github.com/neel0012-r/CrossBeam/releases)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64)-0A84FF?style=flat-square)](#install-windows-1011-x64)
[![Runtime](https://img.shields.io/badge/.NET%2010-WinUI%203%20%2B%20Mica-38BDF8?style=flat-square)](#architecture)
[![License](https://img.shields.io/badge/License-MIT-10E88A?style=flat-square)](LICENSE)

</div>

---

## Live Website & Interactive Demo

Explore CrossBeam visually, test the **interactive screen-edge drag simulator**, inspect real Windows & Phone screenshots, and view auto-synced release changelogs on the official site:

> **Website:** **[https://neel0012-r.github.io/CrossBeam/](https://neel0012-r.github.io/CrossBeam/)** *(source in [`docs/index.html`](docs/index.html) — automatically synced with every GitHub Release & `build-release.ps1` run)*

---

## Install (Windows 10/11 x64)

Download **`CrossBeamSetup.exe`** (`~60 KB` slim online installer) from **[GitHub Releases](https://github.com/neel0012-r/CrossBeam/releases/latest)**:

1. Run **`CrossBeamSetup.exe`** — downloads the verified release package (`CrossBeam-win-x64.zip` + SHA-256), sets up silent Windows startup (`0.0%` idle CPU), creates Desktop & Start Menu shortcuts, and launches CrossBeam.
2. **Built-In Fast Delta Updates:** CrossBeam checks GitHub Releases once daily (or on manual click) and updates app binaries via **`CrossBeam-app.zip`** (`~1 MB` delta patch) without re-downloading the full runtime every time.

---

## Key Features

- **Two-Stage Screen-Edge Portal (Browser & Explorer Ready):** Stays 100% invisible at rest and auto-hide taskbar safe. Drag files, folders, browser text selections, or browser downloads near your edge (`Right`, `Left`, or `Top`) to glide out a slim peek bar — hover onto it to smoothly expand the DPI-crisp **Drop Pill** and drop strictly inside the box, or pull back anytime to cancel and re-enter cleanly.
- **Pair Once, Bonded Forever (Android & iOS Safari):** Scan the QR code on Home (or click the `?` guide for **Direct Wi-Fi QR** vs **`.local` Auto-IP QR**) and **Add to Home Screen**. Syncs bonded tokens straight into your Home Screen shortcut (`#bond=...` manifest lock) and provides separate **Gallery**, **Files**, and **Camera (Photo/Video)** pickers + HTTP clipboard paste support.
- **Bidirectional Pocket & Instant Sync:** Phone web portal (`All` / `From PC` / `Sent`) lets you send photos, camera captures, files, links, and OTPs in both directions, with one-tap **Remove** synced across PC & phone.
- **Official Windows Notifications:** Sends clean native Windows notifications when beaming from the screen edge or receiving items from your phone (staying quiet during in-app sends).
- **Split `0.0%` Idle CPU Engine & Session-Smart Window:**
  - `CrossBeam.UI.exe` runs **WinUI 3 + MicaBackdrop** matching Windows 11 Settings, opens centered without vertical scrolling on Home, remembers your resized size across tray reopens until Windows restarts, and **exits completely (`0.0 MB` UI RAM)** when closed.
  - `CrossBeam.Worker.exe` is a headless `WinExe` driven purely by OS hooks (`WH_MOUSE_LL`, COM `IDropTarget`, `RegisterHotKey` `Ctrl+Alt+B`, and async `TcpListener` sockets) with `0.0%` idle CPU.
- **All File Types & Multi-GB Streaming:** Folders auto-zip cleanly, clipboard screenshots/text beam with `Ctrl+Alt+B`, and 4GB+ videos stream directly in 64 KB chunks without buffering in RAM.
- **Up to 3 Bonded Devices:** Route drops to your **Default phone**, **All phones**, or **Ask every time on drop** right on the edge pill.

---

## Security & Privacy

- **Zero Cloud & Zero Tracking:** Strictly operates over your private LAN / Wi-Fi hotspot (`192.168.x.x` / `10.x.x.x` / `.local`). GitHub is contacted solely when checking or installing app updates.
- **DPAPI Encrypted Credentials:** Bonded phone secrets are encrypted per Windows user via `CryptProtectData` (`CurrentUser` scope) in `%LocalAppData%\CrossBeam\bonds.dat`.
- **Constant-Time Auth:** Every API, SSE stream, upload, and download endpoint verifies its 256-bit Bearer secret using `CryptographicOperations.FixedTimeEquals`.
- **Path Traversal Protection:** `FilenameSanitizer` strips directory traversal segments and reserved Windows device names (`CON`, `NUL`, `COM1`...), keeping all received files strictly inside your download folder.

---

## Architecture

| Component | Responsibility | Runtime Footprint |
|---|---|---|
| `CrossBeam.Core` | Security, DPAPI bond store, `PocketStore`, QR encoder, `TcpListener` HTTP/SSE server, mDNS responder, update checker & embedded phone PWA | Shared library |
| `CrossBeam.Worker` | Headless tray icon, native Windows notifications, `WH_MOUSE_LL` drag-proximity + COM `IDropTarget`, animated layered pill, `Ctrl+Alt+B` hotkey, User-SID Named Pipe IPC | `0.0%` idle CPU, trimmed working set |
| `CrossBeam.UI` | WinUI 3 + `MicaBackdrop` Windows 11 Settings dashboard, built-in updater & session window persistence | Exits cleanly (`0.0 MB` on close) |
| `installer/CrossBeamSetup.cs` | Slim dark-emerald online setup wizard (`csc.exe` / WPF) with SHA-256 verification | On-demand setup only |
| `docs/index.html` | Interactive product site & live screen-edge simulator, auto-synced with GitHub Releases & `build-release.ps1` | Static GitHub Pages |
| `CrossBeam.Tests` | xUnit tests for security, HTTP streaming, path sanitizer, QR, edge geometry, updates & IPC | Automated test suite |

---

## Build & Package Release

Requires **.NET 10 SDK** on Windows 10/11 (`x64`):

```powershell
# Run automated test suite
dotnet test tests/CrossBeam.Tests/CrossBeam.Tests.csproj -p:Platform=x64 -c Release

# Build release packages, delta patch, setup wizard, and sync docs/index.html + README.md
.\build-release.ps1
```

This outputs ready-to-upload release artifacts into `.\publish\` (`CrossBeamSetup.exe`, `CrossBeam-app.zip`, `CrossBeam-app.zip.sha256`, `CrossBeam-win-x64.zip`, `CrossBeam-win-x64.zip.sha256`) and updates [`docs/release-manifest.json`](docs/release-manifest.json), [`docs/index.html`](docs/index.html), and [`README.md`](README.md).

> **GitHub Pages Setup:** In your GitHub repo go to **Settings → Pages → Build and deployment → Deploy from a branch (`main`, folder `/docs`)** to publish your live website at `https://neel0012-r.github.io/CrossBeam/`.

> **Firewall Note:** On first LAN use, click **Allow Firewall** on Home (or **Allow in Windows Firewall** in Settings) so Windows permits phone traffic on local port `58921`.

---

## License

Released under the [MIT License](LICENSE).
