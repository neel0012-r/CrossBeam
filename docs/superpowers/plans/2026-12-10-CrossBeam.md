# CrossBeam Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build **CrossBeam**, an open-source, ultra-light Windows 10/11 PC ↔ Phone file & text portal with a WinUI 3 (`MicaBackdrop`) Settings-style UI (`0.0 MB` UI RAM when closed) and a headless `0.0%` idle-CPU Win32/C# Worker that slides out a compact Win11-Snap-style drop pill only while dragging items to the configured screen edge.

**Architecture:** Split-process `.NET 10` solution. `CrossBeam.Core` holds shared models, DPAPI-encrypted 3-device lifetime bond auth, persistent `pocket.json` queue & hybrid folder/virtual staging, pure-C# QR generation, mDNS `.local` responder, pure user-mode `TcpListener` HTTP/1.1 + SSE server, and embedded zero-CDN mobile PWA assets. `CrossBeam.Worker` (`WinExe`, zero WinUI/XAML) runs silently in the tray with a COM `IDropTarget` edge strip, native Win32 layered drop pill, `Ctrl+Alt+B` hotkey, and idle working-set trimming; `CrossBeam.UI` (`WinUI 3` + `WindowsAppSDK 2.3.1`) connects via User-SID-restricted Named Pipe IPC and exits completely on close.

**Architecture Diagram:**

```mermaid
graph TD
    subgraph "CrossBeam.UI (WinUI 3 .NET 10 - Exits to 0 MB)"
        UI[MainWindow + NavigationView]
        Pages[Home / Transfers / Devices / Settings / Security]
    end
    subgraph "CrossBeam.Worker (Headless WinExe - 0% Idle CPU)"
        Tray[NotifyIcon + Hotkey + RAM Trim]
        Edge[COM IDropTarget 6px Edge Strip]
        Pill[Native Win32 Layered Drop Pill]
    end
    subgraph "CrossBeam.Core (Shared Engine)"
        IPC[Named Pipe IPC]
        Core[BondManager DPAPI + PocketStore + Sanitizer]
        Net[TcpListener HTTP/SSE + mDNS + Embedded PWA]
    end
    UI <-->|CrossBeam_IPC_v1| IPC
    IPC <--> Tray
    Edge -->|DragEnter| Pill
    Pill -->|Drop| Core
    Core <--> Net
    Net <-->|Wi-Fi LAN| Phone[Phone Browser PWA]
```

**Tech Stack:** `.NET 10 SDK` (`10.0.404` at `$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe`), C# 13, `Microsoft.WindowsAppSDK 2.3.1` (`WinUI 3`, `WindowsPackageType=None`), Win32 P/Invoke (`COM IDropTarget`, `UpdateLayeredWindow`, `Shell_NotifyIcon`, `RegisterHotKey`, `SetProcessWorkingSetSize`, `crypt32.dll` DPAPI), `xUnit 2.9.3`.

**Spec:** [2026-12-10-crossbeam-design.md](file:///C:/Users/Admin/.gemini/antigravity/scratch/CrossBeam/docs/superpowers/specs/2026-12-10-crossbeam-design.md)

## Global Constraints

- Platform: Windows 10 (1809+) / Windows 11 x64 (`net10.0-windows10.0.19041.0`).
- Toolchain: `C:\Users\Admin\AppData\Local\Microsoft\dotnet\dotnet.exe` (`10.0.404`) + `Microsoft.WindowsAppSDK 2.3.1` (`2.3.0` WinUI package cached locally); offline-safe builds using cached NuGet packages (`xunit 2.9.3`, `Microsoft.NET.Test.Sdk 17.12.0`).
- Background Worker (`CrossBeam.Worker`) must have `<OutputType>WinExe</OutputType>` and must NEVER reference `Microsoft.WindowsAppSDK`, WinUI, XAML, or WPF.
- Desktop UI (`CrossBeam.UI`) must use `MicaBackdrop`, `ExtendsContentIntoTitleBar = true`, left-rail `NavigationView` matching Windows 11 Settings, and exit completely (`0.0 MB` RAM) when its window is closed.
- Edge trigger (`Right` default upper-edge ~15–40% matching `Chrome V2` region, `Left`, or `Top` configurable in Settings) must only pop out while dragging near the edge (`0.0%` idle CPU, zero polling loops).
- Maximum 3 lifetime-bonded devices; delivery modes: `DefaultDevice`, `AllDevices`, `AskEveryTime`.
- 100% secure & GitHub MIT open-source ready: DPAPI secret encryption, constant-time bearer verification, strict filename/path sanitization, LAN-only user-mode `TcpListener`, zero external CDNs in mobile PWA.

## Review Focus

- **Path traversal & reserved filename uploads:** Crafted `POST /api/upload` filenames like `..\..\Windows\win.ini`, `CON.txt`, NUL bytes, or >240-char names must sanitize safely into `DownloadDirectory` and never escape it (`Task 2` & `Task 5`).
- **Unauthorized LAN / expired or reused pairing tokens:** Any LAN request without a valid active `BondSecret`, or replaying an expired/already-used pairing code, must return `401`/`403` (`Task 3` & `Task 5`).
- **Dual-monitor & Taskbar edge geometry:** On dual horizontal monitors, `Right` edge must attach to the rightmost monitor's outer work-area (`rcWork`) excluding the Taskbar so cross-monitor drags are never intercepted (`Task 7`).
- **Streaming multi-MB/GB binary payload integrity:** Chunked HTTP upload/download must match SHA-256 byte-for-byte without loading whole files into memory (`Task 5`).
- **Deleted/moved source file in persistent Pocket:** When a queued regular file is moved or deleted before phone sync across Worker restarts, `PocketStore` must load cleanly and mark the item `SourceMissing` instead of crashing (`Task 4`).

---

### Task 1: Solution Scaffolding & Open-Source Repo Files

**Files:**
- Create: `C:\Users\Admin\.gemini\antigravity\scratch\CrossBeam\.gitignore`
- Create: `C:\Users\Admin\.gemini\antigravity\scratch\CrossBeam\LICENSE`
- Create: `C:\Users\Admin\.gemini\antigravity\scratch\CrossBeam\CrossBeam.sln`
- Create: `C:\Users\Admin\.gemini\antigravity\scratch\CrossBeam\src\CrossBeam.Core\CrossBeam.Core.csproj`
- Create: `C:\Users\Admin\.gemini\antigravity\scratch\CrossBeam\src\CrossBeam.Worker\CrossBeam.Worker.csproj`
- Create: `C:\Users\Admin\.gemini\antigravity\scratch\CrossBeam\src\CrossBeam.UI\CrossBeam.UI.csproj`
- Create: `C:\Users\Admin\.gemini\antigravity\scratch\CrossBeam\tests\CrossBeam.Tests\CrossBeam.Tests.csproj`

**Interfaces:**
- Produces: Buildable `.NET 10` solution referencing `CrossBeam.Core` from `CrossBeam.Worker`, `CrossBeam.UI`, and `CrossBeam.Tests`.

- [ ] **Step 1: Write `.gitignore` and MIT `LICENSE`**

Standard `.NET`/Visual Studio `.gitignore` (`bin/`, `obj/`, `.vs/`, `*.user`, `TestResults/`) and MIT `LICENSE` at repo root.

- [ ] **Step 2: Create the 4 `.csproj` files and `CrossBeam.sln`**

Configure:
- `CrossBeam.Core.csproj`: `<TargetFramework>net10.0-windows10.0.19041.0</TargetFramework>`, `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>`, `<EmbeddedResource Include="WebAssets\**" />` — uses zero external NuGet dependencies (`crypt32.dll` `CryptProtectData`/`CryptUnprotectData` P/Invoke wrapped behind `ISecretProtector` for offline-safe DPAPI).
- `CrossBeam.Worker.csproj`: `<OutputType>WinExe</OutputType>`, `<TargetFramework>net10.0-windows10.0.19041.0</TargetFramework>`, `<SupportedOSPlatformVersion>10.0.17763.0</SupportedOSPlatformVersion>`, `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>`, project reference ONLY to `CrossBeam.Core`.
- `CrossBeam.UI.csproj`: `<OutputType>WinExe</OutputType>`, `<TargetFramework>net10.0-windows10.0.19041.0</TargetFramework>`, `<TargetPlatformMinVersion>10.0.17763.0</TargetPlatformMinVersion>`, `<UseWinUI>true</UseWinUI>`, `<WindowsPackageType>None</WindowsPackageType>`, `<EnableMsixTooling>true</EnableMsixTooling>`, `<Platforms>x64</Platforms>`, `<RuntimeIdentifiers>win-x64</RuntimeIdentifiers>`, `<PackageReference Include="Microsoft.WindowsAppSDK" Version="2.3.1" />`, project reference to `CrossBeam.Core`.
- `CrossBeam.Tests.csproj`: `<TargetFramework>net10.0-windows10.0.19041.0</TargetFramework>`, `Microsoft.NET.Test.Sdk 17.12.0`, `xunit 2.9.3`, `xunit.runner.visualstudio 2.8.2`, project reference to `CrossBeam.Core`.

- [ ] **Step 3: Verify empty solution builds & discovers tests**

Run:
```powershell
& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" build "C:\Users\Admin\.gemini\antigravity\scratch\CrossBeam\CrossBeam.sln" -p:Platform=x64
```
Expected: `Build succeeded.` with `0 Error(s)`.

---

### Task 2: Core Models, Settings Store & Filename Security

**Files:**
- Create: `src\CrossBeam.Core\Models\CrossBeamSettings.cs`
- Create: `src\CrossBeam.Core\Models\DeviceModels.cs`
- Create: `src\CrossBeam.Core\Models\TransferModels.cs`
- Create: `src\CrossBeam.Core\Security\FilenameSanitizer.cs`
- Create: `src\CrossBeam.Core\Storage\SettingsStore.cs`
- Test: `tests\CrossBeam.Tests\FilenameSanitizerTests.cs`
- Test: `tests\CrossBeam.Tests\SettingsStoreTests.cs`

**Interfaces:**
- Produces:
  - `EdgeSide` (`Right`, `Left`, `Top`), `DeliveryMode` (`DefaultDevice`, `AllDevices`, `AskEveryTime`)
  - `CrossBeamSettings` (defaults: `Edge = EdgeSide.Right`, `EdgeOffsetPercent = 28`, `ZoneLengthPercent = 25`, `Port = 58921`, `DeliveryMode = DeliveryMode.DefaultDevice`, `AutoCopyReceivedText = true`, `TrimIdleMemory = true`, `EnableDragTrigger = true`, `EnableHotkey = true`)
  - `BondedDevice` (`Id`, `Name`, `TokenHash`, `CreatedUtc`, `LastSeenUtc`, `IsDefault`)
  - `PocketItem` (`Id`, `Kind`, `DisplayName`, `TextContent`, `SourcePath`, `StagedPath`, `SizeBytes`, `MimeType`, `Direction`, `CreatedUtc`, `TargetDeviceIds`, `DeliveredDeviceIds`, `Status`)
  - `FilenameSanitizer.SanitizeFileName(string rawName) -> string`
  - `FilenameSanitizer.ResolveUniqueSafePath(string targetDirectory, string rawName) -> string`
  - `SettingsStore.LoadAsync() -> Task<CrossBeamSettings>` and `SettingsStore.SaveAsync(CrossBeamSettings settings) -> Task`

- [ ] **Step 1: Write failing tests in `FilenameSanitizerTests.cs` and `SettingsStoreTests.cs`**

Test cases:
- `SanitizeFileName_StripsTraversalAndControlChars`: `"../../Windows/win.ini"` → `"win.ini"`, `"bad\0name?.txt"` → `"bad_name_.txt"`.
- `SanitizeFileName_PrefixesReservedWindowsNames`: `"CON.txt"` → `"_CON.txt"`, `"NUL"` → `"_NUL"`.
- `SanitizeFileName_TruncatesOverlongNamesPreservingExtension`: 280-char filename → `<= 180` chars ending with `.mp4`.
- `ResolveUniqueSafePath_ThrowsOrNeutralizesIfOutsideRootAndAutoNumbersCollisions`: duplicate `"photo.jpg"` returns `"photo (1).jpg"` inside `targetDirectory`.
- `SettingsStore_RoundTripPersistsAndClampsInvalidValues`: port outside `1024..65535` clamps cleanly, round-trip matches saved `EdgeSide` & `DeliveryMode`.

- [ ] **Step 2: Run tests to verify failure**

Run: `& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" test "C:\Users\Admin\.gemini\antigravity\scratch\CrossBeam\tests\CrossBeam.Tests\CrossBeam.Tests.csproj" --filter "FullyQualifiedName~FilenameSanitizerTests|FullyQualifiedName~SettingsStoreTests"`
Expected: FAIL (types not defined).

- [ ] **Step 3: Implement models, `FilenameSanitizer`, and `SettingsStore`**

Use `Path.GetFileName`, invalid char replacement, reserved device-name check, length clamping, `Path.GetFullPath` containment assert, and atomic temp-file + `File.Move(..., overwrite: true)` in `SettingsStore`.

- [ ] **Step 4: Run tests to verify pass**

Run same `dotnet test` filter.
Expected: PASS (`5/5` or more tests passed).

---

### Task 3: DPAPI Bond Store, Constant-Time Auth & Max-3 Pairing Manager

**Files:**
- Create: `src\CrossBeam.Core\Security\ISecretProtector.cs`
- Create: `src\CrossBeam.Core\Security\DpapiSecretProtector.cs`
- Create: `src\CrossBeam.Core\Security\BondManager.cs`
- Test: `tests\CrossBeam.Tests\BondManagerTests.cs`

**Interfaces:**
- Consumes: `BondedDevice` (`Task 2`)
- Produces:
  - `ISecretProtector.Protect(byte[] plain) -> byte[]`, `Unprotect(byte[] cipher) -> byte[]`
  - `BondManager.MaxBondedDevices = 3`
  - `BondManager.CreatePairingSession(TimeSpan? ttl = null) -> PairingSession` (`Code`, `ExpiresUtc`)
  - `BondManager.SubmitPairingRequest(string code, string deviceName) -> PendingPairRequest?`
  - `BondManager.GetPendingRequests() -> IReadOnlyList<PendingPairRequest>`
  - `BondManager.ApprovePendingRequest(string requestId) -> BondApprovalResult` (`Device`, `RawSecret`)
  - `BondManager.RejectPendingRequest(string requestId) -> void`
  - `BondManager.ValidateBearerToken(string? rawSecret) -> BondedDevice?`
  - `BondManager.GetDevices() -> IReadOnlyList<BondedDevice>`
  - `BondManager.SetDefaultDevice(string deviceId) -> bool`
  - `BondManager.RenameDevice(string deviceId, string newName) -> bool`
  - `BondManager.RevokeDevice(string deviceId) -> bool`
  - `BondManager.RevokeAll() -> void`

- [ ] **Step 1: Write failing tests in `BondManagerTests.cs`**

Test cases:
- `CreatePairingSession_SingleUseAndExpires`: second `SubmitPairingRequest` with same code or expired code returns `null`.
- `ApprovePendingRequest_Issues256BitSecretAndAuthenticatesConstantTime`: valid bearer validates; tampered 1-byte bearer fails; DPAPI round-trip reloads devices from `bonds.dat`.
- `ApprovePendingRequest_RejectsFourthDeviceWhenThreeBonded`: 4th approval throws/fails cleanly when `MaxBondedDevices == 3` until one is revoked.
- `RevokeDevice_ImmediatelyInvalidatesBearerAndUpdatesDefault`: revoked secret stops authenticating and another device becomes default.

- [ ] **Step 2: Run tests to verify failure**

Run: `& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" test ... --filter "FullyQualifiedName~BondManagerTests"`
Expected: FAIL.

- [ ] **Step 3: Implement `DpapiSecretProtector` (`crypt32.dll` `CryptProtectData`) and `BondManager`**

Store SHA-256 hash of `BondSecret` per device in memory + DPAPI-encrypted JSON on disk; verify tokens via `CryptographicOperations.FixedTimeEquals` over SHA-256 digests so timing attacks leak nothing.

- [ ] **Step 4: Run tests to verify pass**

Run same `dotnet test` filter.
Expected: PASS.

---

### Task 4: Persistent Pocket Queue, Hybrid Staging & Pure-C# QR Encoder

**Files:**
- Create: `src\CrossBeam.Core\Storage\PocketStore.cs`
- Create: `src\CrossBeam.Core\Storage\FolderArchiver.cs`
- Create: `src\CrossBeam.Core\Qr\QrMatrixEncoder.cs`
- Test: `tests\CrossBeam.Tests\PocketStoreTests.cs`
- Test: `tests\CrossBeam.Tests\QrMatrixEncoderTests.cs`

**Interfaces:**
- Consumes: `PocketItem`, `TransferDirection`, `PocketItemKind` (`Task 2`)
- Produces:
  - `PocketStore.AddOutboundFilesAsync(IEnumerable<string> paths, IReadOnlyList<string> targetDeviceIds) -> Task<IReadOnlyList<PocketItem>>`
  - `PocketStore.AddOutboundTextAsync(string text, IReadOnlyList<string> targetDeviceIds) -> Task<PocketItem>`
  - `PocketStore.AddOutboundStagedBytesAsync(string fileName, byte[] data, string mimeType, IReadOnlyList<string> targetDeviceIds) -> Task<PocketItem>`
  - `PocketStore.RecordInboundItemAsync(PocketItem item) -> Task`
  - `PocketStore.MarkDeliveredAsync(string itemId, string deviceId) -> Task`
  - `PocketStore.GetItemsForDevice(string deviceId) -> IReadOnlyList<PocketItem>`
  - `PocketStore.GetAllItems() -> IReadOnlyList<PocketItem>`
  - `PocketStore.PruneExpiredStaging(TimeSpan maxAge) -> int`
  - `PocketStore.ClearAllAsync() -> Task`
  - `QrMatrixEncoder.Encode(string payload) -> bool[,]`
  - `QrMatrixEncoder.ToSvg(string payload, int modulePixels = 6) -> string`

- [ ] **Step 1: Write failing tests in `PocketStoreTests.cs` and `QrMatrixEncoderTests.cs`**

Test cases:
- `AddOutboundFiles_PersistsAcrossReloadAndMarksMissingSourceGracefully`: save queue, delete original file, reload `PocketStore` → item loads with `Status == PocketItemStatus.SourceMissing` instead of throwing.
- `AddOutboundFiles_ArchivesDroppedDirectoryToStagingAndCleansAfterDelivery`: directory auto-zips to staging, `MarkDeliveredAsync` deletes staged `.zip` once all target devices receive it.
- `PruneExpiredStaging_RemovesFilesOlderThanTtl`: 8-day-old staged file is pruned while fresh file stays.
- `QrMatrixEncoder_ProducesValidSquareMatrixWithFinderPatterns`: encodes `"http://desktop.local:58921/?pair=ABC123"`, verifies odd module size (`>= 21`, `(size - 17) % 4 == 0`), 7×7 top-left/top-right/bottom-left finder pattern pixels, and valid `<svg` output.

- [ ] **Step 2: Run tests to verify failure**

Run `dotnet test` filtered to `PocketStoreTests|QrMatrixEncoderTests`.
Expected: FAIL.

- [ ] **Step 3: Implement `PocketStore`, `FolderArchiver`, and `QrMatrixEncoder`**

Implement Reed-Solomon GF(256) ECC Level M + Version 1–10 Byte-mode QR encoding in `QrMatrixEncoder.cs`, `ZipFile.CreateFromDirectory` in `FolderArchiver.cs`, and atomic `pocket.json` persistence in `PocketStore.cs`.

- [ ] **Step 4: Run tests to verify pass**

Run `dotnet test` filtered to `PocketStoreTests|QrMatrixEncoderTests`.
Expected: PASS.

---

### Task 5: User-Mode LAN HTTP/1.1 + SSE Server & mDNS Responder

**Files:**
- Create: `src\CrossBeam.Core\Network\LanAddressResolver.cs`
- Create: `src\CrossBeam.Core\Network\MdnsResponder.cs`
- Create: `src\CrossBeam.Core\Network\LanTransferServer.cs`
- Test: `tests\CrossBeam.Tests\LanTransferServerTests.cs`

**Interfaces:**
- Consumes: `BondManager`, `PocketStore`, `FilenameSanitizer`, `CrossBeamSettings`
- Produces:
  - `LanAddressResolver.GetPreferredLanIPv4() -> IPAddress`
  - `LanAddressResolver.GetMachineSlug() -> string`
  - `MdnsResponder.Start(string hostSlug, Func<IPAddress> ipProvider) / Stop()`
  - `LanTransferServer.StartAsync(CancellationToken ct) / StopAsync()`
  - `LanTransferServer.NotifyPocketUpdatedAsync() / PingBondedClientsAsync()`
  - Events: `PairingRequested`, `InboundTransferReceived`, `ClientPresenceChanged`

- [ ] **Step 1: Write failing integration tests in `LanTransferServerTests.cs`**

Test cases (running `LanTransferServer` on an ephemeral localhost port `0`):
- `UnauthenticatedApiRequest_Returns401`: `GET /api/pocket` without Bearer token returns `401`.
- `PairingWorkflow_PairRequestAndApprovalIssuesWorkingToken`: `POST /api/pair/request` → pending approval → `ApprovePendingRequest` → `GET /api/pair/status` returns `RawSecret` → subsequent `GET /api/pocket` returns `200`.
- `ChunkedBinaryUploadAndDownload_PreservesExactSha256AndSanitizesFilename`: stream 5 MB binary payload via `POST /api/upload` with `filename="../evil/../../big.bin"`, verify saved inside temp download dir as `big.bin` with matching SHA-256; stream outbound file via `GET /api/pocket/{id}/download` and verify matching SHA-256.
- `InboundTextEndpoint_RejectsEmptyAndRecordsValidText`: `POST /api/text` records inbound text and raises `InboundTransferReceived`.

- [ ] **Step 2: Run tests to verify failure**

Run `dotnet test` filtered to `LanTransferServerTests`.
Expected: FAIL.

- [ ] **Step 3: Implement `LanAddressResolver`, `MdnsResponder`, and `LanTransferServer`**

Build pure `TcpListener` HTTP/1.1 parser supporting:
- Content-Length & streaming `multipart/form-data` boundary parsing in 64 KB chunks straight to disk (zero full-file memory allocation).
- `Range` / full 64 KB chunked file streaming for downloads.
- `GET /api/events` SSE stream (`text/event-stream`) pushing instant `pocket_updated`, `ping`, and `device_revoked` frames.
- `MdnsResponder` listening with `ReuseAddress` on `224.0.0.251:5353` answering A-record queries for `<machine-slug>.local`.

- [ ] **Step 4: Run tests to verify pass**

Run `dotnet test` filtered to `LanTransferServerTests`.
Expected: PASS.

---

### Task 6: Mobile-Friendly PWA UI (`CrossBeam.Core/WebAssets/`)

**Files:**
- Create: `src\CrossBeam.Core\WebAssets\index.html`
- Create: `src\CrossBeam.Core\WebAssets\app.css`
- Create: `src\CrossBeam.Core\WebAssets\app.js`
- Create: `src\CrossBeam.Core\WebAssets\manifest.json`
- Test: `tests\CrossBeam.Tests\WebAssetsTests.cs`

**Interfaces:**
- Consumes: `LanTransferServer` endpoints (`/api/pair/request`, `/api/pair/status`, `/api/events`, `/api/pocket`, `/api/pocket/{id}/download`, `/api/upload`, `/api/text`)
- Produces: Embedded static assets served by `LanTransferServer` at `/`, `/app.css`, `/app.js`, `/manifest.json`.

- [ ] **Step 1: Write failing test in `WebAssetsTests.cs`**

Test cases:
- `EmbeddedWebAssets_ExistAndContainNoExternalCdns`: verifies all 4 embedded resources exist, `index.html` loads without `https://` or `http://` external script/font links, and `manifest.json` is valid JSON.

- [ ] **Step 2: Run test to verify failure**

Run `dotnet test` filtered to `WebAssetsTests`.
Expected: FAIL.

- [ ] **Step 3: Create `index.html`, `app.css`, `app.js`, and `manifest.json`**

Design clean mobile-first dark glass UI:
- Pairing screen (`?pair=<code>`): device name input + "Bond with PC" button + waiting-for-PC-approval spinner + saves token to `localStorage` & rewrites URL to `/#bond=<token>` for *Add to Home Screen*.
- Main bonded screen: live PC status pill (`Connected` / `Reconnecting`), Send Any File (`*/*` multi-file), Camera/Photo quick button, Text/Link box + Paste & Beam, live upload progress bar (`%` & `MB/s`), and real-time Pocket Feed (image thumbnail preview, Copy Text, Save File, Open Link, Call tel:, Web Audio chime on PC Ping).

- [ ] **Step 4: Run test to verify pass**

Run `dotnet test` filtered to `WebAssetsTests`.
Expected: PASS.

---

### Task 7: Headless Worker, COM `IDropTarget` Edge Strip, Native Drop Pill & IPC

**Files:**
- Create: `src\CrossBeam.Core\Edge\MonitorEdgeLocator.cs`
- Create: `src\CrossBeam.Core\Ipc\WorkerIpcProtocol.cs`
- Create: `src\CrossBeam.Worker\Program.cs`
- Create: `src\CrossBeam.Worker\Native\Win32Interop.cs`
- Create: `src\CrossBeam.Worker\Edge\OleDropTargetWindow.cs`
- Create: `src\CrossBeam.Worker\Edge\NativeDropPillWindow.cs`
- Create: `src\CrossBeam.Worker\Tray\TrayAndToastHost.cs`
- Create: `src\CrossBeam.Worker\Ipc\WorkerIpcServer.cs`
- Create: `src\CrossBeam.Worker\System\WindowsSystemHelpers.cs`
- Test: `tests\CrossBeam.Tests\MonitorEdgeLocatorTests.cs`
- Test: `tests\CrossBeam.Tests\IpcProtocolTests.cs`

**Interfaces:**
- Consumes: `CrossBeam.Core` (`BondManager`, `PocketStore`, `LanTransferServer`, `MdnsResponder`, `SettingsStore`, `QrMatrixEncoder`)
- Produces:
  - `MonitorEdgeLocator.ComputeTriggerRect(IReadOnlyList<WorkAreaRect> monitors, EdgeSide side, int offsetPercent, int lengthPercent, int thicknessPx = 6) -> WorkAreaRect`
  - `MonitorEdgeLocator.ComputePillRect(WorkAreaRect triggerRect, EdgeSide side, int widthPx, int heightPx) -> WorkAreaRect`
  - `WorkerIpcProtocol`: JSON-line request/response over Named Pipe `CrossBeam_IPC_v1` (`GetState`, `UpdateSettings`, `BeamFiles`, `BeamText`, `StartPairing`, `ApprovePair`, `RejectPair`, `SetDefaultDevice`, `RenameDevice`, `RevokeDevice`, `PingDevices`, `ClearHistory`, `ShutdownWorker`).
  - `CrossBeam.Worker.exe` headless tray + edge pill + hotkey host.

- [ ] **Step 1: Write failing tests in `MonitorEdgeLocatorTests.cs` and `IpcProtocolTests.cs`**

Test cases:
- `ComputeTriggerRect_DualHorizontalMonitors_RightEdgeUsesRightmostWorkAreaAndExcludesTaskbar`: monitors `[0,0,1920,1040]` and `[1920,0,3840,1080]` → Right trigger sits at `Left = 3834`, `Right = 3840`, upper-edge ~28% Y (`Chrome V2` zone), never on internal seam `1920`.
- `ComputeTriggerRect_LeftAndTopEdgesAttachToOutermostWorkArea`: `Left` sits at `0..6`, `Top` sits centered at `Y = 0..6`.
- `IpcProtocol_RoundTripSerializesCommandsAndPayloads`: verifies request/response JSON serialization for `GetState`, `BeamFiles`, and `ApprovePair`.

- [ ] **Step 2: Run tests to verify failure**

Run `dotnet test` filtered to `MonitorEdgeLocatorTests|IpcProtocolTests`.
Expected: FAIL.

- [ ] **Step 3: Implement `MonitorEdgeLocator`, `WorkerIpcProtocol`, and `CrossBeam.Worker`**

Implement in `CrossBeam.Worker`:
- Single-instance `Local\CrossBeamWorkerMutex` + pure Win32 `GetMessage` loop (`0.0%` idle CPU).
- `OleDropTargetWindow`: 6px `WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` strip with COM `IDropTarget` supporting `CF_HDROP`, `CF_UNICODETEXT`, and `CF_DIB`, updating on `WM_DISPLAYCHANGE` / `WM_DPICHANGED`.
- `NativeDropPillWindow`: GDI+ rounded Win11-Snap-style dark frosted pill (`180×210` side / `280×110` top) visible ONLY during `DragEnter..DragLeave/Drop`, showing up to 3 device drop pills in `AskEveryTime` mode, plus sleek bottom-right corner toast for received items / pairing alerts.
- `TrayAndToastHost`: `Shell_NotifyIcon` context menu (`Open CrossBeam`, `Beam Clipboard`, `Pause/Resume Edge`, `Exit (0 MB)`), `RegisterHotKey` (`Ctrl+Alt+B`), and `SetProcessWorkingSetSize(-1, -1)` trim after activity.
- `WindowsSystemHelpers`: 1-click elevated `netsh advfirewall` helper & per-user Task Scheduler startup task (`\CrossBeam\CrossBeamWorker`).

- [ ] **Step 4: Build Worker and run tests**

Run:
```powershell
& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" test "C:\Users\Admin\.gemini\antigravity\scratch\CrossBeam\tests\CrossBeam.Tests\CrossBeam.Tests.csproj" --filter "FullyQualifiedName~MonitorEdgeLocatorTests|FullyQualifiedName~IpcProtocolTests"
& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" build "C:\Users\Admin\.gemini\antigravity\scratch\CrossBeam\src\CrossBeam.Worker\CrossBeam.Worker.csproj" -p:Platform=x64
```
Expected: All tests PASS and `CrossBeam.Worker.exe` builds with `0 Error(s)` and zero `Microsoft.WindowsAppSDK` dependencies.

---

### Task 8: WinUI 3 Desktop UI (`CrossBeam.UI` — Windows 11 Settings Aesthetic)

**Files:**
- Create: `src\CrossBeam.UI\App.xaml`
- Create: `src\CrossBeam.UI\App.xaml.cs`
- Create: `src\CrossBeam.UI\MainWindow.xaml`
- Create: `src\CrossBeam.UI\MainWindow.xaml.cs`
- Create: `src\CrossBeam.UI\Services\WorkerClient.cs`
- Create: `src\CrossBeam.UI\Pages\HomePage.xaml` & `.cs`
- Create: `src\CrossBeam.UI\Pages\TransfersPage.xaml` & `.cs`
- Create: `src\CrossBeam.UI\Pages\DevicesPage.xaml` & `.cs`
- Create: `src\CrossBeam.UI\Pages\SettingsPage.xaml` & `.cs`
- Create: `src\CrossBeam.UI\Pages\SecurityPage.xaml` & `.cs`

**Interfaces:**
- Consumes: `WorkerIpcProtocol` (`Task 7`), `QrMatrixEncoder` (`Task 4`), `CrossBeamSettings` / `BondedDevice` / `PocketItem` (`Task 2`)
- Produces: Standalone `CrossBeam.UI.exe` (`MicaBackdrop`, custom extended titlebar, left `NavigationView` matching Win11 Settings screenshot, exits completely on window close → `0.0 MB` UI RAM).

- [ ] **Step 1: Implement `App.xaml`, `MainWindow.xaml`, and `WorkerClient.cs`**

Set up `MicaBackdrop`, `ExtendsContentIntoTitleBar = true`, Win11 Settings-style header (`User/PC badge`, top search/filter `AutoSuggestBox`, left `NavigationView` with `Home`, `Transfers`, `Devices`, `Settings`, `Security & About`). Auto-launch `CrossBeam.Worker.exe` if user wants Worker running, and exit `CrossBeam.UI.exe` cleanly on `Window.Closed`.

- [ ] **Step 2: Implement the 5 WinUI 3 pages matching the Settings-style card layout**

- `HomePage`: PC card (`MachineName`, `.local` & LAN IP, Firewall pill, Worker Run/Stop switch), **QR Pair Card** right on Home (crisp `WriteableBitmap` QR from `QrMatrixEncoder`, `.local` vs Raw IP fallback toggle, Copy Link, live Pending Approval banner with Approve/Reject!), and **Recent Transfers** card with Open/Copy/Re-beam.
- `TransfersPage`: Full filterable history + built-in drag-and-drop card + "Pick Files" & "Beam Text" quick sender + Clear History.
- `DevicesPage`: Up to 3 paired devices list, Set Default, Rename, Ping Phone, Revoke.
- `SettingsPage`: Edge side (`Right`/`Left`/`Top`), edge offset & trigger length sliders, Delivery Mode (`Selected Default` / `All Devices` / `Ask Every Time`), Auto-start Worker at login, Auto-copy received text, Idle RAM trim, Download folder path, Port & 1-click Firewall Rule button.
- `SecurityPage`: DPAPI & LAN-only security summary, MIT Open Source card, Wipe All Bonds & History.

- [ ] **Step 3: Build full WinUI 3 UI (`x64`)**

Run: `& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" build "C:\Users\Admin\.gemini\antigravity\scratch\CrossBeam\CrossBeam.sln" -p:Platform=x64`
Expected: `Build succeeded.` with `0 Error(s)`.

---

### Task 9: GitHub Documentation (`README.md`) & End-to-End Runtime Verification

**Files:**
- Create: `C:\Users\Admin\.gemini\antigravity\scratch\CrossBeam\README.md`

**Interfaces:**
- Consumes: Complete `CrossBeam.sln` (`Core`, `Worker`, `UI`, `Tests`)
- Produces: Public GitHub-ready `README.md` + verified full build, passing test suite, and live UI/Worker smoke verification.

- [ ] **Step 1: Write clean open-source `README.md`**

Include feature highlights, 0%-idle-CPU split architecture explanation, quick-start pairing guide, build commands, security architecture summary, and MIT license notice.

- [ ] **Step 2: Run full test suite & verify Release/x64 build**

Run:
```powershell
& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" test "C:\Users\Admin\.gemini\antigravity\scratch\CrossBeam\CrossBeam.sln" -p:Platform=x64
```
Expected: All unit & integration tests PASS with 0 skipped/failed tests.

- [ ] **Step 3: Smoke-test live `CrossBeam.Worker.exe` & `CrossBeam.UI.exe` + verify RAM/CPU & exit behavior**

Launch `CrossBeam.Worker.exe`, verify tray/pipe responds to `GetState`, verify HTTP server returns `200 OK` on `/` and `401` on unauthenticated `/api/pocket`, verify Worker CPU settles to `0%` and working set trims, launch `CrossBeam.UI.exe` briefly to verify WinUI 3 initializes without crash, then close UI and confirm `CrossBeam.UI.exe` exits completely (`0.0 MB` UI RAM).
