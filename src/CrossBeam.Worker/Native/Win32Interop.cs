using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using CrossBeam.Core.Edge;

namespace CrossBeam.Worker.Native;

internal static class Win32Interop
{
    public const int WS_POPUP = unchecked((int)0x80000000);
    public const int WS_EX_TOPMOST = 0x00000008;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_LAYERED = 0x00080000;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_NOACTIVATE = 0x08000000;

    public const int SW_HIDE = 0;
    public const int SW_SHOWNOACTIVATE = 4;

    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_HIDEWINDOW = 0x0080;

    public const int LWA_ALPHA = 0x02;
    public const int ULW_ALPHA = 0x02;
    public const byte AC_SRC_OVER = 0x00;
    public const byte AC_SRC_ALPHA = 0x01;

    public const uint WM_NULL = 0x0000;
    public const uint WM_DESTROY = 0x0002;
    public const uint WM_PAINT = 0x000F;
    public const uint WM_ERASEBKGND = 0x0014;
    public const uint WM_SETCURSOR = 0x0020;
    public const uint WM_COMMAND = 0x0111;
    public const uint SWP_NOCOPYBITS = 0x0100;
    public const uint WM_TIMER = 0x0113;
    public const uint WM_NCHITTEST = 0x0084;
    public const uint SMTO_ABORTIFHUNG = 0x0002;
    public const int HTMENU = 5;
    public const int HTHSCROLL = 6;
    public const int HTVSCROLL = 7;
    public const int HTMINBUTTON = 8;
    public const int HTMAXBUTTON = 9;
    public const int HTLEFT = 10;
    public const int HTRIGHT = 11;
    public const int HTTOP = 12;
    public const int HTTOPLEFT = 13;
    public const int HTTOPRIGHT = 14;
    public const int HTBOTTOM = 15;
    public const int HTBOTTOMLEFT = 16;
    public const int HTBOTTOMRIGHT = 17;
    public const int HTCLOSE = 20;
    public const int HTCAPTION = 2;
    public const int HTSYSMENU = 3;
    public const int IDC_IBEAM = 32513;
    public const int IDC_SIZENWSE = 32642;
    public const int IDC_SIZENESW = 32643;
    public const int IDC_SIZEWE = 32644;
    public const int IDC_SIZENS = 32645;
    public const int IDC_SIZEALL = 32646;
    public const uint MF_GRAYED = 0x0001;
    public const uint MF_CHECKED = 0x0008;
    public const uint MF_BYCOMMAND = 0x0000;
    public const int StringTrimmingEllipsisCharacter = 3;
    public const int StringFormatFlagsNoWrap = 0x1000;
    public const uint WM_DISPLAYCHANGE = 0x007E;
    public const uint WM_DPICHANGED = 0x02E0;
    public const uint WM_SETTINGCHANGE = 0x001A;
    public const uint WM_HOTKEY = 0x0312;
    public const uint WM_RBUTTONUP = 0x0205;
    public const uint WM_LBUTTONDBLCLK = 0x0203;
    public const uint WM_MOUSEMOVE = 0x0200;
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;
    public const uint WM_APP = 0x8000;

    public const int WH_MOUSE_LL = 14;
    public const int VK_LBUTTON = 0x01;
    public const int GUI_INMOVESIZE = 0x0002;
    public const int IDC_ARROW = 32512;
    public const uint IMAGE_ICON = 1;
    public const uint LR_LOADFROMFILE = 0x0010;

    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_NOREPEAT = 0x4000;

    public const uint NIM_ADD = 0x00000000;
    public const uint NIM_MODIFY = 0x00000001;
    public const uint NIM_DELETE = 0x00000002;
    public const uint NIM_SETVERSION = 0x00000004;
    public const uint NOTIFYICON_VERSION_4 = 4;
    public const uint NIF_MESSAGE = 0x00000001;
    public const uint NIF_ICON = 0x00000002;
    public const uint NIF_TIP = 0x00000004;
    public const uint NIF_INFO = 0x00000010;
    public const uint NIIF_NONE = 0x00000000;
    public const uint NIIF_INFO = 0x00000001;
    public const uint NIIF_USER = 0x00000004;
    public const uint NIIF_NOSOUND = 0x00000010;
    public const uint NIIF_LARGE_ICON = 0x00000020;
    public const uint NIIF_RESPECT_QUIET_TIME = 0x00000080;

    public const uint ABM_GETSTATE = 0x00000004;
    public const int ABS_AUTOHIDE = 0x00000001;

    public const uint MF_STRING = 0x0000;
    public const uint MF_SEPARATOR = 0x0800;
    public const uint TPM_RIGHTALIGN = 0x0008;
    public const uint TPM_BOTTOMALIGN = 0x0020;

    public const uint CF_TEXT = 1;
    public const uint CF_DIB = 8;
    public const uint CF_UNICODETEXT = 13;
    public const uint CF_HDROP = 15;
    public const uint CF_DIBV5 = 17;
    public const uint GMEM_MOVEABLE = 0x0002;
    public const uint LLMHF_INJECTED = 0x00000001;
    public const uint INPUT_MOUSE = 0;
    public const uint MOUSEEVENTF_MOVE = 0x0001;
    public const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    public const int MDT_EFFECTIVE_DPI = 0;
    public const uint MONITORINFOF_PRIMARY = 0x00000001;
    public const int CURSOR_SHOWING = 0x00000001;
    public const int SM_CXVIRTUALSCREEN = 78;
    public const int SM_CYVIRTUALSCREEN = 79;

    public const int DROPEFFECT_NONE = 0;
    public const int DROPEFFECT_COPY = 1;

    public static readonly nint HWND_TOPMOST = new(-1);

    public delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);
    public delegate nint LowLevelMouseProc(int nCode, nint wParam, nint lParam);
    public delegate bool MonitorEnumProc(nint hMonitor, nint hdcMonitor, ref RECT lprcMonitor, nint dwData);

    [StructLayout(LayoutKind.Sequential)]
    public struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint type;
        public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GUITHREADINFO
    {
        public int cbSize;
        public int flags;
        public nint hwndActive;
        public nint hwndFocus;
        public nint hwndCapture;
        public nint hwndMenuOwner;
        public nint hwndMoveSize;
        public nint hwndCaret;
        public RECT rcCaret;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PointF { public float X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam;
        public nint lParam;
        public uint time;
        public POINT pt;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFOEXW
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public nint hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct APPBARDATA
    {
        public uint cbSize;
        public nint hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public nint lParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public nint hbmMask;
        public nint hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GdiplusStartupInput
    {
        public uint GdiplusVersion;
        public nint DebugEventCallback;
        public int SuppressBackgroundThread;
        public int SuppressExternalCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RectF
    {
        public float X, Y, Width, Height;
        public RectF(float x, float y, float w, float h) { X = x; Y = y; Width = w; Height = h; }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MARGINS
    {
        public int Left, Right, Top, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PAINTSTRUCT
    {
        public nint hdc;
        public int fErase;
        public RECT rcPaint;
        public int fRestore;
        public int fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[]? rgbReserved;
    }

    [ComImport]
    [Guid("00000122-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IDropTarget
    {
        [PreserveSig]
        int DragEnter([In, MarshalAs(UnmanagedType.Interface)] IDataObject pDataObj, [In] uint grfKeyState, [In] POINT pt, [In, Out] ref int pdwEffect);
        [PreserveSig]
        int DragOver([In] uint grfKeyState, [In] POINT pt, [In, Out] ref int pdwEffect);
        [PreserveSig]
        int DragLeave();
        [PreserveSig]
        int Drop([In, MarshalAs(UnmanagedType.Interface)] IDataObject pDataObj, [In] uint grfKeyState, [In] POINT pt, [In, Out] ref int pdwEffect);
    }

    // Kernel32
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern nint GetModuleHandleW(string? lpModuleName);

    [DllImport("kernel32.dll")]
    public static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetProcessWorkingSetSize(nint hProcess, nint dwMinimumWorkingSetSize, nint dwMaximumWorkingSetSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern nint GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern nint GlobalLock(nint hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GlobalUnlock(nint hMem);

    [DllImport("kernel32.dll")]
    public static extern nuint GlobalSize(nint hMem);

    // User32
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern ushort RegisterClassExW(ref WNDCLASSEXW lpWndClass);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern nint CreateWindowExW(
        int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
        int x, int y, int nWidth, int nHeight, nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern nint DefWindowProcW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    public static extern int GetMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    public static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    public static extern nint DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll")]
    public static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetLayeredWindowAttributes(nint hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UpdateLayeredWindow(
        nint hWnd, nint hdcDst, ref POINT pptDst, ref SIZE psize,
        nint hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);

    [DllImport("user32.dll")]
    public static extern nint SetTimer(nint hWnd, nint nIDEvent, uint uElapse, nint lpTimerFunc);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool KillTimer(nint hWnd, nint uIDEvent);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumDisplayMonitors(nint hdc, nint lprcClip, MonitorEnumProc lpfnEnum, nint dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfoW(nint hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnregisterHotKey(nint hWnd, int id);

    [DllImport("user32.dll")]
    public static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AppendMenuW(nint hMenu, uint uFlags, nuint uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyMenu(nint hMenu);

    [DllImport("user32.dll")]
    public static extern uint TrackPopupMenu(nint hMenu, uint uFlags, int x, int y, int nReserved, nint hWnd, nint prcRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool OpenClipboard(nint hWndNewOwner);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    public static extern nint SetClipboardData(uint uFormat, nint hMem);

    [DllImport("user32.dll")]
    public static extern nint GetClipboardData(uint uFormat);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll")]
    public static extern nint CreateIconIndirect(ref ICONINFO piconinfo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyIcon(nint hIcon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint LoadImageW(nint hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern nint SetWindowsHookExW(int idHook, LowLevelMouseProc lpfn, nint hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWindowsHookEx(nint hhk);

    [DllImport("user32.dll")]
    public static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern nint LoadCursorW(nint hInstance, nint lpCursorName);

    [DllImport("user32.dll")]
    public static extern nint SetCursor(nint hCursor);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfoW(nint hMonitor, ref MONITORINFOEXW lpmi);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorInfo(ref CURSORINFO pci);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetClipCursor(out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    public static extern nint MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("shcore.dll")]
    public static extern int GetDpiForMonitor(nint hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern uint RegisterClipboardFormatW(string lpszFormat);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint cInputs, [In] INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    public static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(nint hWnd, nint hDC);

    // GDI32
    [DllImport("gdi32.dll")]
    public static extern nint CreateCompatibleDC(nint hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll")]
    public static extern nint SelectObject(nint hdc, nint h);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteObject(nint ho);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BitBlt(
        nint hdc, int x, int y, int cx, int cy,
        nint hdcSrc, int x1, int y1, uint rop);

    [DllImport("gdi32.dll")]
    public static extern nint CreateDIBSection(nint hdc, ref BITMAPINFO pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GdiAlphaBlend(
        nint hdcDest, int xoriginDest, int yoriginDest, int wDest, int hDest,
        nint hdcSrc, int xoriginSrc, int yoriginSrc, int wSrc, int hSrc, BLENDFUNCTION ftn);

    [DllImport("user32.dll")]
    public static extern nint BeginPaint(nint hWnd, out PAINTSTRUCT lpPaint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EndPaint(nint hWnd, ref PAINTSTRUCT lpPaint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool InvalidateRect(nint hWnd, nint lpRect, [MarshalAs(UnmanagedType.Bool)] bool bErase);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UpdateWindow(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DrawIconEx(nint hdc, int xLeft, int yTop, nint hIcon, int cxWidth, int cyWidth, uint istepIfAniCur, nint hbrFlickerFreeDraw, uint diFlags);

    public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowDisplayAffinity(nint hWnd, uint dwAffinity);

    [DllImport("winmm.dll")]
    public static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    public static extern uint timeEndPeriod(uint uPeriod);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    public static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref MARGINS margins);

    // Shell32 & Ole32
    [DllImport("shell32.dll")]
    public static extern nuint SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern uint DragQueryFileW(nint hDrop, uint iFile, [Out] char[]? lpszFile, uint cch);

    [DllImport("ole32.dll")]
    public static extern int OleInitialize(nint pvReserved);

    [DllImport("ole32.dll")]
    public static extern void OleUninitialize();

    [DllImport("ole32.dll")]
    public static extern int RegisterDragDrop(nint hwnd, IDropTarget pDropTarget);

    [DllImport("ole32.dll")]
    public static extern int RevokeDragDrop(nint hwnd);

    [DllImport("ole32.dll")]
    public static extern void ReleaseStgMedium(ref STGMEDIUM pmedium);

    // GDI+
    [DllImport("gdiplus.dll")]
    public static extern int GdiplusStartup(out nint token, ref GdiplusStartupInput input, nint output);

    [DllImport("gdiplus.dll")]
    public static extern void GdiplusShutdown(nint token);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreateFromHDC(nint hdc, out nint graphics);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDeleteGraphics(nint graphics);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetSmoothingMode(nint graphics, int smoothingMode);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetTextRenderingHint(nint graphics, int mode);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetPixelOffsetMode(nint graphics, int pixelOffsetMode);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetInterpolationMode(nint graphics, int interpolationMode);

    [DllImport("gdiplus.dll")]
    public static extern int GdipGraphicsClear(nint graphics, uint color);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreatePath(int brushmode, out nint path);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDeletePath(nint path);

    [DllImport("gdiplus.dll")]
    public static extern int GdipAddPathArc(nint path, float x, float y, float width, float height, float startAngle, float sweepAngle);

    [DllImport("gdiplus.dll")]
    public static extern int GdipAddPathLine(nint path, float x1, float y1, float x2, float y2);

    [DllImport("gdiplus.dll")]
    public static extern int GdipClosePathFigure(nint path);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreateSolidFill(uint color, out nint brush);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDeleteBrush(nint brush);

    [DllImport("gdiplus.dll")]
    public static extern int GdipFillPath(nint graphics, nint brush, nint path);

    [DllImport("gdiplus.dll")]
    public static extern int GdipFillEllipse(nint graphics, nint brush, float x, float y, float width, float height);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreatePen1(uint color, float width, int unit, out nint pen);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDeletePen(nint pen);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDrawPath(nint graphics, nint pen, nint path);

    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)]
    public static extern int GdipCreateFontFamilyFromName(string name, nint fontCollection, out nint fontFamily);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDeleteFontFamily(nint fontFamily);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreateFont(nint fontFamily, float emSize, int style, int unit, out nint font);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDeleteFont(nint font);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreateLineBrush(ref PointF point1, ref PointF point2, uint color1, uint color2, int wrapMode, out nint lineGradient);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDrawLine(nint graphics, nint pen, float x1, float y1, float x2, float y2);

    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)]
    public static extern int GdipLoadImageFromFile(string filename, out nint image);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetStringFormatTrimming(nint format, int trimming);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreateStringFormat(int formatAttributes, int language, out nint format);

    [DllImport("user32.dll")]
    public static extern nint WindowFromPoint(POINT point);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint SendMessageTimeoutW(nint hWnd, uint Msg, nint wParam, nint lParam, uint fuFlags, uint uTimeout, out nint lpdwResult);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetMenuDefaultItem(nint hMenu, uint uItem, uint fByPos);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDeleteStringFormat(nint format);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetStringFormatAlign(nint format, int align);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetStringFormatLineAlign(nint format, int align);

    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)]
    public static extern int GdipDrawString(nint graphics, string text, int length, nint font, ref RectF layoutRect, nint stringFormat, nint brush);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreateBitmapFromHICON(nint hicon, out nint bitmap);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDrawImageRectI(nint graphics, nint image, int x, int y, int width, int height);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDisposeImage(nint image);

    public static IReadOnlyList<MonitorDescriptor> GetMonitorDetails()
    {
        var raw = new List<(string Device, WorkAreaRect Work, WorkAreaRect Bounds, bool IsPrimary)>();
        EnumDisplayMonitors(nint.Zero, nint.Zero, (nint hMon, nint _, ref RECT _, nint _) =>
        {
            var mi = new MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>() };
            if (GetMonitorInfoW(hMon, ref mi))
            {
                raw.Add((
                    string.IsNullOrWhiteSpace(mi.szDevice) ? $@"\\.\DISPLAY{raw.Count + 1}" : mi.szDevice.TrimEnd('\0'),
                    new WorkAreaRect(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom),
                    new WorkAreaRect(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom),
                    (mi.dwFlags & MONITORINFOF_PRIMARY) != 0));
            }
            return true;
        }, nint.Zero);

        if (raw.Count == 0)
        {
            return [new MonitorDescriptor(
                @"\\.\DISPLAY1",
                new WorkAreaRect(0, 0, 1920, 1040),
                new WorkAreaRect(0, 0, 1920, 1080),
                true,
                "Display 1 (Primary · 1920×1080)")];
        }

        // Sort Primary first, then Left-to-Right for predictable user numbering.
        var ordered = raw
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.Bounds.Left)
            .ThenBy(m => m.Bounds.Top)
            .ToList();

        var result = new List<MonitorDescriptor>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            var m = ordered[i];
            string prim = m.IsPrimary ? "Primary · " : "";
            string label = $"Display {i + 1} ({prim}{m.Bounds.Width}×{m.Bounds.Height})";
            result.Add(new MonitorDescriptor(m.Device, m.Work, m.Bounds, m.IsPrimary, label));
        }
        return result;
    }

    public static IReadOnlyList<WorkAreaRect> GetMonitorWorkAreas() =>
        GetMonitorDetails().Select(m => m.WorkArea).ToList();

    /// <summary>
    /// Fast zero-allocation check detecting browser Pointer Lock (e.g., deadshot.io) and game mouse capture/clipping.
    /// During genuine OS OLE drag-and-drop, the cursor is always visible and unclipped across the monitor.
    /// </summary>
    public static bool IsCursorLockedOrHiddenForGame(WorkAreaRect activeBounds)
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (GetCursorInfo(ref ci) && (ci.flags & CURSOR_SHOWING) == 0)
            return true;

        if (GetClipCursor(out var clip))
        {
            int clipW = clip.Right - clip.Left;
            int clipH = clip.Bottom - clip.Top;
            int refW = activeBounds.Width > 0 ? activeBounds.Width : GetSystemMetrics(SM_CXVIRTUALSCREEN);
            int refH = activeBounds.Height > 0 ? activeBounds.Height : GetSystemMetrics(SM_CYVIRTUALSCREEN);
            if (clipW > 0 && clipH > 0 && refW > 0 && refH > 0 &&
                (clipW < refW - 6 || clipH < refH - 6))
                return true;
        }
        return false;
    }

    private static readonly nint[] NonDragCursors =
    [
        LoadCursorW(nint.Zero, new nint(IDC_IBEAM)),
        LoadCursorW(nint.Zero, new nint(IDC_SIZEWE)),
        LoadCursorW(nint.Zero, new nint(IDC_SIZENS)),
        LoadCursorW(nint.Zero, new nint(IDC_SIZENWSE)),
        LoadCursorW(nint.Zero, new nint(IDC_SIZENESW)),
        LoadCursorW(nint.Zero, new nint(IDC_SIZEALL))
    ];

    /// <summary>Returns true when the cursor is an I-beam text selector or resize/pan arrow — never a file/link drag.</summary>
    public static bool IsNonDragSystemCursor()
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || ci.hCursor == nint.Zero)
            return false;
        for (int i = 0; i < NonDragCursors.Length; i++)
        {
            if (ci.hCursor == NonDragCursors[i])
                return true;
        }
        return false;
    }

    /// <summary>Queries WM_NCHITTEST safely (15ms timeout) to ignore titlebars, tabs, scrollbars, and resize borders.</summary>
    public static bool IsNonClientDragHit(POINT pt)
    {
        try
        {
            nint hWnd = WindowFromPoint(pt);
            if (hWnd == nint.Zero) return false;
            nint lParam = new((pt.x & 0xFFFF) | ((pt.y & 0xFFFF) << 16));
            if (SendMessageTimeoutW(hWnd, WM_NCHITTEST, nint.Zero, lParam, SMTO_ABORTIFHUNG, 15, out nint hit) == nint.Zero)
                return false;
            int code = unchecked((int)hit.ToInt64());
            return code is HTCAPTION or HTSYSMENU or HTMENU or HTHSCROLL or HTVSCROLL
                or HTMINBUTTON or HTMAXBUTTON or HTCLOSE
                or HTLEFT or HTRIGHT or HTTOP or HTTOPLEFT or HTTOPRIGHT
                or HTBOTTOM or HTBOTTOMLEFT or HTBOTTOMRIGHT;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsTaskbarAutoHideEnabled()
    {
        try
        {
            var abd = new APPBARDATA { cbSize = (uint)Marshal.SizeOf<APPBARDATA>() };
            nuint state = SHAppBarMessage(ABM_GETSTATE, ref abd);
            return ((int)state & ABS_AUTOHIDE) != 0;
        }
        catch
        {
            return false;
        }
    }

    public static void TrimWorkingSet()
    {
        try
        {
            SetProcessWorkingSetSize(GetCurrentProcess(), new nint(-1), new nint(-1));
        }
        catch { }
    }

    public static void SetClipboardUnicodeText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        if (!OpenClipboard(nint.Zero))
            return;
        try
        {
            EmptyClipboard();
            var bytes = System.Text.Encoding.Unicode.GetBytes(text + "\0");
            nint hMem = GlobalAlloc(GMEM_MOVEABLE, (nuint)bytes.Length);
            if (hMem == nint.Zero)
                return;

            nint ptr = GlobalLock(hMem);
            if (ptr != nint.Zero)
            {
                Marshal.Copy(bytes, 0, ptr, bytes.Length);
                GlobalUnlock(hMem);
                SetClipboardData(CF_UNICODETEXT, hMem);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    public static string? TryGetClipboardText()
    {
        if (!IsClipboardFormatAvailable(CF_UNICODETEXT) || !OpenClipboard(nint.Zero))
            return null;
        try
        {
            nint handle = GetClipboardData(CF_UNICODETEXT);
            if (handle == nint.Zero) return null;
            nint ptr = GlobalLock(handle);
            if (ptr == nint.Zero) return null;
            try { return Marshal.PtrToStringUni(ptr); }
            finally { GlobalUnlock(handle); }
        }
        finally
        {
            CloseClipboard();
        }
    }

    public static List<string> TryGetClipboardFiles()
    {
        var files = new List<string>();
        if (!IsClipboardFormatAvailable(CF_HDROP) || !OpenClipboard(nint.Zero))
            return files;
        try
        {
            nint hDrop = GetClipboardData(CF_HDROP);
            if (hDrop != nint.Zero)
                ReadHDropFiles(hDrop, files);
        }
        finally
        {
            CloseClipboard();
        }
        return files;
    }

    public static void ReadHDropFiles(nint hDrop, List<string> dest)
    {
        if (hDrop == nint.Zero) return;
        uint count = DragQueryFileW(hDrop, uint.MaxValue, null, 0);
        for (uint i = 0; i < count; i++)
        {
            uint len = DragQueryFileW(hDrop, i, null, 0);
            if (len == 0) continue;
            var buf = new char[len + 1];
            DragQueryFileW(hDrop, i, buf, (uint)buf.Length);
            var path = new string(buf, 0, (int)len);
            if (!string.IsNullOrWhiteSpace(path))
                dest.Add(path);
        }
    }

    public static byte[]? TryGetClipboardDibAsBmp()
    {
        if (!IsClipboardFormatAvailable(CF_DIB) || !OpenClipboard(nint.Zero))
            return null;
        try
        {
            nint handle = GetClipboardData(CF_DIB);
            if (handle == nint.Zero) return null;
            nint ptr = GlobalLock(handle);
            if (ptr == nint.Zero) return null;
            try
            {
                int sz = checked((int)GlobalSize(handle));
                if (sz <= 40) return null;
                var rawDib = new byte[sz];
                Marshal.Copy(ptr, rawDib, 0, sz);
                return WrapDibAsBmp(rawDib);
            }
            finally { GlobalUnlock(handle); }
        }
        finally
        {
            CloseClipboard();
        }
    }

    public static byte[] WrapDibAsBmp(byte[] dib)
    {
        uint headerSize = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(0, 4));
        ushort bpp = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(14, 2));
        uint colors = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(32, 4));
        if (colors == 0 && bpp <= 8) colors = 1u << bpp;
        uint paletteBytes = colors * 4u;
        uint pixelOffset = 14u + headerSize + paletteBytes;
        uint totalSize = 14u + (uint)dib.Length;

        var bmp = new byte[totalSize];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(2, 4), totalSize);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(10, 4), pixelOffset);
        Buffer.BlockCopy(dib, 0, bmp, 14, dib.Length);
        return bmp;
    }

    public static double GetMonitorDpiScale(WorkAreaRect monitor)
    {
        try
        {
            var pt = new POINT
            {
                x = monitor.Left + Math.Max(1, monitor.Width) / 2,
                y = monitor.Top + Math.Max(1, monitor.Height) / 2
            };
            nint hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            if (hMon != nint.Zero && GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX >= 96)
                return Math.Clamp(dpiX / 96.0, 1.0, 3.0);
        }
        catch { }
        return 1.0;
    }

    public static void SendZeroMouseMove()
    {
        try
        {
            var inputs = new[]
            {
                new INPUT
                {
                    type = INPUT_MOUSE,
                    mi = new MOUSEINPUT { dx = 0, dy = 0, dwFlags = MOUSEEVENTF_MOVE }
                }
            };
            SendInput(1, inputs, Marshal.SizeOf<INPUT>());
        }
        catch { }
    }

    public static byte[]? ReadHGlobalBytes(nint hGlobal, int maxBytes = 64 * 1024 * 1024)
    {
        if (hGlobal == nint.Zero) return null;
        nint ptr = GlobalLock(hGlobal);
        if (ptr == nint.Zero) return null;
        try
        {
            ulong rawSize = GlobalSize(hGlobal);
            if (rawSize == 0 || rawSize > (ulong)maxBytes) return null;
            int sz = (int)rawSize;
            var data = new byte[sz];
            Marshal.Copy(ptr, data, 0, sz);
            return data;
        }
        finally
        {
            GlobalUnlock(hGlobal);
        }
    }

    public static byte[]? ReadIStreamBytes(IStream? stream, int maxBytes = 64 * 1024 * 1024)
    {
        if (stream is null) return null;
        try
        {
            stream.Seek(0, 0 /* STREAM_SEEK_SET */, nint.Zero);
        }
        catch { }

        using var ms = new MemoryStream();
        var buf = new byte[64 * 1024];
        nint bytesReadPtr = Marshal.AllocCoTaskMem(sizeof(int));
        try
        {
            while (ms.Length < maxBytes)
            {
                int toRead = (int)Math.Min(buf.Length, maxBytes - ms.Length);
                stream.Read(buf, toRead, bytesReadPtr);
                int read = Marshal.ReadInt32(bytesReadPtr);
                if (read <= 0) break;
                ms.Write(buf, 0, read);
            }
            return ms.Length > 0 ? ms.ToArray() : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(bytesReadPtr);
        }
    }

    public static nint CreateRoundedPath(float x, float y, float w, float h, float r) =>
        CreateSelectiveRoundedPath(x, y, w, h, r, r, r, r);

    public static nint CreateSelectiveRoundedPath(float x, float y, float w, float h, float rTL, float rTR, float rBR, float rBL)
    {
        GdipCreatePath(0, out nint path);
        float maxR = Math.Max(0f, Math.Min(w, h) * 0.49f);
        rTL = Math.Clamp(rTL, 0f, maxR);
        rTR = Math.Clamp(rTR, 0f, maxR);
        rBR = Math.Clamp(rBR, 0f, maxR);
        rBL = Math.Clamp(rBL, 0f, maxR);

        if (rTL > 0.5f)
            GdipAddPathArc(path, x, y, rTL * 2f, rTL * 2f, 180, 90);
        else
            GdipAddPathLine(path, x, y, x, y);

        if (rTR > 0.5f)
            GdipAddPathArc(path, x + w - rTR * 2f, y, rTR * 2f, rTR * 2f, 270, 90);
        else
            GdipAddPathLine(path, x + w, y, x + w, y);

        if (rBR > 0.5f)
            GdipAddPathArc(path, x + w - rBR * 2f, y + h - rBR * 2f, rBR * 2f, rBR * 2f, 0, 90);
        else
            GdipAddPathLine(path, x + w, y + h, x + w, y + h);

        if (rBL > 0.5f)
            GdipAddPathArc(path, x, y + h - rBL * 2f, rBL * 2f, rBL * 2f, 90, 90);
        else
            GdipAddPathLine(path, x, y + h, x, y + h);

        GdipClosePathFigure(path);
        return path;
    }
}
