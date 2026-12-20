using System.Runtime.InteropServices;
using CrossBeam.Worker.Native;

namespace CrossBeam.Worker.Tray;

/// <summary>Headless Win32 system tray icon, global hotkey (Ctrl+Alt+B), and display-change message host.</summary>
internal sealed class TrayAndToastHost : IDisposable
{
    private const string HostClassName = "CrossBeamTrayHostWindow";
    private const uint WM_TRAYICON = Win32Interop.WM_APP + 1;
    private const uint WM_MARSHAL_INVOKE = Win32Interop.WM_APP + 2;
    private const int HotkeyBeamId = 1;

    private const nuint MenuStatusHeader = 1000;
    private const nuint MenuOpenUi = 1001;
    private const nuint MenuBeamClipboard = 1002;
    private const nuint MenuOpenDownloads = 1005;
    private const nuint MenuToggleEdge = 1003;
    private const nuint MenuExit = 1004;

    private readonly Win32Interop.WndProcDelegate _wndProc;
    private readonly nint _hwnd;
    private readonly nint _hIcon;
    private readonly nint _hBalloonIcon;
    private readonly Queue<Action> _uiQueue = new();
    private readonly object _queueLock = new();

    private bool _edgePaused;
    public Func<string>? StatusTextProvider { get; set; }

    public event Action? OpenUiRequested;
    public event Action? BeamClipboardRequested;
    public event Action? OpenDownloadsRequested;
    public event Action<bool>? EdgePauseToggled;
    public event Action? DisplayGeometryChanged;
    public event Action? ExitRequested;

    public TrayAndToastHost()
    {
        _wndProc = WndProc;
        var wc = new Win32Interop.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.WNDCLASSEXW>(),
            lpfnWndProc = _wndProc,
            hInstance = Win32Interop.GetModuleHandleW(null),
            lpszClassName = HostClassName
        };
        Win32Interop.RegisterClassExW(ref wc);

        _hwnd = Win32Interop.CreateWindowExW(
            0, HostClassName, "CrossBeamTrayHost", 0,
            0, 0, 0, 0, nint.Zero, nint.Zero, Win32Interop.GetModuleHandleW(null), nint.Zero);

        _hIcon = CreateBeamTrayIcon();
        _hBalloonIcon = LoadAppNotificationIcon();
        var nid = new Win32Interop.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = Win32Interop.NIF_MESSAGE | Win32Interop.NIF_ICON | Win32Interop.NIF_TIP,
            uCallbackMessage = WM_TRAYICON,
            hIcon = _hIcon,
            szTip = "CrossBeam"
        };
        Win32Interop.Shell_NotifyIconW(Win32Interop.NIM_ADD, ref nid);
    }

    /// <summary>Displays an official Windows 10/11 notification via the Shell notification icon host.</summary>
    public void ShowWindowsNotification(string title, string message)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(message))
            return;

        string safeTitle = title.Length > 60 ? title[..60] : title;
        string safeBody = message.Length > 240 ? message[..240] : message;
        nint balloonIcon = _hBalloonIcon != nint.Zero ? _hBalloonIcon : _hIcon;

        var nid = new Win32Interop.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = Win32Interop.NIF_INFO,
            szTip = "CrossBeam",
            szInfoTitle = safeTitle,
            szInfo = safeBody,
            dwInfoFlags = Win32Interop.NIIF_USER | Win32Interop.NIIF_LARGE_ICON | Win32Interop.NIIF_RESPECT_QUIET_TIME,
            hBalloonIcon = balloonIcon
        };
        Win32Interop.Shell_NotifyIconW(Win32Interop.NIM_MODIFY, ref nid);
    }

    public void SetHotkeyEnabled(bool enabled)
    {
        Win32Interop.UnregisterHotKey(_hwnd, HotkeyBeamId);
        if (enabled)
            Win32Interop.RegisterHotKey(_hwnd, HotkeyBeamId, Win32Interop.MOD_CONTROL | Win32Interop.MOD_ALT | Win32Interop.MOD_NOREPEAT, 0x42); // B
    }

    public void PostToSta(Action action)
    {
        lock (_queueLock)
            _uiQueue.Enqueue(action);
        Win32Interop.PostMessageW(_hwnd, WM_MARSHAL_INVOKE, nint.Zero, nint.Zero);
    }

    public void RunMessageLoop()
    {
        while (Win32Interop.GetMessageW(out var msg, nint.Zero, 0, 0) > 0)
        {
            Win32Interop.TranslateMessage(ref msg);
            Win32Interop.DispatchMessageW(ref msg);
        }
    }

    private nint WndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM_TRAYICON:
                uint mouseMsg = (uint)(lParam.ToInt64() & 0xFFFF);
                if (mouseMsg == Win32Interop.WM_LBUTTONDBLCLK)
                    OpenUiRequested?.Invoke();
                else if (mouseMsg == Win32Interop.WM_RBUTTONUP)
                    ShowContextMenu();
                return nint.Zero;

            case Win32Interop.WM_COMMAND:
                nuint cmd = (nuint)(wParam.ToInt64() & 0xFFFF);
                if (cmd == MenuOpenUi) OpenUiRequested?.Invoke();
                else if (cmd == MenuBeamClipboard) BeamClipboardRequested?.Invoke();
                else if (cmd == MenuOpenDownloads) OpenDownloadsRequested?.Invoke();
                else if (cmd == MenuToggleEdge)
                {
                    _edgePaused = !_edgePaused;
                    EdgePauseToggled?.Invoke(_edgePaused);
                }
                else if (cmd == MenuExit) ExitRequested?.Invoke();
                return nint.Zero;

            case Win32Interop.WM_HOTKEY:
                if (wParam.ToInt32() == HotkeyBeamId)
                    BeamClipboardRequested?.Invoke();
                return nint.Zero;

            case Win32Interop.WM_DISPLAYCHANGE:
            case Win32Interop.WM_DPICHANGED:
            case Win32Interop.WM_SETTINGCHANGE:
                DisplayGeometryChanged?.Invoke();
                return nint.Zero;

            case WM_MARSHAL_INVOKE:
                DrainStaQueue();
                return nint.Zero;
        }
        return Win32Interop.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void DrainStaQueue()
    {
        while (true)
        {
            Action? next = null;
            lock (_queueLock)
            {
                if (_uiQueue.Count > 0)
                    next = _uiQueue.Dequeue();
            }
            if (next is null) break;
            try { next(); } catch { }
        }
    }

    private void ShowContextMenu()
    {
        nint menu = Win32Interop.CreatePopupMenu();
        string header = StatusTextProvider?.Invoke() ?? "CrossBeam · Ready on Wi-Fi";
        Win32Interop.AppendMenuW(menu, Win32Interop.MF_STRING | Win32Interop.MF_GRAYED, MenuStatusHeader, header);
        Win32Interop.AppendMenuW(menu, Win32Interop.MF_SEPARATOR, 0, null);
        Win32Interop.AppendMenuW(menu, Win32Interop.MF_STRING, MenuOpenUi, "Open CrossBeam");
        Win32Interop.SetMenuDefaultItem(menu, (uint)MenuOpenUi, 0);
        Win32Interop.AppendMenuW(menu, Win32Interop.MF_STRING, MenuBeamClipboard, "Beam Clipboard (Ctrl+Alt+B)");
        Win32Interop.AppendMenuW(menu, Win32Interop.MF_STRING, MenuOpenDownloads, "Open Downloads Folder");
        Win32Interop.AppendMenuW(menu, Win32Interop.MF_STRING | (_edgePaused ? Win32Interop.MF_CHECKED : 0u), MenuToggleEdge, "Pause Edge Trigger");
        Win32Interop.AppendMenuW(menu, Win32Interop.MF_SEPARATOR, 0, null);
        Win32Interop.AppendMenuW(menu, Win32Interop.MF_STRING, MenuExit, "Exit CrossBeam");

        Win32Interop.GetCursorPos(out var pt);
        Win32Interop.SetForegroundWindow(_hwnd);
        Win32Interop.TrackPopupMenu(menu, Win32Interop.TPM_RIGHTALIGN | Win32Interop.TPM_BOTTOMALIGN, pt.x, pt.y, 0, _hwnd, nint.Zero);
        Win32Interop.PostMessageW(_hwnd, Win32Interop.WM_NULL, nint.Zero, nint.Zero);
        Win32Interop.DestroyMenu(menu);
    }

    private static nint LoadAppNotificationIcon()
    {
        try
        {
            string icoPath = Path.Combine(AppContext.BaseDirectory, "app.ico");
            if (File.Exists(icoPath))
            {
                nint loaded = Win32Interop.LoadImageW(
                    nint.Zero, icoPath, Win32Interop.IMAGE_ICON, 48, 48, Win32Interop.LR_LOADFROMFILE);
                if (loaded != nint.Zero)
                    return loaded;
            }
        }
        catch { }
        return nint.Zero;
    }

    private static nint CreateBeamTrayIcon()
    {
        try
        {
            foreach (var name in new[] { "tray.ico", "app.ico" })
            {
                string icoPath = Path.Combine(AppContext.BaseDirectory, name);
                if (File.Exists(icoPath))
                {
                    nint loaded = Win32Interop.LoadImageW(
                        nint.Zero, icoPath, Win32Interop.IMAGE_ICON, 32, 32, Win32Interop.LR_LOADFROMFILE);
                    if (loaded != nint.Zero)
                        return loaded;
                }
            }
        }
        catch { }

        const int sz = 32;
        nint screenDc = Win32Interop.GetDC(nint.Zero);
        nint memDc = Win32Interop.CreateCompatibleDC(screenDc);
        var bmi = new Win32Interop.BITMAPINFO
        {
            bmiHeader = new Win32Interop.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Win32Interop.BITMAPINFOHEADER>(),
                biWidth = sz,
                biHeight = -sz,
                biPlanes = 1,
                biBitCount = 32
            }
        };

        nint colorBmp = Win32Interop.CreateDIBSection(memDc, ref bmi, 0, out _, nint.Zero, 0);
        nint maskBmp = Win32Interop.CreateDIBSection(memDc, ref bmi, 0, out _, nint.Zero, 0);
        nint old = Win32Interop.SelectObject(memDc, colorBmp);

        Win32Interop.GdipCreateFromHDC(memDc, out nint g);
        Win32Interop.GdipSetSmoothingMode(g, 4);
        Win32Interop.GdipGraphicsClear(g, 0x00000000);

        nint bg = Win32Interop.CreateRoundedPath(2, 2, 28, 28, 8);
        Win32Interop.GdipCreateSolidFill(0xFF0EA5E9, out nint fill);
        Win32Interop.GdipFillPath(g, fill, bg);
        Win32Interop.GdipDeleteBrush(fill);
        Win32Interop.GdipDeletePath(bg);

        Win32Interop.GdipCreateSolidFill(0xFFFFFFFF, out nint dot);
        Win32Interop.GdipFillEllipse(g, dot, 10, 10, 12, 12);
        Win32Interop.GdipDeleteBrush(dot);
        Win32Interop.GdipDeleteGraphics(g);

        Win32Interop.SelectObject(memDc, old);
        var ii = new Win32Interop.ICONINFO { fIcon = true, hbmColor = colorBmp, hbmMask = maskBmp };
        nint hIcon = Win32Interop.CreateIconIndirect(ref ii);

        Win32Interop.DeleteObject(colorBmp);
        Win32Interop.DeleteObject(maskBmp);
        Win32Interop.DeleteDC(memDc);
        Win32Interop.ReleaseDC(nint.Zero, screenDc);
        return hIcon;
    }

    public void Dispose()
    {
        Win32Interop.UnregisterHotKey(_hwnd, HotkeyBeamId);
        var nid = new Win32Interop.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = 1
        };
        Win32Interop.Shell_NotifyIconW(Win32Interop.NIM_DELETE, ref nid);
        if (_hBalloonIcon != nint.Zero) Win32Interop.DestroyIcon(_hBalloonIcon);
        if (_hIcon != nint.Zero) Win32Interop.DestroyIcon(_hIcon);
        if (_hwnd != nint.Zero) Win32Interop.DestroyWindow(_hwnd);
    }
}
