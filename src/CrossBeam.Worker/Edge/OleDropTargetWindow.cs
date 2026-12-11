using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using CrossBeam.Core.Edge;
using CrossBeam.Core.Models;
using CrossBeam.Worker.Native;

namespace CrossBeam.Worker.Edge;

internal sealed class DropPayload
{
    public List<string> FilePaths { get; } = new();
    public string? Text { get; set; }
    public byte[]? ImageBmpBytes { get; set; }
}

/// <summary>Invisible 6px edge strip with COM IDropTarget that wakes only when a dragged item touches the edge.</summary>
internal sealed class OleDropTargetWindow : Win32Interop.IDropTarget, IDisposable
{
    private const string TriggerClassName = "CrossBeamEdgeTriggerWindow";
    private const uint WM_PROXIMITY_SHOW = Win32Interop.WM_APP + 10;
    private const uint WM_PROXIMITY_HIDE = Win32Interop.WM_APP + 11;

    private static bool _classRegistered;
    private readonly Win32Interop.WndProcDelegate _wndProc;
    private readonly Win32Interop.LowLevelMouseProc _mouseHookProc;
    private readonly nint _hwnd;
    private readonly NativeDropPillWindow _pill;
    private readonly Func<CrossBeamSettings> _settingsProvider;
    private readonly Func<IReadOnlyList<BondedDevice>> _devicesProvider;
    private readonly Action<DropPayload, IReadOnlyList<string>> _onDrop;

    private nint _mouseHook;
    private WorkAreaRect _triggerRect;
    private WorkAreaRect _monitorRect;
    private EdgeSide _activeSide = EdgeSide.Right;
    private string _currentHint = "items";
    private bool _enabled = true;
    private bool _inOleDrag;

    // 0%-idle mouse proximity tracking (active strictly while left button is pressed & moved >= 24px)
    private bool _leftDown;
    private int _downX;
    private int _downY;
    private bool _dragMovedEnough;
    private bool _handleRequested;

    public OleDropTargetWindow(
        NativeDropPillWindow pill,
        Func<CrossBeamSettings> settingsProvider,
        Func<IReadOnlyList<BondedDevice>> devicesProvider,
        Action<DropPayload, IReadOnlyList<string>> onDrop)
    {
        _pill = pill;
        _settingsProvider = settingsProvider;
        _devicesProvider = devicesProvider;
        _onDrop = onDrop;
        _wndProc = WndProc;
        _mouseHookProc = MouseHookCallback;

        EnsureClassRegistered(_wndProc);

        _hwnd = Win32Interop.CreateWindowExW(
            Win32Interop.WS_EX_TOPMOST | Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_LAYERED | Win32Interop.WS_EX_NOACTIVATE,
            TriggerClassName,
            "CrossBeamEdgeTrigger",
            Win32Interop.WS_POPUP,
            0, 0, 6, 200,
            nint.Zero, nint.Zero, Win32Interop.GetModuleHandleW(null), nint.Zero);

        // Alpha 1 makes the strip visually invisible while still receiving OS OLE DragEnter events.
        Win32Interop.SetLayeredWindowAttributes(_hwnd, 0, 1, Win32Interop.LWA_ALPHA);
        Win32Interop.RegisterDragDrop(_hwnd, this);
        Reposition();
    }

    public void Reposition()
    {
        var settings = _settingsProvider();
        _enabled = settings.EnableDragTrigger;
        _activeSide = settings.Edge;
        UpdateMouseHook(_enabled);

        if (!_enabled)
        {
            _handleRequested = false;
            _pill.Hide();
            Win32Interop.ShowWindow(_hwnd, Win32Interop.SW_HIDE);
            return;
        }

        var monitors = Win32Interop.GetMonitorWorkAreas();
        _monitorRect = MonitorEdgeLocator.SelectOutermostMonitor(monitors, settings.Edge);
        _triggerRect = MonitorEdgeLocator.ComputeTriggerRect(
            monitors, settings.Edge, settings.EdgeOffsetPercent, settings.ZoneLengthPercent, thicknessPx: 8);

        Win32Interop.SetWindowPos(
            _hwnd, Win32Interop.HWND_TOPMOST,
            _triggerRect.Left, _triggerRect.Top, _triggerRect.Width, _triggerRect.Height,
            Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_SHOWWINDOW);
    }

    public int DragEnter(IDataObject pDataObj, uint grfKeyState, Win32Interop.POINT pt, ref int pdwEffect)
    {
        if (!_enabled || !HasSupportedData(pDataObj, out _currentHint))
        {
            pdwEffect = Win32Interop.DROPEFFECT_NONE;
            return 0;
        }

        _inOleDrag = true;
        var settings = _settingsProvider();
        var devices = _devicesProvider();
        _pill.ExpandToPill(_triggerRect, _monitorRect, settings.Edge, settings.DeliveryMode, devices, _currentHint);

        // Temporarily expand invisible drop hitbox to cover the visible pill so gliding onto device pills never triggers DragLeave prematurely.
        var pillRect = _pill.CurrentPillRect;
        int unionL = Math.Min(_triggerRect.Left, pillRect.Left);
        int unionT = Math.Min(_triggerRect.Top, pillRect.Top);
        int unionR = Math.Max(_triggerRect.Right, pillRect.Right);
        int unionB = Math.Max(_triggerRect.Bottom, pillRect.Bottom);
        Win32Interop.SetWindowPos(
            _hwnd, Win32Interop.HWND_TOPMOST,
            unionL, unionT, unionR - unionL, unionB - unionT,
            Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_SHOWWINDOW);

        pdwEffect = Win32Interop.DROPEFFECT_COPY;
        return 0;
    }

    public int DragOver(uint grfKeyState, Win32Interop.POINT pt, ref int pdwEffect)
    {
        _pill.UpdateHover(pt, _currentHint);
        pdwEffect = Win32Interop.DROPEFFECT_COPY;
        return 0;
    }

    public int DragLeave()
    {
        _inOleDrag = false;
        _handleRequested = false;
        CollapseTriggerBack();
        _pill.Hide();
        if (_settingsProvider().TrimIdleMemory)
            Win32Interop.TrimWorkingSet();
        return 0;
    }

    public int Drop(IDataObject pDataObj, uint grfKeyState, Win32Interop.POINT pt, ref int pdwEffect)
    {
        _inOleDrag = false;
        _handleRequested = false;
        _leftDown = false;
        var targets = _pill.ResolveDropTargetIds(pt);
        CollapseTriggerBack();
        _pill.Hide();

        var payload = ExtractPayload(pDataObj);
        if (payload.FilePaths.Count > 0 || !string.IsNullOrWhiteSpace(payload.Text) || payload.ImageBmpBytes is not null)
        {
            pdwEffect = Win32Interop.DROPEFFECT_COPY;
            _onDrop(payload, targets);
        }
        else
        {
            pdwEffect = Win32Interop.DROPEFFECT_NONE;
        }

        if (_settingsProvider().TrimIdleMemory)
            Win32Interop.TrimWorkingSet();
        return 0;
    }

    private void CollapseTriggerBack()
    {
        if (!_enabled) return;
        Win32Interop.SetWindowPos(
            _hwnd, Win32Interop.HWND_TOPMOST,
            _triggerRect.Left, _triggerRect.Top, _triggerRect.Width, _triggerRect.Height,
            Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_SHOWWINDOW);
    }

    private static bool HasSupportedData(IDataObject dataObj, out string hint)
    {
        if (HasFormat(dataObj, (short)Win32Interop.CF_HDROP))
        {
            hint = "Files";
            return true;
        }
        if (HasFormat(dataObj, (short)Win32Interop.CF_UNICODETEXT))
        {
            hint = "Text / Link";
            return true;
        }
        if (HasFormat(dataObj, (short)Win32Interop.CF_DIB))
        {
            hint = "Image";
            return true;
        }
        hint = "";
        return false;
    }

    private static bool HasFormat(IDataObject dataObj, short format)
    {
        var fmt = new FORMATETC
        {
            cfFormat = format,
            dwAspect = DVASPECT.DVASPECT_CONTENT,
            lindex = -1,
            tymed = TYMED.TYMED_HGLOBAL
        };
        return dataObj.QueryGetData(ref fmt) == 0;
    }

    private static DropPayload ExtractPayload(IDataObject dataObj)
    {
        var payload = new DropPayload();

        var hdropFmt = new FORMATETC { cfFormat = (short)Win32Interop.CF_HDROP, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        if (dataObj.QueryGetData(ref hdropFmt) == 0)
        {
            dataObj.GetData(ref hdropFmt, out var med);
            try { Win32Interop.ReadHDropFiles(med.unionmember, payload.FilePaths); }
            finally { Win32Interop.ReleaseStgMedium(ref med); }
            if (payload.FilePaths.Count > 0) return payload;
        }

        var dibFmt = new FORMATETC { cfFormat = (short)Win32Interop.CF_DIB, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        if (dataObj.QueryGetData(ref dibFmt) == 0)
        {
            dataObj.GetData(ref dibFmt, out var med);
            try
            {
                nint ptr = Win32Interop.GlobalLock(med.unionmember);
                if (ptr != nint.Zero)
                {
                    try
                    {
                        int sz = checked((int)Win32Interop.GlobalSize(med.unionmember));
                        if (sz > 40)
                        {
                            var rawDib = new byte[sz];
                            Marshal.Copy(ptr, rawDib, 0, sz);
                            payload.ImageBmpBytes = Win32Interop.WrapDibAsBmp(rawDib);
                        }
                    }
                    finally { Win32Interop.GlobalUnlock(med.unionmember); }
                }
            }
            finally { Win32Interop.ReleaseStgMedium(ref med); }
            if (payload.ImageBmpBytes is not null) return payload;
        }

        var textFmt = new FORMATETC { cfFormat = (short)Win32Interop.CF_UNICODETEXT, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        if (dataObj.QueryGetData(ref textFmt) == 0)
        {
            dataObj.GetData(ref textFmt, out var med);
            try
            {
                nint ptr = Win32Interop.GlobalLock(med.unionmember);
                if (ptr != nint.Zero)
                {
                    try { payload.Text = Marshal.PtrToStringUni(ptr); }
                    finally { Win32Interop.GlobalUnlock(med.unionmember); }
                }
            }
            finally { Win32Interop.ReleaseStgMedium(ref med); }
        }

        return payload;
    }

    private static void EnsureClassRegistered(Win32Interop.WndProcDelegate wndProc)
    {
        if (_classRegistered) return;
        var wc = new Win32Interop.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.WNDCLASSEXW>(),
            lpfnWndProc = wndProc,
            hInstance = Win32Interop.GetModuleHandleW(null),
            lpszClassName = TriggerClassName
        };
        Win32Interop.RegisterClassExW(ref wc);
        _classRegistered = true;
    }

    private void UpdateMouseHook(bool enable)
    {
        if (enable && _mouseHook == nint.Zero)
        {
            _mouseHook = Win32Interop.SetWindowsHookExW(
                Win32Interop.WH_MOUSE_LL,
                _mouseHookProc,
                Win32Interop.GetModuleHandleW(null),
                0);
        }
        else if (!enable && _mouseHook != nint.Zero)
        {
            Win32Interop.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = nint.Zero;
        }
    }

    private nint MouseHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && _enabled)
        {
            uint msg = unchecked((uint)wParam);
            if (msg == Win32Interop.WM_LBUTTONDOWN)
            {
                var info = Marshal.PtrToStructure<Win32Interop.MSLLHOOKSTRUCT>(lParam);
                _leftDown = true;
                _downX = info.pt.x;
                _downY = info.pt.y;
                _dragMovedEnough = false;
                _handleRequested = false;
            }
            else if (msg == Win32Interop.WM_LBUTTONUP)
            {
                _leftDown = false;
                _dragMovedEnough = false;
                if (_handleRequested)
                {
                    _handleRequested = false;
                    Win32Interop.PostMessageW(_hwnd, WM_PROXIMITY_HIDE, nint.Zero, nint.Zero);
                }
            }
            else if (msg == Win32Interop.WM_MOUSEMOVE && _leftDown && !_inOleDrag)
            {
                var info = Marshal.PtrToStructure<Win32Interop.MSLLHOOKSTRUCT>(lParam);
                if (!_dragMovedEnough)
                {
                    if (Math.Abs(info.pt.x - _downX) + Math.Abs(info.pt.y - _downY) >= 24)
                        _dragMovedEnough = true;
                }

                if (_dragMovedEnough)
                {
                    bool near = IsNearTriggerZone(info.pt);
                    if (near != _handleRequested)
                    {
                        _handleRequested = near;
                        Win32Interop.PostMessageW(_hwnd, near ? WM_PROXIMITY_SHOW : WM_PROXIMITY_HIDE, nint.Zero, nint.Zero);
                    }
                }
            }
        }
        return Win32Interop.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private bool IsNearTriggerZone(Win32Interop.POINT pt)
    {
        const int prox = 180;
        const int spanPad = 140;
        return _activeSide switch
        {
            EdgeSide.Top => pt.y <= _monitorRect.Top + prox &&
                            pt.y >= _monitorRect.Top - 16 &&
                            pt.x >= _triggerRect.Left - spanPad &&
                            pt.x <= _triggerRect.Right + spanPad,
            EdgeSide.Left => pt.x <= _monitorRect.Left + prox &&
                             pt.x >= _monitorRect.Left - 16 &&
                             pt.y >= _triggerRect.Top - spanPad &&
                             pt.y <= _triggerRect.Bottom + spanPad,
            _ => pt.x >= _monitorRect.Right - prox &&
                 pt.x <= _monitorRect.Right + 16 &&
                 pt.y >= _triggerRect.Top - spanPad &&
                 pt.y <= _triggerRect.Bottom + spanPad
        };
    }

    private nint WndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_PROXIMITY_SHOW && _enabled && !_inOleDrag)
        {
            var expandedStrip = MonitorEdgeLocator.ComputeTriggerRect(
                [_monitorRect], _activeSide, _settingsProvider().EdgeOffsetPercent, _settingsProvider().ZoneLengthPercent, thicknessPx: 22);
            Win32Interop.SetWindowPos(
                _hwnd, Win32Interop.HWND_TOPMOST,
                expandedStrip.Left, expandedStrip.Top, expandedStrip.Width, expandedStrip.Height,
                Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_SHOWWINDOW);
            _pill.ShowEdgeHandle(_triggerRect, _monitorRect, _activeSide);
            return nint.Zero;
        }
        if (msg == WM_PROXIMITY_HIDE && !_inOleDrag)
        {
            _pill.HideEdgeHandle();
            CollapseTriggerBack();
            if (_settingsProvider().TrimIdleMemory)
                Win32Interop.TrimWorkingSet();
            return nint.Zero;
        }
        return Win32Interop.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        UpdateMouseHook(false);
        if (_hwnd != nint.Zero)
        {
            Win32Interop.RevokeDragDrop(_hwnd);
            Win32Interop.DestroyWindow(_hwnd);
        }
    }
}
