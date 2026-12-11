using System.Diagnostics;
using System.Runtime.InteropServices;
using CrossBeam.Core.Edge;
using CrossBeam.Core.Models;
using CrossBeam.Worker.Native;

namespace CrossBeam.Worker.Edge;

/// <summary>Minimal Win11 Acrylic glass drop pill &amp; slim edge bar visible ONLY while dragging a real item.</summary>
internal sealed class NativeDropPillWindow : IDisposable
{
    private const string PillClassName = "CrossBeamAcrylicDropPillWindow";
    private const string ToastClassName = "CrossBeamCornerToastWindow";
    private const nint ToastTimerId = 101;
    private const nint AnimTimerId = 102;
    private const uint SRCCOPY = 0x00CC0020;

    private enum PillStage
    {
        Hidden,
        EdgeHandle,
        Expanded,
        Collapsing
    }

    private static bool _classesRegistered;
    private readonly Win32Interop.WndProcDelegate _pillProc;
    private readonly Win32Interop.WndProcDelegate _toastProc;
    private readonly nint _pillHwnd;
    private readonly nint _toastHwnd;
    private readonly nint _fontFamily;
    private readonly nint _gpLogoBitmap;
    private readonly bool _hasNativeAcrylic;

    private WorkAreaRect _currentPillRect;
    private WorkAreaRect _animFromRect;
    private WorkAreaRect _animToRect;
    private long _animStartTimestamp;
    private double _animDurationMs = 180;
    private float _currentProgress = 1.0f;
    private PillStage _stage = PillStage.Hidden;
    private string _currentHint = "Files";
    private EdgeSide _currentSide = EdgeSide.Right;
    private IReadOnlyList<BondedDevice> _devices = [];
    private DeliveryMode _deliveryMode = DeliveryMode.DefaultDevice;
    private int _hoveredSlot = -1;
    private readonly List<(int SlotIndex, Win32Interop.RECT Bounds, string DeviceId)> _slotRects = new();

    public NativeDropPillWindow()
    {
        _pillProc = PillWndProc;
        _toastProc = ToastWndProc;
        EnsureClassesRegistered(_pillProc, _toastProc);

        Win32Interop.GdipCreateFontFamilyFromName("Segoe UI", nint.Zero, out _fontFamily);
        if (_fontFamily == nint.Zero)
            Win32Interop.GdipCreateFontFamilyFromName("Arial", nint.Zero, out _fontFamily);

        _gpLogoBitmap = TryLoadLogoBitmap();

        nint hInst = Win32Interop.GetModuleHandleW(null);
        // Non-WS_EX_LAYERED popup so Windows 11 DWM Acrylic + rounded corners + drop shadow composite natively.
        _pillHwnd = Win32Interop.CreateWindowExW(
            Win32Interop.WS_EX_TOPMOST | Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_NOACTIVATE | Win32Interop.WS_EX_TRANSPARENT,
            PillClassName, "CrossBeam", Win32Interop.WS_POPUP,
            0, 0, 176, 128, nint.Zero, nint.Zero, hInst, nint.Zero);

        _hasNativeAcrylic = TryEnableWin11Acrylic(_pillHwnd);

        _toastHwnd = Win32Interop.CreateWindowExW(
            Win32Interop.WS_EX_TOPMOST | Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_LAYERED | Win32Interop.WS_EX_NOACTIVATE | Win32Interop.WS_EX_TRANSPARENT,
            ToastClassName, "CrossBeamToast", Win32Interop.WS_POPUP,
            0, 0, 300, 62, nint.Zero, nint.Zero, hInst, nint.Zero);
    }

    public bool IsExpanded => _stage == PillStage.Expanded;
    public bool IsVisible => _stage is PillStage.EdgeHandle or PillStage.Expanded;
    public WorkAreaRect CurrentPillRect => _stage == PillStage.Expanded ? _animToRect : _currentPillRect;

    public WorkAreaRect ComputeTargetPillRect(WorkAreaRect anchorRect, WorkAreaRect monitorRect, EdgeSide side, DeliveryMode mode, IReadOnlyList<BondedDevice> devices)
    {
        int w = side == EdgeSide.Top ? 248 : 176;
        int h = side == EdgeSide.Top
            ? (mode == DeliveryMode.AskEveryTime && devices.Count > 1 ? 106 : 90)
            : (mode == DeliveryMode.AskEveryTime && devices.Count > 1 ? 56 + devices.Count * 40 : 126);
        return MonitorEdgeLocator.ComputePillRect(monitorRect, anchorRect, side, w, h, marginPx: 14);
    }

    public void ShowEdgeHandle(WorkAreaRect anchorRect, WorkAreaRect monitorRect, EdgeSide side, DeliveryMode mode, IReadOnlyList<BondedDevice> devices, string hintText)
    {
        _devices = devices;
        _deliveryMode = mode;
        _currentHint = hintText;

        if (_stage == PillStage.Expanded || _stage == PillStage.EdgeHandle)
            return;

        _currentSide = side;
        _stage = PillStage.EdgeHandle;

        var target = ComputeHandleRect(monitorRect, anchorRect, side);
        var from = _currentPillRect.Width > 0 && _currentPillRect.Height > 0
            ? _currentPillRect
            : ComputeCollapsedSliver(target, side);

        StartAnimation(from, target, durationMs: 145);
        Win32Interop.ShowWindow(_pillHwnd, Win32Interop.SW_SHOWNOACTIVATE);
    }

    public void ExpandToPill(WorkAreaRect anchorRect, WorkAreaRect monitorRect, EdgeSide side, DeliveryMode mode, IReadOnlyList<BondedDevice> devices, string hintText)
    {
        _currentSide = side;
        _deliveryMode = mode;
        _devices = devices;
        _currentHint = hintText;
        _hoveredSlot = -1;

        var handleRect = ComputeHandleRect(monitorRect, anchorRect, side);
        var fromRect = _currentPillRect.Width > 0 && _currentPillRect.Height > 0
            ? _currentPillRect
            : ComputeCollapsedSliver(handleRect, side);

        _stage = PillStage.Expanded;

        var target = ComputeTargetPillRect(anchorRect, monitorRect, side, mode, devices);
        StartAnimation(fromRect, target, durationMs: 215);
        Win32Interop.ShowWindow(_pillHwnd, Win32Interop.SW_SHOWNOACTIVATE);
    }

    public void UpdateHover(Win32Interop.POINT screenPt, string hintText)
    {
        if (_deliveryMode != DeliveryMode.AskEveryTime || _devices.Count <= 1)
            return;

        int localX = screenPt.x - _currentPillRect.Left;
        int localY = screenPt.y - _currentPillRect.Top;

        int nextSlot = -1;
        foreach (var slot in _slotRects)
        {
            if (localX >= slot.Bounds.Left && localX <= slot.Bounds.Right &&
                localY >= slot.Bounds.Top && localY <= slot.Bounds.Bottom)
            {
                nextSlot = slot.SlotIndex;
                break;
            }
        }

        if (nextSlot != _hoveredSlot)
        {
            _hoveredSlot = nextSlot;
            RedrawPillNow();
        }
    }

    public IReadOnlyList<string> ResolveDropTargetIds(Win32Interop.POINT screenPt)
    {
        if (_devices.Count == 0)
            return [];

        if (_deliveryMode == DeliveryMode.AllDevices)
            return _devices.Select(d => d.Id).ToList();

        if (_deliveryMode == DeliveryMode.AskEveryTime && _devices.Count > 1)
        {
            UpdateHover(screenPt, _currentHint);
            if (_hoveredSlot >= 0 && _hoveredSlot < _slotRects.Count)
                return [_slotRects[_hoveredSlot].DeviceId];
        }

        var def = _devices.FirstOrDefault(d => d.IsDefault) ?? _devices[0];
        return [def.Id];
    }

    public void SmoothHide()
    {
        if (_stage == PillStage.Hidden || _stage == PillStage.Collapsing)
            return;

        if (_currentPillRect.Width <= 4 || _currentPillRect.Height <= 4)
        {
            Hide();
            return;
        }

        _stage = PillStage.Collapsing;
        var collapsed = ComputeCollapsedSliver(_currentPillRect, _currentSide);
        StartAnimation(_currentPillRect, collapsed, durationMs: 130);
    }

    public void Hide()
    {
        Win32Interop.KillTimer(_pillHwnd, AnimTimerId);
        Win32Interop.ShowWindow(_pillHwnd, Win32Interop.SW_HIDE);
        _stage = PillStage.Hidden;
        _hoveredSlot = -1;
        _currentPillRect = default;
    }

    public void ShowToast(string title, string subtitle)
    {
        var monitors = Win32Interop.GetMonitorWorkAreas();
        var primary = monitors[0];
        int w = 300, h = 62;
        int x = primary.Right - w - 16;
        int y = primary.Bottom - h - 16;

        RenderLayeredToast(_toastHwnd, x, y, w, h, g =>
        {
            if (_gpLogoBitmap != nint.Zero)
                Win32Interop.GdipDrawImageRectI(g, _gpLogoBitmap, 14, 19, 22, 22);
            else
            {
                Win32Interop.GdipCreateSolidFill(0xFF38BDF8, out nint dotBrush);
                Win32Interop.GdipFillEllipse(g, dotBrush, 18, 25, 10, 10);
                Win32Interop.GdipDeleteBrush(dotBrush);
            }

            DrawText(g, title, 12f, bold: true, 0xFFF8FAFC, new Win32Interop.RectF(46, 11, w - 58, 20), center: false);
            DrawText(g, subtitle, 10.5f, bold: false, 0xFF94A3B8, new Win32Interop.RectF(46, 31, w - 58, 20), center: false);
        });

        Win32Interop.ShowWindow(_toastHwnd, Win32Interop.SW_SHOWNOACTIVATE);
        Win32Interop.KillTimer(_toastHwnd, ToastTimerId);
        Win32Interop.SetTimer(_toastHwnd, ToastTimerId, 3000, nint.Zero);
    }

    private void StartAnimation(WorkAreaRect fromRect, WorkAreaRect toRect, double durationMs)
    {
        _animFromRect = fromRect;
        _animToRect = toRect;
        _animDurationMs = Math.Max(1.0, durationMs);
        _animStartTimestamp = Stopwatch.GetTimestamp();
        _currentPillRect = fromRect;
        _currentProgress = 0.0f;

        ApplyWindowGeometryAndRepaint();
        Win32Interop.KillTimer(_pillHwnd, AnimTimerId);
        Win32Interop.SetTimer(_pillHwnd, AnimTimerId, 10, nint.Zero);
    }

    private void ApplyWindowGeometryAndRepaint()
    {
        int w = Math.Max(6, _currentPillRect.Width);
        int h = Math.Max(6, _currentPillRect.Height);
        Win32Interop.SetWindowPos(
            _pillHwnd, Win32Interop.HWND_TOPMOST,
            _currentPillRect.Left, _currentPillRect.Top, w, h,
            Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_NOCOPYBITS);
        RedrawPillNow();
    }

    private void RedrawPillNow()
    {
        Win32Interop.InvalidateRect(_pillHwnd, nint.Zero, bErase: false);
        Win32Interop.UpdateWindow(_pillHwnd);
    }

    private static WorkAreaRect ComputeHandleRect(WorkAreaRect monitor, WorkAreaRect anchorRect, EdgeSide side)
    {
        if (side == EdgeSide.Top)
        {
            int w = 96, h = 12;
            int centerX = (anchorRect.Left + anchorRect.Right) / 2;
            int left = Math.Clamp(centerX - w / 2, monitor.Left + 10, Math.Max(monitor.Left + 10, monitor.Right - w - 10));
            return new WorkAreaRect(left, monitor.Top + 6, left + w, monitor.Top + 6 + h);
        }

        int hw = 12, hh = 96;
        int centerY = (anchorRect.Top + anchorRect.Bottom) / 2;
        int top = Math.Clamp(centerY - hh / 2, monitor.Top + 10, Math.Max(monitor.Top + 10, monitor.Bottom - hh - 10));
        int leftEdge = side == EdgeSide.Left ? monitor.Left + 6 : monitor.Right - hw - 6;
        return new WorkAreaRect(leftEdge, top, leftEdge + hw, top + hh);
    }

    private static WorkAreaRect ComputeCollapsedSliver(WorkAreaRect rect, EdgeSide side) =>
        side switch
        {
            EdgeSide.Top => new WorkAreaRect(rect.Left + rect.Width / 4, rect.Top, rect.Right - rect.Width / 4, rect.Top + 6),
            EdgeSide.Left => new WorkAreaRect(rect.Left, rect.Top + rect.Height / 4, rect.Left + 6, rect.Bottom - rect.Height / 4),
            _ => new WorkAreaRect(rect.Right - 6, rect.Top + rect.Height / 4, rect.Right, rect.Bottom - rect.Height / 4)
        };

    private void PaintPillToHdc(nint hdcDest, int w, int h)
    {
        nint screenDc = Win32Interop.GetDC(nint.Zero);
        nint memDc = Win32Interop.CreateCompatibleDC(screenDc);
        var bmi = new Win32Interop.BITMAPINFO
        {
            bmiHeader = new Win32Interop.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Win32Interop.BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h,
                biPlanes = 1,
                biBitCount = 32
            }
        };

        nint dib = Win32Interop.CreateDIBSection(memDc, ref bmi, 0, out _, nint.Zero, 0);
        nint old = Win32Interop.SelectObject(memDc, dib);

        Win32Interop.GdipCreateFromHDC(memDc, out nint g);
        Win32Interop.GdipSetSmoothingMode(g, 4);
        Win32Interop.GdipSetTextRenderingHint(g, 4);

        // Rich dark frosted tint (~82%) over native Win11 Acrylic blur so white & cyan text stay crystal clear over any app.
        uint tint = _hasNativeAcrylic ? 0xD0151A24u : 0xF4141821u;
        Win32Interop.GdipGraphicsClear(g, tint);

        // Subtle luminous edge hairline matching Win11 transient Acrylic flyouts
        Win32Interop.GdipCreatePen1(0x36FFFFFFu, 1f, 2, out nint rimPen);
        nint rimPath = Win32Interop.CreateRoundedPath(0.5f, 0.5f, Math.Max(2f, w - 1f), Math.Max(2f, h - 1f), 7f);
        Win32Interop.GdipDrawPath(g, rimPen, rimPath);
        Win32Interop.GdipDeletePath(rimPath);
        Win32Interop.GdipDeletePen(rimPen);

        if (_stage == PillStage.EdgeHandle || _stage == PillStage.Collapsing)
        {
            float alpha = _stage == PillStage.Collapsing ? (1f - _currentProgress) : Math.Clamp(_currentProgress * 1.4f, 0.35f, 1f);
            DrawSlimIndicator(g, w, h, alpha);
        }
        else if (_stage == PillStage.Expanded)
        {
            float contentAlpha = Math.Clamp((_currentProgress - 0.15f) / 0.65f, 0f, 1f);
            if (contentAlpha <= 0.04f || w < 105 || h < 54)
                DrawSlimIndicator(g, w, h, 1f - _currentProgress);
            else
                DrawExpandedContent(g, w, h, contentAlpha);
        }

        Win32Interop.GdipDeleteGraphics(g);
        Win32Interop.BitBlt(hdcDest, 0, 0, w, h, memDc, 0, 0, SRCCOPY);

        Win32Interop.SelectObject(memDc, old);
        Win32Interop.DeleteObject(dib);
        Win32Interop.DeleteDC(memDc);
        Win32Interop.ReleaseDC(nint.Zero, screenDc);
    }

    private void DrawSlimIndicator(nint g, int w, int h, float alpha)
    {
        uint col = MultiplyAlpha(0xFF38BDF8u, alpha);
        Win32Interop.GdipCreateSolidFill(col, out nint barBrush);
        nint bar = _currentSide == EdgeSide.Top
            ? Win32Interop.CreateRoundedPath(Math.Max(4f, w * 0.24f), Math.Max(2f, (h - 4f) / 2f), Math.Max(4f, w * 0.52f), Math.Min(4f, h - 4f), 2f)
            : Win32Interop.CreateRoundedPath(Math.Max(2f, (w - 4f) / 2f), Math.Max(4f, h * 0.24f), Math.Min(4f, w - 4f), Math.Max(4f, h * 0.52f), 2f);
        Win32Interop.GdipFillPath(g, barBrush, bar);
        Win32Interop.GdipDeletePath(bar);
        Win32Interop.GdipDeleteBrush(barBrush);
    }

    private void DrawExpandedContent(nint g, int w, int h, float alpha)
    {
        _slotRects.Clear();

        // Compact single header: CB logo + CrossBeam
        if (_gpLogoBitmap != nint.Zero)
            Win32Interop.GdipDrawImageRectI(g, _gpLogoBitmap, 14, 12, 18, 18);

        int titleX = _gpLogoBitmap != nint.Zero ? 38 : 14;
        DrawText(g, "CrossBeam", 12f, bold: true, MultiplyAlpha(0xFFF8FAFC, alpha), new Win32Interop.RectF(titleX, 11, w - titleX - 12, 20), center: false);

        if (_devices.Count == 0)
        {
            DrawActionTile(g, 12, 42, w - 24, h - 54, "Pair phone first", null, highlighted: false, alpha, amber: true);
            return;
        }

        if (_deliveryMode == DeliveryMode.AskEveryTime && _devices.Count > 1)
        {
            if (_currentSide == EdgeSide.Top)
            {
                int slotW = Math.Max(36, (w - 24 - (_devices.Count - 1) * 6) / _devices.Count);
                for (int i = 0; i < _devices.Count; i++)
                {
                    int sx = 12 + i * (slotW + 6);
                    int sy = 40;
                    int sh = Math.Max(24, h - 52);
                    DrawActionTile(g, sx, sy, slotW, sh, _devices[i].Name, null, i == _hoveredSlot, alpha, amber: false);
                    _slotRects.Add((i, new Win32Interop.RECT { Left = sx, Top = sy, Right = sx + slotW, Bottom = sy + sh }, _devices[i].Id));
                }
            }
            else
            {
                for (int i = 0; i < _devices.Count; i++)
                {
                    int sx = 12;
                    int sy = 42 + i * 40;
                    int sw = Math.Max(28, w - 24);
                    int sh = 34;
                    if (sy + sh > h - 8) break;
                    DrawActionTile(g, sx, sy, sw, sh, _devices[i].Name, null, i == _hoveredSlot, alpha, amber: false);
                    _slotRects.Add((i, new Win32Interop.RECT { Left = sx, Top = sy, Right = sx + sw, Bottom = sy + sh }, _devices[i].Id));
                }
            }
        }
        else
        {
            string target = _deliveryMode == DeliveryMode.AllDevices
                ? $"Drop to All ({_devices.Count})"
                : $"Drop to {(_devices.FirstOrDefault(d => d.IsDefault) ?? _devices[0]).Name}";

            DrawActionTile(g, 12, 42, Math.Max(28, w - 24), Math.Max(28, h - 54), target, _currentHint, highlighted: true, alpha, amber: false);
        }
    }

    private void DrawActionTile(nint g, int x, int y, int w, int h, string primary, string? tag, bool highlighted, float alpha, bool amber)
    {
        uint fill = amber ? 0x26F59E0Bu : (highlighted ? 0x380EA5E9u : 0x18FFFFFFu);
        uint border = amber ? 0x80F59E0Bu : (highlighted ? 0xB838BDF8u : 0x28FFFFFFu);

        nint path = Win32Interop.CreateRoundedPath(x, y, w, h, 8f);
        Win32Interop.GdipCreateSolidFill(MultiplyAlpha(fill, alpha), out nint brush);
        Win32Interop.GdipCreatePen1(MultiplyAlpha(border, alpha), 1.1f, 2, out nint pen);
        Win32Interop.GdipFillPath(g, brush, path);
        Win32Interop.GdipDrawPath(g, pen, path);
        Win32Interop.GdipDeletePen(pen);
        Win32Interop.GdipDeleteBrush(brush);
        Win32Interop.GdipDeletePath(path);

        if (string.IsNullOrEmpty(tag))
        {
            DrawText(g, primary, 11f, bold: highlighted, MultiplyAlpha(amber ? 0xFFFCD34Du : 0xFFFFFFFFu, alpha),
                new Win32Interop.RectF(x + 8, y + 4, Math.Max(10, w - 16), Math.Max(10, h - 8)), center: true);
        }
        else
        {
            float mid = y + h * 0.52f;
            DrawText(g, primary, 11.5f, bold: true, MultiplyAlpha(0xFFFFFFFFu, alpha),
                new Win32Interop.RectF(x + 8, y + 6, Math.Max(10, w - 16), Math.Max(14, mid - y - 2)), center: true);
            DrawText(g, tag, 10f, bold: false, MultiplyAlpha(0xFF7DD3FCu, alpha),
                new Win32Interop.RectF(x + 8, mid, Math.Max(10, w - 16), Math.Max(14, y + h - mid - 6)), center: true);
        }
    }

    private void DrawText(nint g, string text, float size, bool bold, uint argb, Win32Interop.RectF rect, bool center)
    {
        if (_fontFamily == nint.Zero) return;
        Win32Interop.GdipCreateFont(_fontFamily, size, bold ? 1 : 0, 2, out nint font);
        Win32Interop.GdipCreateStringFormat(0, 0, out nint fmt);
        Win32Interop.GdipSetStringFormatAlign(fmt, center ? 1 : 0);
        Win32Interop.GdipSetStringFormatLineAlign(fmt, 1);
        Win32Interop.GdipCreateSolidFill(argb, out nint brush);

        Win32Interop.GdipDrawString(g, text, text.Length, font, ref rect, fmt, brush);

        Win32Interop.GdipDeleteBrush(brush);
        Win32Interop.GdipDeleteStringFormat(fmt);
        Win32Interop.GdipDeleteFont(font);
    }

    private static uint MultiplyAlpha(uint argb, float factor)
    {
        uint a = (argb >> 24) & 0xFF;
        uint scaled = (uint)Math.Clamp((int)Math.Round(a * factor), 0, 255);
        return (scaled << 24) | (argb & 0x00FFFFFF);
    }

    private static bool TryEnableWin11Acrylic(nint hwnd)
    {
        try
        {
            int dark = 1;
            Win32Interop.DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));

            int round = 2; // DWMWCP_ROUND
            Win32Interop.DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));

            var m = new Win32Interop.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            Win32Interop.DwmExtendFrameIntoClientArea(hwnd, ref m);

            int acrylic = 3; // DWMSBT_TRANSIENTWINDOW
            return Win32Interop.DwmSetWindowAttribute(hwnd, 38, ref acrylic, sizeof(int)) == 0;
        }
        catch
        {
            return false;
        }
    }

    private static nint TryLoadLogoBitmap()
    {
        try
        {
            foreach (var file in new[] { "tray.ico", "app.ico" })
            {
                string icoPath = Path.Combine(AppContext.BaseDirectory, file);
                if (!File.Exists(icoPath)) continue;
                nint hIcon = Win32Interop.LoadImageW(nint.Zero, icoPath, Win32Interop.IMAGE_ICON, 32, 32, Win32Interop.LR_LOADFROMFILE);
                if (hIcon != nint.Zero)
                {
                    Win32Interop.GdipCreateBitmapFromHICON(hIcon, out nint gpBmp);
                    Win32Interop.DestroyIcon(hIcon);
                    if (gpBmp != nint.Zero)
                        return gpBmp;
                }
            }
        }
        catch { }
        return nint.Zero;
    }

    private static void RenderLayeredToast(nint hwnd, int dstX, int dstY, int w, int h, Action<nint> drawAction)
    {
        nint screenDc = Win32Interop.GetDC(nint.Zero);
        nint memDc = Win32Interop.CreateCompatibleDC(screenDc);
        var bmi = new Win32Interop.BITMAPINFO
        {
            bmiHeader = new Win32Interop.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Win32Interop.BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h,
                biPlanes = 1,
                biBitCount = 32
            }
        };

        nint dib = Win32Interop.CreateDIBSection(memDc, ref bmi, 0, out _, nint.Zero, 0);
        nint old = Win32Interop.SelectObject(memDc, dib);

        Win32Interop.GdipCreateFromHDC(memDc, out nint g);
        Win32Interop.GdipSetSmoothingMode(g, 4);
        Win32Interop.GdipSetTextRenderingHint(g, 4);
        Win32Interop.GdipGraphicsClear(g, 0x00000000);

        nint bgPath = Win32Interop.CreateRoundedPath(1f, 1f, w - 2f, h - 2f, 12f);
        Win32Interop.GdipCreateSolidFill(0xF0151A24, out nint bgBrush);
        Win32Interop.GdipCreatePen1(0x36FFFFFF, 1.1f, 2, out nint borderPen);
        Win32Interop.GdipFillPath(g, bgBrush, bgPath);
        Win32Interop.GdipDrawPath(g, borderPen, bgPath);
        Win32Interop.GdipDeletePen(borderPen);
        Win32Interop.GdipDeleteBrush(bgBrush);
        Win32Interop.GdipDeletePath(bgPath);

        drawAction(g);
        Win32Interop.GdipDeleteGraphics(g);

        var ptDst = new Win32Interop.POINT { x = dstX, y = dstY };
        var ptZero = new Win32Interop.POINT { x = 0, y = 0 };
        var size = new Win32Interop.SIZE { cx = w, cy = h };
        var blend = new Win32Interop.BLENDFUNCTION
        {
            BlendOp = Win32Interop.AC_SRC_OVER,
            SourceConstantAlpha = 255,
            AlphaFormat = Win32Interop.AC_SRC_ALPHA
        };
        Win32Interop.UpdateLayeredWindow(hwnd, screenDc, ref ptDst, ref size, memDc, ref ptZero, 0, ref blend, Win32Interop.ULW_ALPHA);

        Win32Interop.SelectObject(memDc, old);
        Win32Interop.DeleteObject(dib);
        Win32Interop.DeleteDC(memDc);
        Win32Interop.ReleaseDC(nint.Zero, screenDc);
    }

    private static void EnsureClassesRegistered(Win32Interop.WndProcDelegate pillProc, Win32Interop.WndProcDelegate toastProc)
    {
        if (_classesRegistered) return;
        nint hInst = Win32Interop.GetModuleHandleW(null);

        var wc1 = new Win32Interop.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.WNDCLASSEXW>(),
            lpfnWndProc = pillProc,
            hInstance = hInst,
            lpszClassName = PillClassName
        };
        Win32Interop.RegisterClassExW(ref wc1);

        var wc2 = new Win32Interop.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.WNDCLASSEXW>(),
            lpfnWndProc = toastProc,
            hInstance = hInst,
            lpszClassName = ToastClassName
        };
        Win32Interop.RegisterClassExW(ref wc2);
        _classesRegistered = true;
    }

    private nint PillWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == Win32Interop.WM_ERASEBKGND)
            return new nint(1);

        if (msg == Win32Interop.WM_PAINT)
        {
            Win32Interop.BeginPaint(hWnd, out var ps);
            int w = Math.Max(6, _currentPillRect.Width);
            int h = Math.Max(6, _currentPillRect.Height);
            PaintPillToHdc(ps.hdc, w, h);
            Win32Interop.EndPaint(hWnd, ref ps);
            return nint.Zero;
        }

        if (msg == Win32Interop.WM_TIMER && wParam == AnimTimerId)
        {
            double elapsedMs = (Stopwatch.GetTimestamp() - _animStartTimestamp) * 1000.0 / Stopwatch.Frequency;
            float t = Math.Clamp((float)(elapsedMs / _animDurationMs), 0f, 1f);
            float ease = 1f - (1f - t) * (1f - t) * (1f - t);
            _currentProgress = ease;

            int l = (int)Math.Round(_animFromRect.Left + (_animToRect.Left - _animFromRect.Left) * ease);
            int top = (int)Math.Round(_animFromRect.Top + (_animToRect.Top - _animFromRect.Top) * ease);
            int r = (int)Math.Round(_animFromRect.Right + (_animToRect.Right - _animFromRect.Right) * ease);
            int b = (int)Math.Round(_animFromRect.Bottom + (_animToRect.Bottom - _animFromRect.Bottom) * ease);
            _currentPillRect = new WorkAreaRect(l, top, Math.Max(l + 6, r), Math.Max(top + 6, b));

            ApplyWindowGeometryAndRepaint();

            if (t >= 1f)
            {
                _currentPillRect = _animToRect;
                _currentProgress = 1.0f;
                Win32Interop.KillTimer(hWnd, AnimTimerId);
                if (_stage == PillStage.Collapsing)
                {
                    Win32Interop.ShowWindow(hWnd, Win32Interop.SW_HIDE);
                    _stage = PillStage.Hidden;
                    _currentPillRect = default;
                }
                else
                {
                    ApplyWindowGeometryAndRepaint();
                }
            }
            return nint.Zero;
        }
        return Win32Interop.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private nint ToastWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == Win32Interop.WM_TIMER && wParam == ToastTimerId)
        {
            Win32Interop.KillTimer(hWnd, ToastTimerId);
            Win32Interop.ShowWindow(hWnd, Win32Interop.SW_HIDE);
            Win32Interop.TrimWorkingSet();
            return nint.Zero;
        }
        return Win32Interop.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        Win32Interop.KillTimer(_pillHwnd, AnimTimerId);
        Win32Interop.KillTimer(_toastHwnd, ToastTimerId);
        if (_gpLogoBitmap != nint.Zero) Win32Interop.GdipDisposeImage(_gpLogoBitmap);
        if (_fontFamily != nint.Zero) Win32Interop.GdipDeleteFontFamily(_fontFamily);
        if (_pillHwnd != nint.Zero) Win32Interop.DestroyWindow(_pillHwnd);
        if (_toastHwnd != nint.Zero) Win32Interop.DestroyWindow(_toastHwnd);
    }
}
