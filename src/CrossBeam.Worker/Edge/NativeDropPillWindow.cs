using System.Diagnostics;
using System.Runtime.InteropServices;
using CrossBeam.Core.Edge;
using CrossBeam.Core.Models;
using CrossBeam.Worker.Native;

namespace CrossBeam.Worker.Edge;

/// <summary>
/// Minimal Win11 frosted Mica-glass flush screen-edge dock tab &amp; drop drawer
/// with WS_EX_LAYERED | WS_EX_TRANSPARENT pass-through (zero mouse interception).
/// </summary>
internal sealed class NativeDropPillWindow : IDisposable
{
    private const string PillClassName = "CrossBeamDropPillWindow";
    private const nint AnimTimerId = 102;

    private enum PillStage
    {
        Hidden,
        EdgeHandle,
        Expanded,
        Collapsing
    }

    private static bool _classesRegistered;
    private readonly Win32Interop.WndProcDelegate _pillProc;
    private readonly nint _pillHwnd;
    private readonly nint _fontFamily;
    private readonly nint _gpLogoBitmap;

    private WorkAreaRect _currentPillRect;
    private WorkAreaRect _animFromRect;
    private WorkAreaRect _animToRect;
    private long _animStartTimestamp;
    private double _animDurationMs = 175;
    private float _currentProgress = 1.0f;
    private byte _windowAlpha = 255;
    private PillStage _stage = PillStage.Hidden;
    private string _currentHint = "Files";
    private EdgeSide _currentSide = EdgeSide.Right;
    private IReadOnlyList<BondedDevice> _devices = [];
    private DeliveryMode _deliveryMode = DeliveryMode.DefaultDevice;
    private int _hoveredSlot = -1;
    private bool _dropHoverActive;
    private double _dpiScale = 1.0;
    private readonly List<(int SlotIndex, Win32Interop.RECT Bounds, string DeviceId)> _slotRects = new();

    private int S(int dip) => Math.Max(1, (int)Math.Round(dip * _dpiScale));
    private float Sf(float dip) => Math.Max(1f, (float)(dip * _dpiScale));

    public NativeDropPillWindow()
    {
        _pillProc = PillWndProc;
        EnsureClassRegistered(_pillProc);

        Win32Interop.GdipCreateFontFamilyFromName("Segoe UI", nint.Zero, out _fontFamily);
        if (_fontFamily == nint.Zero)
            Win32Interop.GdipCreateFontFamilyFromName("Arial", nint.Zero, out _fontFamily);

        _gpLogoBitmap = TryLoadLogoBitmap();

        nint hInst = Win32Interop.GetModuleHandleW(null);
        // CRITICAL: WS_EX_LAYERED | WS_EX_TRANSPARENT guarantees 100% OS hit-test / pointer-lock / OLE drag pass-through!
        _pillHwnd = Win32Interop.CreateWindowExW(
            Win32Interop.WS_EX_TOPMOST | Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_LAYERED | Win32Interop.WS_EX_NOACTIVATE | Win32Interop.WS_EX_TRANSPARENT,
            PillClassName, "CrossBeamPill", Win32Interop.WS_POPUP,
            0, 0, 176, 124, nint.Zero, nint.Zero, hInst, nint.Zero);
    }

    public bool IsExpanded => _stage == PillStage.Expanded;
    public bool IsVisible => _stage is PillStage.EdgeHandle or PillStage.Expanded;
    public WorkAreaRect CurrentPillRect => _stage == PillStage.Expanded ? _animToRect : _currentPillRect;

    public WorkAreaRect ComputeHandleRect(WorkAreaRect monitorRect, WorkAreaRect anchorRect, EdgeSide side)
    {
        double scale = Win32Interop.GetMonitorDpiScale(monitorRect);
        int s18 = Math.Max(14, (int)Math.Round(18 * scale));
        int s84 = Math.Max(64, (int)Math.Round(84 * scale));
        int s94 = Math.Max(72, (int)Math.Round(94 * scale));
        int pad = Math.Max(8, (int)Math.Round(12 * scale));

        if (side == EdgeSide.Top)
        {
            int cx = (anchorRect.Left + anchorRect.Right) / 2;
            int left = Math.Clamp(cx - s94 / 2, monitorRect.Left + pad, Math.Max(monitorRect.Left + pad, monitorRect.Right - s94 - pad));
            return new WorkAreaRect(left, monitorRect.Top, left + s94, monitorRect.Top + s18);
        }

        int cy = (anchorRect.Top + anchorRect.Bottom) / 2;
        int top = Math.Clamp(cy - s84 / 2, monitorRect.Top + pad, Math.Max(monitorRect.Top + pad, monitorRect.Bottom - s84 - pad));
        return side == EdgeSide.Left
            ? new WorkAreaRect(monitorRect.Left, top, monitorRect.Left + s18, top + s84)
            : new WorkAreaRect(monitorRect.Right - s18, top, monitorRect.Right, top + s84);
    }

    public WorkAreaRect ComputeTargetPillRect(WorkAreaRect anchorRect, WorkAreaRect monitorRect, EdgeSide side, DeliveryMode mode, IReadOnlyList<BondedDevice> devices)
    {
        double scale = Win32Interop.GetMonitorDpiScale(monitorRect);
        int w = (int)Math.Round((side == EdgeSide.Top ? 248 : 176) * scale);
        int h = (int)Math.Round((side == EdgeSide.Top
            ? (mode == DeliveryMode.AskEveryTime && devices.Count > 1 ? 104 : 84)
            : (mode == DeliveryMode.AskEveryTime && devices.Count > 1 ? 54 + Math.Min(devices.Count, 3) * 40 : 124)) * scale);

        // Flush-docked directly onto the active screen edge (marginPx: 0 horizontally/top), clamped away from corners vertically.
        var raw = MonitorEdgeLocator.ComputePillRect(monitorRect, anchorRect, side, w, h, marginPx: 0);
        if (side != EdgeSide.Top)
        {
            int vPad = (int)Math.Round(10 * scale);
            int clampedTop = Math.Clamp(raw.Top, monitorRect.Top + vPad, Math.Max(monitorRect.Top + vPad, monitorRect.Bottom - vPad - h));
            return new WorkAreaRect(raw.Left, clampedTop, raw.Right, clampedTop + h);
        }
        else
        {
            int hPad = (int)Math.Round(12 * scale);
            int clampedLeft = Math.Clamp(raw.Left, monitorRect.Left + hPad, Math.Max(monitorRect.Left + hPad, monitorRect.Right - hPad - w));
            return new WorkAreaRect(clampedLeft, monitorRect.Top, clampedLeft + w, monitorRect.Top + h);
        }
    }

    public void SetDropHoverActive(bool active)
    {
        if (_dropHoverActive != active)
        {
            _dropHoverActive = active;
            if (_stage == PillStage.Expanded)
                RenderFrame();
        }
    }

    public void ShowEdgeHandle(WorkAreaRect anchorRect, WorkAreaRect monitorRect, EdgeSide side, DeliveryMode mode, IReadOnlyList<BondedDevice> devices, string hintText)
    {
        _dpiScale = Win32Interop.GetMonitorDpiScale(monitorRect);
        _devices = devices;
        _deliveryMode = mode;
        _currentHint = hintText;

        if (_stage == PillStage.Expanded || _stage == PillStage.EdgeHandle)
            return;

        _currentSide = side;
        _stage = PillStage.EdgeHandle;

        var target = ComputeHandleRect(monitorRect, anchorRect, side);
        var from = ComputeFlushSliver(target, side);

        StartAnimation(from, target, durationMs: 145);
        Win32Interop.ShowWindow(_pillHwnd, Win32Interop.SW_SHOWNOACTIVATE);
    }

    public void ExpandToPill(WorkAreaRect anchorRect, WorkAreaRect monitorRect, EdgeSide side, DeliveryMode mode, IReadOnlyList<BondedDevice> devices, string hintText)
    {
        _dpiScale = Win32Interop.GetMonitorDpiScale(monitorRect);
        _currentSide = side;
        _deliveryMode = mode;
        _devices = devices;
        _currentHint = hintText;
        _hoveredSlot = -1;

        var target = ComputeTargetPillRect(anchorRect, monitorRect, side, mode, devices);
        var fromRect = _currentPillRect.Width > 0 && _currentPillRect.Height > 0
            ? _currentPillRect
            : ComputeFlushSliver(target, side);

        _stage = PillStage.Expanded;
        StartAnimation(fromRect, target, durationMs: 195);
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
            RenderFrame();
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

        if (_currentPillRect.Width <= 2 || _currentPillRect.Height <= 2)
        {
            Hide();
            return;
        }

        _stage = PillStage.Collapsing;
        var collapsed = ComputeFlushSliver(_currentPillRect, _currentSide);
        StartAnimation(_currentPillRect, collapsed, durationMs: 125);
    }

    public void Hide()
    {
        Win32Interop.KillTimer(_pillHwnd, AnimTimerId);
        Win32Interop.ShowWindow(_pillHwnd, Win32Interop.SW_HIDE);
        _stage = PillStage.Hidden;
        _hoveredSlot = -1;
        _dropHoverActive = false;
        _currentPillRect = default;
    }

    private void StartAnimation(WorkAreaRect fromRect, WorkAreaRect toRect, double durationMs)
    {
        _animFromRect = fromRect;
        _animToRect = toRect;
        _animDurationMs = Math.Max(1.0, durationMs);
        _animStartTimestamp = Stopwatch.GetTimestamp();
        _currentPillRect = fromRect;
        _currentProgress = 0.0f;

        RenderFrame();
        Win32Interop.KillTimer(_pillHwnd, AnimTimerId);
        Win32Interop.SetTimer(_pillHwnd, AnimTimerId, 10, nint.Zero);
    }

    private static WorkAreaRect ComputeFlushSliver(WorkAreaRect rect, EdgeSide side) =>
        side switch
        {
            EdgeSide.Top => new WorkAreaRect(rect.Left, rect.Top, rect.Right, rect.Top + 2),
            EdgeSide.Left => new WorkAreaRect(rect.Left, rect.Top, rect.Left + 2, rect.Bottom),
            _ => new WorkAreaRect(rect.Right - 2, rect.Top, rect.Right, rect.Bottom)
        };

    private void RenderFrame()
    {
        int w = Math.Max(2, _currentPillRect.Width);
        int h = Math.Max(2, _currentPillRect.Height);

        if (_stage == PillStage.EdgeHandle)
            _windowAlpha = (byte)Math.Round(135 + 120 * Math.Clamp(_currentProgress * 1.4f, 0f, 1f));
        else if (_stage == PillStage.Collapsing)
            _windowAlpha = (byte)Math.Round(255 * (1f - _currentProgress));
        else
            _windowAlpha = 255;

        float radius = _stage == PillStage.Expanded && w >= S(72) && h >= S(48)
            ? Sf(14f)
            : Math.Min(Sf(9f), Math.Min(w, h) * 0.55f);

        uint fillColor = _stage == PillStage.EdgeHandle || _stage == PillStage.Collapsing
            ? 0xEA252F44u
            : (_dropHoverActive ? 0xF4161C30u : 0xEE111623u);

        uint rimColor = _stage == PillStage.Expanded
            ? (_dropHoverActive ? 0xE06C68FFu : 0x52FFFFFFu)
            : 0x68FFFFFFu;

        RenderLayeredDock(_pillHwnd, _currentPillRect.Left, _currentPillRect.Top, w, h, _currentSide, _windowAlpha, radius, Sf(1.15f), fillColor, rimColor, g =>
        {
            if (_stage == PillStage.EdgeHandle || _stage == PillStage.Collapsing)
            {
                DrawSnapHandleGrip(g, w, h, 1.0f);
            }
            else if (_stage == PillStage.Expanded)
            {
                float contentAlpha = Math.Clamp((_currentProgress - 0.14f) / 0.65f, 0f, 1f);
                if (contentAlpha <= 0.04f || w < S(90) || h < S(48))
                    DrawSnapHandleGrip(g, w, h, 1f - _currentProgress);
                else
                    DrawExpandedDrawer(g, w, h, contentAlpha);
            }
        });
    }

    private void DrawSnapHandleGrip(nint g, int w, int h, float alpha)
    {
        if (w < 6 || h < 6) return;
        // Subtle Win11-style frosted inner pill grip line inside the docked tab
        uint col = MultiplyAlpha(0xCCE6EEFAu, alpha);
        Win32Interop.GdipCreateSolidFill(col, out nint barBrush);

        nint grip;
        if (_currentSide == EdgeSide.Top)
        {
            float gw = Math.Max(Sf(16f), Math.Min(Sf(32f), w * 0.36f));
            float gh = Math.Min(Sf(3.5f), Math.Max(2f, h * 0.24f));
            grip = Win32Interop.CreateRoundedPath((w - gw) / 2f, (h - gh) / 2f, gw, gh, gh / 2f);
        }
        else
        {
            float gw = Math.Min(Sf(3.5f), Math.Max(2f, w * 0.24f));
            float gh = Math.Max(Sf(16f), Math.Min(Sf(30f), h * 0.38f));
            grip = Win32Interop.CreateRoundedPath((w - gw) / 2f, (h - gh) / 2f, gw, gh, gw / 2f);
        }

        Win32Interop.GdipFillPath(g, barBrush, grip);
        Win32Interop.GdipDeletePath(grip);
        Win32Interop.GdipDeleteBrush(barBrush);
    }

    private void DrawExpandedDrawer(nint g, int w, int h, float alpha)
    {
        _slotRects.Clear();

        int padX = S(14);
        int iconSize = S(17);
        int topY = _currentSide == EdgeSide.Top ? S(11) : S(13);

        if (_gpLogoBitmap != nint.Zero)
            Win32Interop.GdipDrawImageRectI(g, _gpLogoBitmap, padX, topY, iconSize, iconSize);

        int titleX = _gpLogoBitmap != nint.Zero ? padX + iconSize + S(7) : padX;
        DrawText(g, "CrossBeam", 11.5f, bold: true, MultiplyAlpha(0xFF94A3B8u, alpha),
            new Win32Interop.RectF(titleX, topY - Sf(1f), w - titleX - padX, Sf(19f)), center: false);

        if (_devices.Count == 0)
        {
            DrawCenteredLabel(g, padX, S(40), w - padX * 2, h - S(52), "Pair phone first", 12.5f, 0xFFFCD34Du, alpha);
            return;
        }

        if (_deliveryMode == DeliveryMode.AskEveryTime && _devices.Count > 1)
        {
            int count = Math.Min(_devices.Count, 3);
            if (_currentSide == EdgeSide.Top)
            {
                int gap = S(6);
                int slotW = Math.Max(S(36), (w - padX * 2 - (count - 1) * gap) / count);
                for (int i = 0; i < count; i++)
                {
                    int sx = padX + i * (slotW + gap);
                    int sy = S(36);
                    int sh = Math.Max(S(26), h - S(46));
                    DrawMultiDeviceSlot(g, sx, sy, slotW, sh, _devices[i].Name, i == _hoveredSlot, alpha);
                    _slotRects.Add((i, new Win32Interop.RECT { Left = sx, Top = sy, Right = sx + slotW, Bottom = sy + sh }, _devices[i].Id));
                }
            }
            else
            {
                for (int i = 0; i < count; i++)
                {
                    int sx = padX;
                    int sy = S(40) + i * S(40);
                    int sw = Math.Max(S(32), w - padX * 2);
                    int sh = S(34);
                    if (sy + sh > h - S(8)) break;
                    DrawMultiDeviceSlot(g, sx, sy, sw, sh, _devices[i].Name, i == _hoveredSlot, alpha);
                    _slotRects.Add((i, new Win32Interop.RECT { Left = sx, Top = sy, Right = sx + sw, Bottom = sy + sh }, _devices[i].Id));
                }
            }
            return;
        }

        string target = _deliveryMode == DeliveryMode.AllDevices
            ? $"Drop to All ({_devices.Count})"
            : $"Drop to {(_devices.FirstOrDefault(d => d.IsDefault) ?? _devices[0]).Name}";

        if (_currentSide == EdgeSide.Top)
        {
            int chipW = Math.Min(S(96), w / 3);
            DrawText(g, target, 13.5f, bold: true, MultiplyAlpha(0xFFF8FAFCu, alpha),
                new Win32Interop.RectF(padX, S(38), w - padX * 2 - chipW - S(8), S(28)), center: false);
            DrawPayloadChip(g, w - padX - chipW, S(40), chipW, S(24), _currentHint, _dropHoverActive, alpha);
        }
        else
        {
            DrawText(g, target, 14f, bold: true, MultiplyAlpha(0xFFF8FAFCu, alpha),
                new Win32Interop.RectF(padX, S(42), w - padX * 2, S(28)), center: true);

            int chipW = Math.Max(S(80), w - padX * 2 - S(12));
            string chipText = _dropHoverActive ? $"Release · {_currentHint}" : _currentHint;
            DrawPayloadChip(g, (w - chipW) / 2, S(78), chipW, S(28), chipText, _dropHoverActive, alpha);
        }
    }

    private void DrawMultiDeviceSlot(nint g, int x, int y, int w, int h, string name, bool hovered, float alpha)
    {
        uint fill = hovered ? 0x486C68FFu : 0x1AFFFFFFu;
        uint border = hovered ? 0xDE8B87FFu : 0x32FFFFFFu;

        nint path = Win32Interop.CreateRoundedPath(x, y, w, h, Sf(9f));
        Win32Interop.GdipCreateSolidFill(MultiplyAlpha(fill, alpha), out nint brush);
        Win32Interop.GdipCreatePen1(MultiplyAlpha(border, alpha), Sf(1.1f), 2, out nint pen);
        Win32Interop.GdipFillPath(g, brush, path);
        Win32Interop.GdipDrawPath(g, pen, path);
        Win32Interop.GdipDeletePen(pen);
        Win32Interop.GdipDeleteBrush(brush);
        Win32Interop.GdipDeletePath(path);

        DrawText(g, name, 12f, bold: hovered, MultiplyAlpha(0xFFF8FAFCu, alpha),
            new Win32Interop.RectF(x + S(8), y + S(2), Math.Max(10, w - S(16)), Math.Max(10, h - S(4))), center: true);
    }

    private void DrawPayloadChip(nint g, int x, int y, int w, int h, string text, bool highlighted, float alpha)
    {
        uint fill = highlighted ? 0x466C68FFu : 0x226C68FFu;
        uint border = highlighted ? 0xCD8B87FFu : 0x5A6C68FFu;

        nint path = Win32Interop.CreateRoundedPath(x, y, w, h, h / 2f);
        Win32Interop.GdipCreateSolidFill(MultiplyAlpha(fill, alpha), out nint brush);
        Win32Interop.GdipCreatePen1(MultiplyAlpha(border, alpha), Sf(1f), 2, out nint pen);
        Win32Interop.GdipFillPath(g, brush, path);
        Win32Interop.GdipDrawPath(g, pen, path);
        Win32Interop.GdipDeletePen(pen);
        Win32Interop.GdipDeleteBrush(brush);
        Win32Interop.GdipDeletePath(path);

        DrawText(g, text, 11.5f, bold: highlighted, MultiplyAlpha(highlighted ? 0xFFFFFFFFu : 0xFFC7D2FEu, alpha),
            new Win32Interop.RectF(x + S(6), y, Math.Max(8, w - S(12)), h), center: true);
    }

    private void DrawCenteredLabel(nint g, int x, int y, int w, int h, string text, float dipSize, uint color, float alpha)
    {
        DrawText(g, text, dipSize, bold: true, MultiplyAlpha(color, alpha),
            new Win32Interop.RectF(x, y, w, h), center: true);
    }

    private void DrawText(nint g, string text, float dipSize, bool bold, uint argb, Win32Interop.RectF rect, bool center)
    {
        if (_fontFamily == nint.Zero) return;
        Win32Interop.GdipCreateFont(_fontFamily, Sf(dipSize), bold ? 1 : 0, 2, out nint font);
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

    private static nint TryLoadLogoBitmap()
    {
        try
        {
            foreach (var file in new[] { "tray.ico", "app.ico" })
            {
                string icoPath = Path.Combine(AppContext.BaseDirectory, file);
                if (!File.Exists(icoPath)) continue;
                nint hIcon = Win32Interop.LoadImageW(nint.Zero, icoPath, Win32Interop.IMAGE_ICON, 48, 48, Win32Interop.LR_LOADFROMFILE);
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

    private static void RenderLayeredDock(
        nint hwnd, int dstX, int dstY, int w, int h, EdgeSide side,
        byte windowAlpha, float radius, float strokePx, uint fillArgb, uint rimArgb,
        Action<nint> drawAction)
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
        Win32Interop.GdipSetTextRenderingHint(g, 3 /* AntiAliasGridFit */);
        Win32Interop.GdipSetPixelOffsetMode(g, 4 /* HighQuality */);
        Win32Interop.GdipSetInterpolationMode(g, 7 /* HighQualityBicubic */);
        Win32Interop.GdipGraphicsClear(g, 0x00000000);

        float rTL = side switch { EdgeSide.Top => 0f, EdgeSide.Left => 0f, _ => radius };
        float rTR = side switch { EdgeSide.Top => 0f, EdgeSide.Left => radius, _ => 0f };
        float rBR = side switch { EdgeSide.Top => radius, EdgeSide.Left => radius, _ => 0f };
        float rBL = side switch { EdgeSide.Top => radius, EdgeSide.Left => 0f, _ => radius };

        // Extend 0.75px past the screen-touching edge so its stroke stays off-screen while inner borders remain razor sharp.
        (float bx, float by, float bw, float bh) = side switch
        {
            EdgeSide.Top => (0.75f, -0.75f, w - 1.5f, (float)h),
            EdgeSide.Left => (-0.75f, 0.75f, (float)w, h - 1.5f),
            _ => (0.75f, 0.75f, (float)w, h - 1.5f)
        };

        nint bgPath = Win32Interop.CreateSelectiveRoundedPath(bx, by, Math.Max(2f, bw), Math.Max(2f, bh), rTL, rTR, rBR, rBL);
        Win32Interop.GdipCreateSolidFill(fillArgb, out nint bgBrush);
        Win32Interop.GdipCreatePen1(rimArgb, strokePx, 2, out nint borderPen);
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
            SourceConstantAlpha = windowAlpha,
            AlphaFormat = Win32Interop.AC_SRC_ALPHA
        };
        Win32Interop.UpdateLayeredWindow(hwnd, screenDc, ref ptDst, ref size, memDc, ref ptZero, 0, ref blend, Win32Interop.ULW_ALPHA);

        Win32Interop.SelectObject(memDc, old);
        Win32Interop.DeleteObject(dib);
        Win32Interop.DeleteDC(memDc);
        Win32Interop.ReleaseDC(nint.Zero, screenDc);
    }

    private static void EnsureClassRegistered(Win32Interop.WndProcDelegate pillProc)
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
        _classesRegistered = true;
    }

    private nint PillWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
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
            _currentPillRect = new WorkAreaRect(l, top, Math.Max(l + 2, r), Math.Max(top + 2, b));

            RenderFrame();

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
                    RenderFrame();
                }
            }
            return nint.Zero;
        }
        return Win32Interop.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        Win32Interop.KillTimer(_pillHwnd, AnimTimerId);
        if (_gpLogoBitmap != nint.Zero) Win32Interop.GdipDisposeImage(_gpLogoBitmap);
        if (_fontFamily != nint.Zero) Win32Interop.GdipDeleteFontFamily(_fontFamily);
        if (_pillHwnd != nint.Zero) Win32Interop.DestroyWindow(_pillHwnd);
    }
}
