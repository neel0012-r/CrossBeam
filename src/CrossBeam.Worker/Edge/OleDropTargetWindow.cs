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

/// <summary>
/// Full-edge invisible OLE IDropTarget that stays SW_HIDE at rest (zero dead zones),
/// arms silently during left-button drags near the configured edge (~4 cm), and reveals/expands
/// the Win11 Acrylic pill ONLY for genuine OLE file, image, or text drags.
/// </summary>
internal sealed class OleDropTargetWindow : Win32Interop.IDropTarget, IDisposable
{
    private const string TriggerClassName = "CrossBeamEdgeTriggerWindow";
    private const uint WM_PROXIMITY_SHOW = Win32Interop.WM_APP + 10;
    private const uint WM_PROXIMITY_HIDE = Win32Interop.WM_APP + 11;
    private const nint WatchdogTimerId = 201;

    private static readonly short CfInetUrlW = unchecked((short)Win32Interop.RegisterClipboardFormatW("UniformResourceLocatorW"));
    private static readonly short CfInetUrlA = unchecked((short)Win32Interop.RegisterClipboardFormatW("UniformResourceLocator"));
    private static readonly short CfFileGroupDescW = unchecked((short)Win32Interop.RegisterClipboardFormatW("FileGroupDescriptorW"));
    private static readonly short CfFileContents = unchecked((short)Win32Interop.RegisterClipboardFormatW("FileContents"));

    private static bool _classRegistered;
    private readonly Win32Interop.WndProcDelegate _wndProc;
    private readonly Win32Interop.LowLevelMouseProc _mouseHookProc;
    private readonly nint _hwnd;
    private readonly nint _arrowCursor;
    private readonly NativeDropPillWindow _pill;
    private readonly Func<CrossBeamSettings> _settingsProvider;
    private readonly Func<IReadOnlyList<BondedDevice>> _devicesProvider;
    private readonly Action<DropPayload, IReadOnlyList<string>> _onDrop;

    private nint _mouseHook;
    private IReadOnlyList<MonitorDescriptor> _monitors = [];
    private MonitorDescriptor? _activeMonitor;
    private WorkAreaRect _monitorRect;
    private WorkAreaRect _monitorBounds;
    private WorkAreaRect _pillBoundsRect;
    private WorkAreaRect _edgeSpanRect;
    private WorkAreaRect _activeAnchorRect;
    private EdgeSide _activeSide = EdgeSide.Right;
    private string _targetMonitorId = MonitorEdgeLocator.MonitorModeAuto;
    private string _currentHint = "Files";
    private bool _enabled = true;
    private bool _triggerArmed;
    private bool _inOleDrag;
    private bool _pillExpanded;
    private long _oleMouseUpTick;
    private double _dpiScale = 1.0;

    private bool _leftDown;
    private bool _ignoreThisDrag;
    private int _downX;
    private int _downY;
    private bool _dragMovedEnough;
    private bool _handleRequested;

    private int ApproachPx => (int)Math.Round(152 * _dpiScale); // ~4 cm silent arming window
    private int ExpandPx => (int)Math.Round(58 * _dpiScale);    // comfortable edge catch zone for genuine OLE drags
    private int MinDragTravelPx => (int)Math.Round(30 * _dpiScale);
    private int MinTowardEdgePx => (int)Math.Round(12 * _dpiScale);

    private static readonly bool EdgeLogEnabled = Environment.GetEnvironmentVariable("CROSSBEAM_EDGE_LOG") == "1";
    private static void EdgeLog(string msg)
    {
        if (!EdgeLogEnabled) return;
        try
        {
            var p = Path.Combine(AppPaths.DataRoot, "edge-diag.log");
            File.AppendAllText(p, $"{DateTime.Now:HH:mm:ss.fff} {msg}\r\n");
        }
        catch { }
    }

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
        _arrowCursor = Win32Interop.LoadCursorW(nint.Zero, new nint(Win32Interop.IDC_ARROW));

        EnsureClassRegistered(_wndProc, _arrowCursor);

        _hwnd = Win32Interop.CreateWindowExW(
            Win32Interop.WS_EX_TOPMOST | Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_LAYERED | Win32Interop.WS_EX_NOACTIVATE,
            TriggerClassName,
            "CrossBeamEdgeTrigger",
            Win32Interop.WS_POPUP,
            0, 0, 8, 200,
            nint.Zero, nint.Zero, Win32Interop.GetModuleHandleW(null), nint.Zero);

        Win32Interop.SetLayeredWindowAttributes(_hwnd, 0, 1, Win32Interop.LWA_ALPHA);
        Win32Interop.RegisterDragDrop(_hwnd, this);
        Reposition();
    }

    public void Reposition()
    {
        var settings = _settingsProvider();
        _enabled = settings.EnableDragTrigger;
        _activeSide = settings.Edge;
        _targetMonitorId = settings.TargetMonitorId;
        UpdateMouseHook(_enabled);

        _monitors = Win32Interop.GetMonitorDetails();
        var chosen = MonitorEdgeLocator.SelectMonitor(_monitors, _activeSide, _targetMonitorId);
        ApplyMonitorDescriptor(chosen);

        DisarmAndHideAll(smoothPill: false);
    }

    private void ApplyMonitorDescriptor(MonitorDescriptor mon)
    {
        _activeMonitor = mon;
        _monitorRect = mon.WorkArea;
        _monitorBounds = mon.Bounds;

        _dpiScale = Win32Interop.GetMonitorDpiScale(_monitorRect);
        if (_dpiScale <= 1.0)
        {
            uint dpi = Win32Interop.GetDpiForWindow(_hwnd);
            if (dpi >= 96) _dpiScale = Math.Clamp(dpi / 96.0, 1.0, 3.0);
        }

        bool autoHide = Win32Interop.IsTaskbarAutoHideEnabled();
        int safeBottomPx = (int)Math.Round((autoHide ? 44 : 16) * _dpiScale);
        int safeBottomEdge = Math.Max(_monitorRect.Top + 140, _monitorRect.Bottom - safeBottomPx);
        _pillBoundsRect = new WorkAreaRect(_monitorRect.Left, _monitorRect.Top, _monitorRect.Right, safeBottomEdge);
        _edgeSpanRect = ComputeFullEdgeSpan(_monitorRect, _activeSide, _dpiScale, safeBottomPx);
    }

    private static WorkAreaRect ComputeFullEdgeSpan(WorkAreaRect mon, EdgeSide side, double dpiScale, int safeBottomPx)
    {
        if (side == EdgeSide.Top)
        {
            int l = Math.Min(mon.Right - 180, mon.Left + (int)Math.Round(60 * dpiScale));
            int r = Math.Max(l + 120, mon.Right - (int)Math.Round(160 * dpiScale));
            return new WorkAreaRect(l, mon.Top, r, mon.Top + 8);
        }

        int t = Math.Min(mon.Bottom - 120, mon.Top + (int)Math.Round(48 * dpiScale));
        int b = Math.Max(t + 100, mon.Bottom - safeBottomPx);
        return side == EdgeSide.Left
            ? new WorkAreaRect(mon.Left, t, mon.Left + 8, b)
            : new WorkAreaRect(mon.Right - 8, t, mon.Right, b);
    }

    private WorkAreaRect ComputeCursorAnchor(Win32Interop.POINT pt) =>
        new(pt.x - 4, pt.y - 4, pt.x + 4, pt.y + 4);

    public int DragEnter(IDataObject pDataObj, uint grfKeyState, Win32Interop.POINT pt, ref int pdwEffect)
    {
        if (!_enabled || Win32Interop.IsCursorLockedOrHiddenForGame(_monitorBounds) || !HasSupportedData(pDataObj, out _currentHint))
        {
            pdwEffect = Win32Interop.DROPEFFECT_NONE;
            return 0;
        }

        _inOleDrag = true;
        _oleMouseUpTick = 0;
        _activeAnchorRect = ComputeCursorAnchor(pt);

        var settings = _settingsProvider();
        var devices = _devicesProvider();

        int dist = DistanceFromActiveEdge(pt);
        EdgeLog($"DragEnter pt=({pt.x},{pt.y}) dist={dist} expandPx={ExpandPx} hint={_currentHint}");
        bool cursorInsideBox;
        if (dist <= ExpandPx + (int)Math.Round(8 * _dpiScale))
        {
            _pillExpanded = true;
            _pill.ExpandToPill(_activeAnchorRect, _pillBoundsRect, settings.Edge, settings.DeliveryMode, devices, _currentHint);
            cursorInsideBox = IsPointInsideRect(pt, _pill.CurrentPillRect);
            _pill.SetDropHoverActive(cursorInsideBox);
        }
        else
        {
            _pillExpanded = false;
            _pill.SetDropHoverActive(false);
            _pill.ShowEdgeHandle(_activeAnchorRect, _pillBoundsRect, settings.Edge, settings.DeliveryMode, devices, _currentHint);
            cursorInsideBox = false;
        }

        var edgeDock = ComputeExactStrip(ExpandPx);
        var targetPill = _pill.ComputeTargetPillRect(_activeAnchorRect, _pillBoundsRect, settings.Edge, settings.DeliveryMode, devices);
        int unionL = Math.Min(edgeDock.Left, targetPill.Left);
        int unionT = Math.Min(edgeDock.Top, targetPill.Top);
        int unionR = Math.Max(edgeDock.Right, targetPill.Right);
        int unionB = Math.Max(edgeDock.Bottom, targetPill.Bottom);
        Win32Interop.SetWindowPos(
            _hwnd, Win32Interop.HWND_TOPMOST,
            unionL, unionT, unionR - unionL, unionB - unionT,
            Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_SHOWWINDOW);

        Win32Interop.SetTimer(_hwnd, WatchdogTimerId, 120, nint.Zero);
        pdwEffect = cursorInsideBox ? Win32Interop.DROPEFFECT_COPY : Win32Interop.DROPEFFECT_NONE;
        return 0;
    }

    public int DragOver(uint grfKeyState, Win32Interop.POINT pt, ref int pdwEffect)
    {
        if (!_inOleDrag)
        {
            pdwEffect = Win32Interop.DROPEFFECT_NONE;
            return 0;
        }

        if (!_pillExpanded)
        {
            int dist = DistanceFromActiveEdge(pt);
            if (dist <= ExpandPx)
            {
                _pillExpanded = true;
                var settings = _settingsProvider();
                _pill.ExpandToPill(_activeAnchorRect, _pillBoundsRect, settings.Edge, settings.DeliveryMode, _devicesProvider(), _currentHint);
            }
            else
            {
                pdwEffect = Win32Interop.DROPEFFECT_NONE;
                return 0;
            }
        }

        bool insideBox = IsPointInsideRect(pt, _pill.CurrentPillRect);
        _pill.SetDropHoverActive(insideBox);
        if (insideBox)
            _pill.UpdateHover(pt, _currentHint);

        pdwEffect = insideBox ? Win32Interop.DROPEFFECT_COPY : Win32Interop.DROPEFFECT_NONE;
        return 0;
    }

    public int DragLeave()
    {
        // Preserve active mouse button tracking if the user pulled back while STILL dragging the same file!
        DisarmAndHideAll(smoothPill: true, preserveActiveButton: true);
        if (_settingsProvider().TrimIdleMemory)
            Win32Interop.TrimWorkingSet();
        return 0;
    }

    public int Drop(IDataObject pDataObj, uint grfKeyState, Win32Interop.POINT pt, ref int pdwEffect)
    {
        bool insideBox = _pill.IsExpanded && IsPointInsideRect(pt, _pill.CurrentPillRect);
        if (!insideBox)
        {
            DisarmAndHideAll(smoothPill: true);
            pdwEffect = Win32Interop.DROPEFFECT_NONE;
            if (_settingsProvider().TrimIdleMemory)
                Win32Interop.TrimWorkingSet();
            return 0;
        }

        var targets = _pill.ResolveDropTargetIds(pt);
        DisarmAndHideAll(smoothPill: false);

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

    private static bool IsPointInsideRect(Win32Interop.POINT pt, WorkAreaRect r) =>
        r.Width > 0 && r.Height > 0 && pt.x >= r.Left && pt.x <= r.Right && pt.y >= r.Top && pt.y <= r.Bottom;

    private WorkAreaRect ComputeExactStrip(int depthPx) =>
        _activeSide switch
        {
            EdgeSide.Top => new WorkAreaRect(_edgeSpanRect.Left, _monitorRect.Top, _edgeSpanRect.Right, Math.Min(_monitorRect.Bottom, _monitorRect.Top + depthPx)),
            EdgeSide.Left => new WorkAreaRect(_monitorRect.Left, _edgeSpanRect.Top, Math.Min(_monitorRect.Right, _monitorRect.Left + depthPx), _edgeSpanRect.Bottom),
            _ => new WorkAreaRect(Math.Max(_monitorRect.Left, _monitorRect.Right - depthPx), _edgeSpanRect.Top, _monitorRect.Right, _edgeSpanRect.Bottom)
        };

    private int DistanceFromActiveEdge(Win32Interop.POINT pt) =>
        _activeSide switch
        {
            EdgeSide.Top => Math.Max(0, pt.y - _monitorRect.Top),
            EdgeSide.Left => Math.Max(0, pt.x - _monitorRect.Left),
            _ => Math.Max(0, _monitorRect.Right - pt.x)
        };

    private void DisarmAndHideAll(bool smoothPill, bool preserveActiveButton = false)
    {
        Win32Interop.KillTimer(_hwnd, WatchdogTimerId);
        _inOleDrag = false;
        _oleMouseUpTick = 0;
        _pillExpanded = false;
        _triggerArmed = false;
        _handleRequested = false;

        bool physicallyHeld = (Win32Interop.GetAsyncKeyState(Win32Interop.VK_LBUTTON) & 0x8000) != 0;
        bool keepDragging = preserveActiveButton && physicallyHeld && !_ignoreThisDrag;
        if (keepDragging)
        {
            _leftDown = true;
            _dragMovedEnough = true;
        }
        else
        {
            _leftDown = physicallyHeld;
            _dragMovedEnough = false;
            if (!physicallyHeld)
                _ignoreThisDrag = false;
        }

        Win32Interop.ShowWindow(_hwnd, Win32Interop.SW_HIDE);
        if (smoothPill)
            _pill.SmoothHide();
        else
            _pill.Hide();
    }

    private static bool HasSupportedData(IDataObject dataObj, out string hint)
    {
        if (HasFormat(dataObj, (short)Win32Interop.CF_HDROP))
        {
            hint = "Files";
            return true;
        }
        if (HasFormat(dataObj, (short)Win32Interop.CF_UNICODETEXT) ||
            HasFormat(dataObj, (short)Win32Interop.CF_TEXT) ||
            (CfInetUrlW != 0 && HasFormat(dataObj, CfInetUrlW)) ||
            (CfInetUrlA != 0 && HasFormat(dataObj, CfInetUrlA)))
        {
            hint = "Text / Link";
            return true;
        }
        if (HasFormat(dataObj, (short)Win32Interop.CF_DIB) || HasFormat(dataObj, (short)Win32Interop.CF_DIBV5))
        {
            hint = "Image";
            return true;
        }
        if (CfFileGroupDescW != 0 && CfFileContents != 0 && HasFormat(dataObj, CfFileGroupDescW))
        {
            hint = "File";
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
            tymed = TYMED.TYMED_HGLOBAL | TYMED.TYMED_ISTREAM
        };
        if (dataObj.QueryGetData(ref fmt) == 0)
            return true;

        var alt = new FORMATETC
        {
            cfFormat = format,
            dwAspect = DVASPECT.DVASPECT_CONTENT,
            lindex = 0,
            tymed = TYMED.TYMED_HGLOBAL | TYMED.TYMED_ISTREAM
        };
        return dataObj.QueryGetData(ref alt) == 0;
    }

    private static byte[]? TryGetFormatBytes(IDataObject dataObj, short format, int lindex = -1)
    {
        var fmt = new FORMATETC
        {
            cfFormat = format,
            dwAspect = DVASPECT.DVASPECT_CONTENT,
            lindex = lindex,
            tymed = TYMED.TYMED_HGLOBAL | TYMED.TYMED_ISTREAM
        };
        if (dataObj.QueryGetData(ref fmt) != 0)
            return null;

        dataObj.GetData(ref fmt, out var med);
        try
        {
            if (med.tymed == TYMED.TYMED_HGLOBAL && med.unionmember != nint.Zero)
                return Win32Interop.ReadHGlobalBytes(med.unionmember);
            if (med.tymed == TYMED.TYMED_ISTREAM && med.unionmember != nint.Zero)
            {
                var streamObj = Marshal.GetObjectForIUnknown(med.unionmember) as IStream;
                return Win32Interop.ReadIStreamBytes(streamObj);
            }
        }
        catch { }
        finally
        {
            Win32Interop.ReleaseStgMedium(ref med);
        }
        return null;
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

        // Virtual browser/archive single-file drop (FileGroupDescriptorW + FileContents)
        if (CfFileGroupDescW != 0 && CfFileContents != 0)
        {
            var fgd = TryGetFormatBytes(dataObj, CfFileGroupDescW);
            var content = TryGetFormatBytes(dataObj, CfFileContents, lindex: 0);
            if (fgd is not null && fgd.Length >= 76 && content is not null && content.Length > 0)
            {
                int nameOffset = 76; // FILEDESCRIPTORW.cFileName starts at byte 76 (after 4-byte count + 72 bytes metadata)
                int nameBytes = Math.Min(520, Math.Max(0, fgd.Length - nameOffset));
                string rawName = System.Text.Encoding.Unicode.GetString(fgd, nameOffset, nameBytes).Split('\0')[0].Trim();
                if (!string.IsNullOrWhiteSpace(rawName))
                {
                    try
                    {
                        string tempDir = Path.Combine(AppPaths.StagingDirectory, "BrowserDrop");
                        Directory.CreateDirectory(tempDir);
                        string safe = Core.Security.FilenameSanitizer.SanitizeFileName(rawName);
                        string tempFile = Path.Combine(tempDir, $"{Guid.NewGuid():N}_{safe}");
                        File.WriteAllBytes(tempFile, content);
                        payload.FilePaths.Add(tempFile);
                        return payload;
                    }
                    catch { }
                }
            }
        }

        var dibBytes = TryGetFormatBytes(dataObj, (short)Win32Interop.CF_DIB);
        if (dibBytes is not null && dibBytes.Length > 40)
        {
            payload.ImageBmpBytes = Win32Interop.WrapDibAsBmp(dibBytes);
            return payload;
        }

        var uniBytes = TryGetFormatBytes(dataObj, (short)Win32Interop.CF_UNICODETEXT);
        if (uniBytes is not null && uniBytes.Length >= 2)
        {
            var txt = System.Text.Encoding.Unicode.GetString(uniBytes).TrimEnd('\0');
            if (!string.IsNullOrWhiteSpace(txt))
            {
                payload.Text = txt;
                return payload;
            }
        }

        if (CfInetUrlW != 0)
        {
            var urlW = TryGetFormatBytes(dataObj, CfInetUrlW);
            if (urlW is not null && urlW.Length >= 2)
            {
                var u = System.Text.Encoding.Unicode.GetString(urlW).TrimEnd('\0');
                if (!string.IsNullOrWhiteSpace(u))
                {
                    payload.Text = u;
                    return payload;
                }
            }
        }

        var ansiBytes = TryGetFormatBytes(dataObj, (short)Win32Interop.CF_TEXT);
        if (ansiBytes is not null && ansiBytes.Length > 0)
        {
            var txt = System.Text.Encoding.Default.GetString(ansiBytes).TrimEnd('\0');
            if (!string.IsNullOrWhiteSpace(txt))
            {
                payload.Text = txt;
                return payload;
            }
        }

        if (CfInetUrlA != 0)
        {
            var urlA = TryGetFormatBytes(dataObj, CfInetUrlA);
            if (urlA is not null && urlA.Length > 0)
            {
                var u = System.Text.Encoding.Default.GetString(urlA).TrimEnd('\0');
                if (!string.IsNullOrWhiteSpace(u))
                    payload.Text = u;
            }
        }

        return payload;
    }

    private static void EnsureClassRegistered(Win32Interop.WndProcDelegate wndProc, nint hCursor)
    {
        if (_classRegistered) return;
        var wc = new Win32Interop.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.WNDCLASSEXW>(),
            lpfnWndProc = wndProc,
            hInstance = Win32Interop.GetModuleHandleW(null),
            hCursor = hCursor,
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
                if (string.Equals(_targetMonitorId, MonitorEdgeLocator.MonitorModeFollowCursor, StringComparison.OrdinalIgnoreCase) &&
                    _monitors.Count > 1 &&
                    (_activeMonitor is null || !_activeMonitor.Bounds.Contains(info.pt.x, info.pt.y)))
                {
                    var hoveredMon = MonitorEdgeLocator.SelectMonitor(_monitors, _activeSide, _targetMonitorId, info.pt.x, info.pt.y);
                    ApplyMonitorDescriptor(hoveredMon);
                }

                _inOleDrag = false;
                _oleMouseUpTick = 0;
                _triggerArmed = false;
                _pillExpanded = false;
                _leftDown = true;
                _downX = info.pt.x;
                _downY = info.pt.y;
                _dragMovedEnough = false;
                _handleRequested = false;
                // Ignore browser Pointer Lock (FPS games), confined cursors, and scrollbar/caption-button clicks.
                // NOTE: Do NOT poison _ignoreThisDrag on IDC_IBEAM at LBUTTONDOWN — Chrome URL/text drags start as IDC_IBEAM
                // and switch to an OLE drag cursor once dragging begins!
                _ignoreThisDrag = Win32Interop.IsCursorLockedOrHiddenForGame(_monitorBounds)
                                  || IsWindowChromeOrScrollbarClick(info.pt);
                EdgeLog($"LBTN_DOWN pt=({info.pt.x},{info.pt.y}) ignore={_ignoreThisDrag}");
            }
            else if (msg == Win32Interop.WM_LBUTTONUP)
            {
                _leftDown = false;
                _dragMovedEnough = false;
                _ignoreThisDrag = false;
                // CRITICAL: If an OLE drag is active, let Windows OLE dispatch Drop()/DragLeave() naturally instead of hiding _hwnd early!
                if (!_inOleDrag && (_handleRequested || _triggerArmed))
                {
                    _handleRequested = false;
                    Win32Interop.PostMessageW(_hwnd, WM_PROXIMITY_HIDE, nint.Zero, nint.Zero);
                }
            }
            else if (msg == Win32Interop.WM_MOUSEMOVE && !_inOleDrag)
            {
                if ((Win32Interop.GetAsyncKeyState(Win32Interop.VK_LBUTTON) & 0x8000) == 0)
                {
                    _leftDown = false;
                    _dragMovedEnough = false;
                    _ignoreThisDrag = false;
                    if (_handleRequested || _triggerArmed)
                    {
                        _handleRequested = false;
                        Win32Interop.PostMessageW(_hwnd, WM_PROXIMITY_HIDE, nint.Zero, nint.Zero);
                    }
                    return Win32Interop.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                }

                var info = Marshal.PtrToStructure<Win32Interop.MSLLHOOKSTRUCT>(lParam);
                if ((info.flags & Win32Interop.LLMHF_INJECTED) != 0)
                    return Win32Interop.CallNextHookEx(_mouseHook, nCode, wParam, lParam);

                if (Win32Interop.IsCursorLockedOrHiddenForGame(_monitorBounds))
                {
                    _ignoreThisDrag = true;
                    _dragMovedEnough = false;
                    if (_handleRequested || _triggerArmed)
                    {
                        _handleRequested = false;
                        Win32Interop.PostMessageW(_hwnd, WM_PROXIMITY_HIDE, nint.Zero, nint.Zero);
                    }
                    return Win32Interop.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                }

                if (_ignoreThisDrag)
                    return Win32Interop.CallNextHookEx(_mouseHook, nCode, wParam, lParam);

                if (!_leftDown)
                    return Win32Interop.CallNextHookEx(_mouseHook, nCode, wParam, lParam);

                // While cursor is I-beam (selecting text) or resize arrow, skip showing WITHOUT permanently ignoring the drag
                // so URL/text drags that transition into an OLE drag cursor still open the sidebar smoothly.
                if (Win32Interop.IsNonDragSystemCursor())
                {
                    if (_handleRequested)
                    {
                        _handleRequested = false;
                        Win32Interop.PostMessageW(_hwnd, WM_PROXIMITY_HIDE, nint.Zero, nint.Zero);
                    }
                    return Win32Interop.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                }

                if (!_dragMovedEnough)
                {
                    int totalDist = Math.Abs(info.pt.x - _downX) + Math.Abs(info.pt.y - _downY);
                    int toward = _activeSide switch
                    {
                        EdgeSide.Top => _downY - info.pt.y,
                        EdgeSide.Left => _downX - info.pt.x,
                        _ => info.pt.x - _downX
                    };
                    if (totalDist >= MinDragTravelPx && toward >= MinTowardEdgePx)
                        _dragMovedEnough = true;
                }

                if (_dragMovedEnough)
                {
                    bool near = IsNearApproachZone(info.pt);
                    if (near != _handleRequested)
                    {
                        _handleRequested = near;
                        EdgeLog($"PROX near={near} pt=({info.pt.x},{info.pt.y})");
                        Win32Interop.PostMessageW(_hwnd, near ? WM_PROXIMITY_SHOW : WM_PROXIMITY_HIDE, new nint(info.pt.x), new nint(info.pt.y));
                    }
                }
            }
        }
        return Win32Interop.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private bool IsWindowChromeOrScrollbarClick(Win32Interop.POINT pt)
    {
        // Ignore top-right window caption buttons or 24px scrollbar/border edge
        if (pt.y <= _monitorRect.Top + 48 && pt.x >= _monitorRect.Right - 170)
            return true;

        int sbMargin = (int)Math.Round(24 * _dpiScale);
        return _activeSide switch
        {
            EdgeSide.Top => pt.y <= _monitorRect.Top + sbMargin,
            EdgeSide.Left => pt.x <= _monitorRect.Left + sbMargin,
            _ => pt.x >= _monitorRect.Right - sbMargin
        };
    }

    private bool IsNearApproachZone(Win32Interop.POINT pt)
    {
        int prox = ApproachPx + (int)Math.Round(14 * _dpiScale);
        return _activeSide switch
        {
            EdgeSide.Top => pt.y <= _monitorRect.Top + prox &&
                            pt.y >= _monitorRect.Top - 16 &&
                            pt.x >= _edgeSpanRect.Left - 24 &&
                            pt.x <= _edgeSpanRect.Right + 24,
            EdgeSide.Left => pt.x <= _monitorRect.Left + prox &&
                             pt.x >= _monitorRect.Left - 16 &&
                             pt.y >= _edgeSpanRect.Top - 24 &&
                             pt.y <= _edgeSpanRect.Bottom + 24,
            _ => pt.x >= _monitorRect.Right - prox &&
                 pt.x <= _monitorRect.Right + 16 &&
                 pt.y >= _edgeSpanRect.Top - 24 &&
                 pt.y <= _edgeSpanRect.Bottom + 24
        };
    }

    private static bool IsMovingOrResizingWindow()
    {
        var gti = new Win32Interop.GUITHREADINFO { cbSize = Marshal.SizeOf<Win32Interop.GUITHREADINFO>() };
        return Win32Interop.GetGUIThreadInfo(0, ref gti) && (gti.flags & Win32Interop.GUI_INMOVESIZE) != 0;
    }

    private nint WndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == Win32Interop.WM_DISPLAYCHANGE)
        {
            Reposition();
            return nint.Zero;
        }

        if (msg == Win32Interop.WM_SETCURSOR)
        {
            Win32Interop.SetCursor(_arrowCursor);
            return new nint(1);
        }

        if (msg == Win32Interop.WM_TIMER && wParam == WatchdogTimerId)
        {
            if (Win32Interop.IsCursorLockedOrHiddenForGame(_monitorBounds))
            {
                DisarmAndHideAll(smoothPill: false);
                return nint.Zero;
            }

            if ((Win32Interop.GetAsyncKeyState(Win32Interop.VK_LBUTTON) & 0x8000) == 0)
            {
                if (_inOleDrag)
                {
                    if (_oleMouseUpTick == 0)
                        _oleMouseUpTick = Environment.TickCount64;
                    else if (Environment.TickCount64 - _oleMouseUpTick >= 260)
                        DisarmAndHideAll(smoothPill: true);
                }
                else
                {
                    DisarmAndHideAll(smoothPill: false);
                }
            }
            else
            {
                _oleMouseUpTick = 0;
            }
            return nint.Zero;
        }

        if (msg == WM_PROXIMITY_SHOW && _enabled && !_inOleDrag)
        {
            bool movingWin = IsMovingOrResizingWindow();
            bool gameLock = Win32Interop.IsCursorLockedOrHiddenForGame(_monitorBounds);
            bool nonDragCur = Win32Interop.IsNonDragSystemCursor();
            bool ncHit = Win32Interop.IsNonClientDragHit(new Win32Interop.POINT { x = _downX, y = _downY });
            bool btnUp = (Win32Interop.GetAsyncKeyState(Win32Interop.VK_LBUTTON) & 0x8000) == 0;
            EdgeLog($"WM_PROXIMITY_SHOW moving={movingWin} game={gameLock} cur={nonDragCur} nc={ncHit} btnUp={btnUp} down=({_downX},{_downY})");

            if (movingWin || gameLock || nonDragCur || ncHit || btnUp)
            {
                if (movingWin || gameLock || ncHit)
                    _ignoreThisDrag = true;
                _handleRequested = false;
                return nint.Zero;
            }

            _triggerArmed = true;
            var pt = new Win32Interop.POINT { x = wParam.ToInt32(), y = lParam.ToInt32() };
            _activeAnchorRect = ComputeCursorAnchor(pt);

            // IMPORTANT: Do NOT show any visible glass UI here! WH_MOUSE_LL cannot distinguish empty
            // Desktop rubber-band drags from real files. Only arm the invisible IDropTarget strip;
            // the Liquid Glass sidebar will appear strictly inside DragEnter once HasSupportedData confirms a real item.
            var strip = ComputeExactStrip(ExpandPx);
            Win32Interop.SetWindowPos(
                _hwnd, Win32Interop.HWND_TOPMOST,
                strip.Left, strip.Top, strip.Width, strip.Height,
                Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_SHOWWINDOW);
            if (IsPointInsideRect(pt, strip))
                Win32Interop.SendZeroMouseMove();
            Win32Interop.SetTimer(_hwnd, WatchdogTimerId, 120, nint.Zero);
            return nint.Zero;
        }

        if (msg == WM_PROXIMITY_HIDE && !_inOleDrag)
        {
            DisarmAndHideAll(smoothPill: true);
            if (_settingsProvider().TrimIdleMemory)
                Win32Interop.TrimWorkingSet();
            return nint.Zero;
        }

        return Win32Interop.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        Win32Interop.KillTimer(_hwnd, WatchdogTimerId);
        UpdateMouseHook(false);
        if (_hwnd != nint.Zero)
        {
            Win32Interop.RevokeDragDrop(_hwnd);
            Win32Interop.DestroyWindow(_hwnd);
        }
    }
}
