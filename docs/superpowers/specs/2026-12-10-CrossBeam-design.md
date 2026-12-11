# CrossBeam — Design Specification

**Date:** 2026-12-10  
**Status:** Ready for User Approval (Builder Check Completed)  
**Target Directory:** `C:\Users\Admin\.gemini\antigravity\scratch\CrossBeam`  
**License:** MIT (Open-Source / GitHub Ready)

---

## 1. Intent & Why

Windows users constantly juggle files, screenshots, links, and text between their PC and phone using clunky workarounds (messaging themselves on WhatsApp/Telegram, installing bloated companion apps, or opening browser upload sites every single time).

**CrossBeam** introduces a zero-friction, spatial PC ↔ Phone portal for Windows 10/11:
- **Drag-to-Edge Magic:** Hold and drag *any* file, folder, image, or text to the configured edge of your Windows monitor (`Right`, `Left`, or `Top`). Only while dragging near that edge does a sleek drop capsule slide out — drop it, and it beams straight onto your phone over local Wi-Fi.
- **Pair Once for a Lifetime:** Scan a QR code once in your phone's normal browser (Chrome/Safari — zero app store download), pin it to your Home Screen, and keep a persistent cryptographic bond that auto-reconnects even if your PC's Wi-Fi IP changes.
- **WinUI 3 Native Polish + Ultra-Light Background Engine:** Follows the exact Windows 11 Settings aesthetic (Mica backdrop, custom titlebar, left-side navigation tabs) while keeping background CPU at `0.0%` and completely exiting the heavy UI process when closed (`0.0 MB` UI RAM).

---

## 2. Goals, Non-Goals, and Anti-Goals

### Goals
- Support **all file types** (`*/*`: documents, images, videos, `.exe`, `.zip`, `.apk`, audio, multi-file drops, and folders auto-zipped cleanly) plus **plain text, URLs, and clipboard items**.
- **Edge trigger only appears during an active drag** near the configured monitor edge (`Right` default, `Left`, or `Top` selectable in Settings).
- **100% event-driven `0.0%` idle CPU** and **minimal background memory** via split Worker + UI process architecture (`0.0 MB` UI RAM when window is closed).
- **Lifetime 1-time bond** using a 256-bit cryptographic token + fixed port + mDNS (`<pc-name>.local`) + Home Screen PWA bookmark.
- **Clean, mobile-friendly phone browser UI** with instant chunked streaming (handles multi-GB files without buffering whole files in RAM).
- **100% secure & open-source GitHub ready:** strict token auth, DPAPI encrypted secret storage on Windows, path-traversal protection, MIT license, `.gitignore`, clean `README.md`, and automated tests.

### Non-Goals
- Internet/cloud relay outside the local network (LAN / Mobile Hotspot / USB tether only in v1 — zero external servers, zero telemetry).
- Native Android APK or iOS App Store app in v1 (zero-install mobile browser PWA instead; note mobile OS background limits when phone screen is locked).
- Requiring HTTPS self-signed certificates that trigger scary mobile browser security warnings on LAN IPs.

### Anti-Goals
- Never poll the mouse cursor in a `while` loop or burn background CPU when idle.
- Never keep WinUI 3 / WindowsAppSDK loaded in memory when the user closes the dashboard window.
- Never allow unauthenticated LAN peers on the same Wi-Fi to upload, download, or read clipboard/transfers.
- Never write received files outside the user's configured download folder (e.g., via `../` filename injection).

---

## 3. Technical Constraints

- **Platform:** Windows 10 (1809+) / Windows 11 (x64)
- **Installed Toolchain:** `.NET 10 SDK` (`10.0.404`) + `Microsoft.WindowsAppSDK 2.3.1` (WinUI 3)
- **Mobile OS Reality:** Android Chrome and iOS Safari suspend closed/locked browser tabs; therefore, when the phone screen is locked, PC → Phone items queue safely in the Worker's pocket and sync in `< 0.3s` the moment the user taps their saved CrossBeam Home Screen icon.
- **Windows Firewall Reality:** Incoming LAN traffic on private/public profiles is blocked by default until allowed; CrossBeam must surface a clear 1-click Firewall setup action (elevated `netsh` command only on explicit user click).

---

## 4. Approaches Considered

### Approach A: Split Headless Win32/C# Worker + On-Demand WinUI 3 (.NET 10) UI *(Chosen)*
- **`CrossBeam.Worker.exe` (`<OutputType>WinExe</OutputType>`):** References only `CrossBeam.Core` (zero WinUI 3, zero XAML, zero WindowsAppSDK). Runs silently in the system tray with an invisible 4px edge window registered via COM `IDropTarget` (`RegisterDragDrop`), a pure user-mode async `TcpListener` HTTP/1.1 + SSE LAN server, an mDNS UDP responder, and `RegisterHotKey`. Uses a lightweight native Win32 layered drop capsule (`< 15 ms` pop-out) so quick drag-and-drop never boots the 128 MB WinUI 3 runtime. Calls `SetProcessWorkingSetSize(-1, -1)` after activity to trim working-set RAM (`~4–8 MB` idle, `0.0%` CPU). Can also be stopped completely from Tray/UI (`0.0 MB` RAM).
- **`CrossBeam.UI.exe` (WinUI 3 + `Microsoft.WindowsAppSDK 2.3.1` + `.NET 10`):** Opens on demand from Start Menu / Tray / Worker IPC with `MicaBackdrop`, custom titlebar, and Windows 11 Settings-style left navigation tabs (`Home` with QR & recent transfers, `Transfers`, `Devices`, `Settings`, `Security`). When closed, `CrossBeam.UI.exe` **exits completely → `0.0 MB` UI RAM**.
- **Why chosen:** Matches the exact WinUI 3 `.NET 10` + headless `WinExe` architecture requested, delivers instant zero-lag drag-drop without waking WinUI 3, and compiles cleanly with the installed `.NET 10` + `WindowsAppSDK 2.3.1` toolchain.

### Approach B: Single All-in-One WinUI 3 Process Hidden to Tray *(Rejected)*
- **Trade-off:** Simpler single binary, but keeping WinUI 3 / WindowsAppSDK alive in tray holds `~100–130 MB` RAM continuously, violating the near-0 RAM goal.

### Approach C: Native C++ Win32 Daemon + WinUI 3 UI *(Rejected)*
- **Trade-off:** Lowest possible background RAM (`~1.5–2.5 MB`), but no C++ compiler (`cl.exe` / `g++`) is installed on the machine, and maintaining C++ IPC + WinUI 3 interop adds high complexity for little gain over a WinUI-free `.NET 10` headless worker.

---

## 5. System Architecture & Component Design

### 5.1 Repository & Solution Layout (GitHub Open-Source Ready)
```text
CrossBeam/
├── CrossBeam.sln
├── README.md
├── LICENSE                          # MIT License
├── .gitignore
├── docs/
│   └── superpowers/specs/
│       └── 2026-12-10-crossbeam-design.md
└── src/
    ├── CrossBeam.Core/               # Shared contracts, security, LAN server, mDNS, PWA assets, storage
    ├── CrossBeam.Worker/             # Headless WinExe tray + OLE edge strip + native drop capsule
    ├── CrossBeam.UI/                 # WinUI 3 (.NET 10 + WindowsAppSDK 2.3.1) Settings-style UI
    └── CrossBeam.Tests/              # xUnit / unit & integration tests (security, sanitization, HTTP, bond)
```

### 5.2 Background Engine (`CrossBeam.Worker.exe`)
1. **Single-Instance & IPC:**
   - Named Mutex `Local\CrossBeamWorkerMutex` prevents duplicate workers.
   - Named Pipe `CrossBeam_IPC_v1` (restricted to current Windows user SID via `PipeSecurity`) lets `CrossBeam.UI.exe` query live status, recent transfers, QR pairing URL, bonded devices, and apply settings (`Right`/`Left`/`Top` edge, port, download path, hotkey) immediately without restarting the worker.
2. **True `0.0%` CPU Edge Trigger (No Mouse Polling):**
   - Creates a hidden borderless `WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` trigger strip (6px thick along the **upper-edge zone** by default — ~15%–40% from top on the `Right` edge, matching the user's `Chrome V2` reference region, or centered on `Top`/`Left` when changed in Settings).
   - **[Builder Call — Multi-Monitor & Taskbar Safety]:** Enumerates virtual display monitors (`MONITORINFO.rcWork`) and attaches to the **outermost work-area edge** for the selected side (so dual-monitor drags across internal screen borders are never blocked, and docked Taskbars are excluded), updating dynamically on `WM_DISPLAYCHANGE` and `WM_DPICHANGED`.
   - Registers COM `IDropTarget` (`RegisterDragDrop`) on that strip.
   - Windows itself sleeps the process (`0.0%` CPU) until the user drags a file, folder, image, or text selection into that thin edge zone and fires `DragEnter`.
   - Supports `CF_HDROP` (one or many files/folders; folders are zipped cleanly into a temp archive before transfer), `CF_UNICODETEXT` / URL drops, and `CF_DIB` / bitmap image drops.
3. **Native Win32 Win11-Snap-Style Drop Pill (Zero WinUI Startup Delay) & Multi-Device Targeting:**
   - Inspired by Windows 11's sleek top Snap Layouts bar, `DragEnter` slides out a compact, rounded dark-glass pill (`180 × 210 px` for Right/Left upper-edge, `280 × 110 px` for Top) **strictly while dragging near the edge** — never visible at rest. Users who prefer sending without dragging can also drop or send directly inside the `CrossBeam.UI` window (`Home` / `Transfers`).
   - **Max 3 Paired Devices + Configurable Target Mode (in Settings):**
     - **Selected Default Device** (beams directly to the active default phone),
     - **Send to All Paired Devices** (broadcasts to all paired devices with per-device delivery tracking), or
     - **Ask Every Time on Drop** (renders up to 3 device target zones directly inside the Drop Capsule so dragging onto a pill beams straight to that device).
   - On `DragLeave` (without drop) or after `Drop`, the capsule hides immediately and calls `SetProcessWorkingSetSize(-1, -1)` to trim working memory.
   - Optional hotkey (`Ctrl+Alt+B`, registered via Win32 `RegisterHotKey`) beams current clipboard text/image/files directly without dragging (using Default or All target mode).
4. **User-Mode LAN HTTP + SSE Server & mDNS Responder:**
   - **[Builder Call — `TcpListener` instead of `HttpListener`]:** Uses a pure user-mode `TcpListener` HTTP/1.1 + Server-Sent Events (SSE) engine in `CrossBeam.Core` rather than `HTTP.sys`/`HttpListener`. This avoids `netsh http add urlacl` UAC elevation failures on non-localhost prefixes, binds private LAN/loopback interfaces directly, and automatically rebinds on `NetworkChange.NetworkAddressChanged` when Wi-Fi IPs change.
   - Fixed default port `58921` (configurable in Settings).
   - **[Builder Call — Canonical Origin & mDNS]:** Uses `http://<machine-slug>.local:58921` (leveraging Windows native mDNS responder plus an `SO_REUSEADDR` mDNS fallback on `224.0.0.251:5353`) as the canonical PWA/bookmark URL so Home Screen icons survive DHCP IP changes, alongside a 1-click **Raw LAN IP QR** fallback on Home for strict networks that block multicast mDNS.
   - Zero-RAM-spike **64 KB chunked streaming** for both uploads (Phone → PC) and downloads (PC → Phone), supporting any file size (photos, APKs, multi-GB videos).
   - **Persistent Pocket Queue (Survives Restarts):**
     - **[Builder Call — Hybrid Staging & Retention]:** Queue state persists in `%LocalAppData%\CrossBeam\pocket.json` across Worker/PC restarts so queued items deliver whenever the phone reconnects. Regular disk files stream directly from their original path (zero extra disk duplication for multi-GB videos; marks item clearly if moved/deleted before sync), while virtual items (clipboard images, browser image drops, and auto-zipped folders) stage cleanly in `%LocalAppData%\CrossBeam\Staging\` and auto-clean once all target devices receive them (or after a 7-day TTL).
   - **Reverse Beam (Phone → PC):**
     - Text/links: stored in transfer history + optionally auto-copied to Windows clipboard (user setting, on by default) + lightweight native Win32 corner toast.
     - Files: streamed directly to `<UserDownloads>\CrossBeam\` (configurable) with collision-safe naming (`photo (1).jpg`). If PC is offline when user tries from phone, phone PWA shows offline status and lets them retry as soon as PC wakes.

### 5.3 Security & Lifetime Bond Model (`CrossBeam.Core`)
- **One-Time Pairing & Mutual Approval:**
  - `Home` page displays a short-lived pairing QR containing `http://<machine-slug>.local:58921/?pair=<one-time-code>&v=1` (plus optional Raw LAN IP fallback link; expires after 5 minutes or 1 use). Enforces a **maximum of 3 lifetime-bonded devices** (user must revoke an old device if all 3 slots are full).
  - When a phone scans the QR and enters/confirms a device name, `CrossBeam.UI` (or a worker approval prompt if UI is closed) shows a **"Allow '<Device Name>' to bond with this PC?"** confirmation before issuing the lifetime bond.
  - Once approved, PC issues a cryptographically random 256-bit `BondSecret` + `DeviceId`. The phone stores this in `localStorage` and updates its URL hash/PWA start URL (`/#bond=<BondSecret>`) for **Add to Home Screen** — never needing another QR scan.
- **Storage & Auth:**
  - PC stores bonded devices & secrets encrypted using Windows DPAPI (`ProtectedData.Protect` with `DataProtectionScope.CurrentUser`) in `%LocalAppData%\CrossBeam\bonds.dat`.
  - Every API/SSE/download/upload request requires `Authorization: Bearer <BondSecret>` (or short-lived download token), validated via constant-time comparison (`CryptographicOperations.FixedTimeEquals`).
- **Input & File Safety:**
  - Strict filename sanitizer (`Path.GetFileName`, strips reserved Windows names/control chars, enforces resolved `FullName` starts with target directory prefix) to eliminate path-traversal vulnerabilities.
  - Binds strictly to private LAN / loopback interfaces; rejects malformed or unauthorized requests with `401`/`403`.

### 5.4 Desktop UI (`CrossBeam.UI.exe` — WinUI 3 + Mica)
Matches the clean Windows 11 Settings aesthetic (`MicaBackdrop`, custom extended titlebar with search/filter box and device header, left `NavigationView` sidebar):
1. **Home:**
   - Top PC identity banner (`MachineName`, LAN IP / `.local` address, Firewall status pill, Worker status toggle: Running vs Stopped `0.0 MB`).
   - **Connect / QR Pair Card** directly on Home: displays crisp `.local` QR code + 1-click **Raw IP Fallback QR** toggle, 1-click "Copy Link", active Bonded Device(s) pill, and live connection state.
   - **Recent Transfers Card:** Last 5–8 items (filename/text preview, direction arrow PC→Phone / Phone→PC, size, time, delivery status, 1-click Open / Copy / Re-beam).
2. **Transfers:**
   - Full searchable transfer history (All / Sent / Received / Text / Files), built-in drop zone for users who want to drop inside the window too, Open Folder, Copy Text, Delete/Clear History.
3. **Devices:**
   - List of up to **3 lifetime-bonded devices** with custom name, last seen timestamp, Set as Default button, Ping Phone button (chimes in phone PWA), and Revoke Bond button.
4. **Settings:**
   - **Screen Edge Trigger:** Radio/segmented selector for **Right Edge (Default)**, **Left Edge**, or **Top Edge** + trigger zone length/sensitivity slider + enable/disable drag trigger.
   - **Multi-Device Delivery Mode:** **Selected Default Device**, **Send to All Paired Devices**, or **Ask Every Time on Drop Capsule**.
   - **Background & Startup:** Start ultra-light Worker on Windows login (Windows Task Scheduler per-user task), Idle RAM trim toggle, Global Beam Hotkey (`Ctrl+Alt+B`).
   - **Receiving & Storage:** Save folder picker (default `Downloads\CrossBeam`), auto-copy received text to clipboard toggle, sound/toast toggle, LAN Port & 1-Click Firewall Rule setup.
5. **Security & About:**
   - Plain-language breakdown of DPAPI encryption, token auth, LAN-only isolation, MIT open-source attribution, and "Revoke All Bonds & Wipe History" reset button.

### 5.5 Phone Browser UI (Mobile-Friendly PWA Served by Worker)
Embedded clean HTML5/CSS3/Vanilla JS (zero external CDN dependencies — works completely offline on local Wi-Fi!):
- **Mobile-first Win11-inspired dark glass design** with safe-area padding (`env(safe-area-inset-*)`), big thumb-friendly tap targets, and `manifest.json` for 1-tap *Add to Home Screen*.
- **Header:** Bonded PC name, live green/amber connection badge, and quick reconnect button.
- **Send to PC Card:**
  - **Send Any File (`*/*`)** multi-file picker + live upload progress bar (`MB/s` + `%`).
  - **Camera / Photo** quick button (`capture` / gallery).
  - **Send Text / Link** box with 1-tap Paste & Beam button.
- **Pocket Feed (From PC):**
  - Real-time SSE/polling updates when PC beams files/images/links/text.
  - Inline image previews, file type icons & sizes, **1-Tap Download**, **1-Tap Copy Text**, **Open URL**, or **Call Number** actions.

---

## 6. Verification Plan (Left to Builder to Detail)

- Automated unit & integration tests in `CrossBeam.Tests`:
  - Filename/path traversal sanitization (including `../`, UNC paths, reserved names `CON`/`NUL`, >260 chars).
  - Constant-time bond authentication, pairing expiration, single-use code enforcement, and DPAPI round-trip storage.
  - Chunked streaming HTTP upload/download integrity (SHA-256 match across binary/empty/large payloads).
  - Folder auto-zip helper and transfer history persistence.
- Live runtime verification:
  - Build full solution with `dotnet build` (`CrossBeam.Core`, `CrossBeam.Worker`, `CrossBeam.UI`, `CrossBeam.Tests`) with 0 errors.
  - Run `dotnet test` and confirm all tests pass.
  - Launch `CrossBeam.UI.exe` + `CrossBeam.Worker.exe`, verify WinUI 3 Home/QR/Settings pages, verify UI exits to `0.0 MB` on close, and verify Worker idle CPU (`0.0%`) & trimmed working set via process inspection.
