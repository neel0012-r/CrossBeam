using System.Diagnostics;
using System.Runtime.InteropServices;
using CrossBeam.Core.Edge;
using CrossBeam.Core.Models;
using CrossBeam.Worker.Native;

namespace CrossBeam.Worker.Edge;

/// <summary>
/// Compact, crystal-clear Liquid Glass flush screen-edge tab &amp; drop capsule.
/// Uses WDA_EXCLUDEFROMCAPTURE for real-time live desktop refraction behind the glass,
/// pure neutral monochrome glass (no purple tint), crisp rounded typography, and
/// silky critically-damped 60fps+ animation active strictly during drags (0% idle CPU).
/// </summary>
internal sealed class NativeDropPillWindow : IDisposable
{
    private const string PillClassName = "CrossBeamDropPillWindow";
    private const nint AnimTimerId = 102;
    private const nint BackdropTimerId = 103;
    private const int ShadowPadDip = 10;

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
    private readonly LiquidGlassRenderer _glass = new();

    private WorkAreaRect _currentPillRect;
    private WorkAreaRect _animFromRect;
    private WorkAreaRect _animToRect;
    private WorkAreaRect _lastMonitorRect;
    private WorkAreaRect _backdropRect;
    private long _animStartTimestamp;
    private double _animDurationMs = 200;
    private float _currentProgress = 1.0f;
    private byte _windowAlpha = 255;
    private bool _highResTimerActive;
    private bool _backdropTimerActive;
    private bool _collapsingFromExpanded;
    private float _fixedCollapseRadius;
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

        foreach (var famName in new[] { "Segoe UI Variable Display", "Segoe UI Variable Text", "Segoe UI" })
        {
            Win32Interop.GdipCreateFontFamilyFromName(famName, nint.Zero, out _fontFamily);
            if (_fontFamily != nint.Zero) break;
        }

        _gpLogoBitmap = TryLoadLogoBitmap();

        nint hInst = Win32Interop.GetModuleHandleW(null);
        _pillHwnd = Win32Interop.CreateWindowExW(
            Win32Interop.WS_EX_TOPMOST | Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_LAYERED | Win32Interop.WS_EX_NOACTIVATE | Win32Interop.WS_EX_TRANSPARENT,
            PillClassName, "CrossBeamPill", Win32Interop.WS_POPUP,
            0, 0, 164, 86, nint.Zero, nint.Zero, hInst, nint.Zero);

        // Exclude this window from screen capture so live BitBlt always refracts what is truly BEHIND the glass
        if (_pillHwnd != nint.Zero)
            Win32Interop.SetWindowDisplayAffinity(_pillHwnd, Win32Interop.WDA_EXCLUDEFROMCAPTURE);
    }

    internal nint WindowHandle => _pillHwnd;

    public bool IsExpanded => _stage == PillStage.Expanded;
    public bool IsVisible => _stage is PillStage.EdgeHandle or PillStage.Expanded;
    public WorkAreaRect CurrentPillRect => _stage == PillStage.Expanded ? _animToRect : _currentPillRect;

    public WorkAreaRect ComputeHandleRect(WorkAreaRect monitorRect, WorkAreaRect anchorRect, EdgeSide side)
    {
        double scale = Win32Interop.GetMonitorDpiScale(monitorRect);
        int thick = Math.Max(8, (int)Math.Round(10 * scale));
        int lenV = Math.Max(46, (int)Math.Round(56 * scale));
        int lenH = Math.Max(56, (int)Math.Round(68 * scale));
        int pad = Math.Max(8, (int)Math.Round(12 * scale));

        if (side == EdgeSide.Top)
        {
            int cx = (anchorRect.Left + anchorRect.Right) / 2;
            int left = Math.Clamp(cx - lenH / 2, monitorRect.Left + pad, Math.Max(monitorRect.Left + pad, monitorRect.Right - lenH - pad));
            return new WorkAreaRect(left, monitorRect.Top, left + lenH, monitorRect.Top + thick);
        }

        int cy = (anchorRect.Top + anchorRect.Bottom) / 2;
        int top = Math.Clamp(cy - lenV / 2, monitorRect.Top + pad, Math.Max(monitorRect.Top + pad, monitorRect.Bottom - lenV - pad));
        return side == EdgeSide.Left
            ? new WorkAreaRect(monitorRect.Left, top, monitorRect.Left + thick, top + lenV)
            : new WorkAreaRect(monitorRect.Right - thick, top, monitorRect.Right, top + lenV);
    }

    public WorkAreaRect ComputeTargetPillRect(WorkAreaRect anchorRect, WorkAreaRect monitorRect, EdgeSide side, DeliveryMode mode, IReadOnlyList<BondedDevice> devices)
    {
        double scale = Win32Interop.GetMonitorDpiScale(monitorRect);
        bool multi = mode == DeliveryMode.AskEveryTime && devices.Count > 1;
        int devCount = Math.Min(devices.Count, 3);
        int w = (int)Math.Round((side == EdgeSide.Top ? 220 : 164) * scale);
        int h = (int)Math.Round((side == EdgeSide.Top
            ? (multi ? 82 : 64)
            : (multi ? 42 + devCount * 34 : 86)) * scale);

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
        _lastMonitorRect = monitorRect;
        _devices = devices;
        _deliveryMode = mode;
        _currentHint = hintText;

        if (_stage == PillStage.Expanded || _stage == PillStage.EdgeHandle)
            return;

        _currentSide = side;
        _stage = PillStage.EdgeHandle;

        var target = ComputeHandleRect(monitorRect, anchorRect, side);
        var expandTarget = ComputeTargetPillRect(anchorRect, monitorRect, side, mode, devices);
        UpdateBackdropRegion(expandTarget, target, force: true);
        EnsureBackdropTimer();

        var from = ComputeOffscreenSlideRect(target, side);
        StartAnimation(from, target, durationMs: 170);
        Win32Interop.ShowWindow(_pillHwnd, Win32Interop.SW_SHOWNOACTIVATE);
    }

    public void ExpandToPill(WorkAreaRect anchorRect, WorkAreaRect monitorRect, EdgeSide side, DeliveryMode mode, IReadOnlyList<BondedDevice> devices, string hintText)
    {
        _dpiScale = Win32Interop.GetMonitorDpiScale(monitorRect);
        _lastMonitorRect = monitorRect;
        _currentSide = side;
        _deliveryMode = mode;
        _devices = devices;
        _currentHint = hintText;
        _hoveredSlot = -1;

        var target = ComputeTargetPillRect(anchorRect, monitorRect, side, mode, devices);
        UpdateBackdropRegion(target, target, force: !_glass.HasBackdrop);
        EnsureBackdropTimer();

        var fromRect = _stage == PillStage.EdgeHandle && _currentPillRect.Width > 0 && _currentPillRect.Height > 0
            ? _currentPillRect
            : ComputeOffscreenSlideRect(target, side);

        _collapsingFromExpanded = false;
        _stage = PillStage.Expanded;
        StartAnimation(fromRect, target, durationMs: 220);
        Win32Interop.ShowWindow(_pillHwnd, Win32Interop.SW_SHOWNOACTIVATE);
    }

    private void UpdateBackdropRegion(WorkAreaRect primary, WorkAreaRect secondary, bool force)
    {
        int pad = S(22);
        int l = Math.Min(primary.Left, secondary.Left) - pad;
        int t = Math.Min(primary.Top, secondary.Top) - pad;
        int r = Math.Max(primary.Right, secondary.Right) + pad;
        int b = Math.Max(primary.Bottom, secondary.Bottom) + pad;
        if (_lastMonitorRect.Width > 0 && _lastMonitorRect.Height > 0)
        {
            l = Math.Max(_lastMonitorRect.Left, l);
            t = Math.Max(_lastMonitorRect.Top, t);
            r = Math.Min(_lastMonitorRect.Right, r);
            b = Math.Min(_lastMonitorRect.Bottom, b);
        }
        _backdropRect = new WorkAreaRect(l, t, Math.Max(l + 16, r), Math.Max(t + 16, b));
        _glass.CaptureBackdrop(_backdropRect.Left, _backdropRect.Top, _backdropRect.Width, _backdropRect.Height, blurRadius: Math.Max(3, S(4)), force: force);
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

        StopBackdropTimer();
        if (_currentPillRect.Width <= 2 || _currentPillRect.Height <= 2)
        {
            Hide();
            return;
        }

        // Preserve exact capsule dimensions & corner radius while sliding off-screen — NEVER squish into an oval!
        _collapsingFromExpanded = _stage == PillStage.Expanded;
        _fixedCollapseRadius = _collapsingFromExpanded && _currentPillRect.Width >= S(64) && _currentPillRect.Height >= S(42)
            ? Sf(22f)
            : Math.Min(_currentPillRect.Width, _currentPillRect.Height) * 0.50f;
        _stage = PillStage.Collapsing;

        var slideOut = ComputeOffscreenSlideRect(_currentPillRect, _currentSide);
        StartAnimation(_currentPillRect, slideOut, durationMs: 175);
    }

    public void Hide()
    {
        StopAnimTimer();
        StopBackdropTimer();
        Win32Interop.ShowWindow(_pillHwnd, Win32Interop.SW_HIDE);
        _stage = PillStage.Hidden;
        _hoveredSlot = -1;
        _dropHoverActive = false;
        _currentPillRect = default;
        _glass.ClearBackdrop();
    }

    private void StartAnimation(WorkAreaRect fromRect, WorkAreaRect toRect, double durationMs)
    {
        _animFromRect = fromRect;
        _animToRect = toRect;
        _animDurationMs = Math.Max(1.0, durationMs);
        _animStartTimestamp = Stopwatch.GetTimestamp();
        _currentPillRect = fromRect;
        _currentProgress = 0.0f;

        if (!_highResTimerActive)
        {
            Win32Interop.timeBeginPeriod(1);
            _highResTimerActive = true;
        }

        RenderFrame();
        Win32Interop.KillTimer(_pillHwnd, AnimTimerId);
        Win32Interop.SetTimer(_pillHwnd, AnimTimerId, 10, nint.Zero);
    }

    private void StopAnimTimer()
    {
        Win32Interop.KillTimer(_pillHwnd, AnimTimerId);
        if (_highResTimerActive)
        {
            Win32Interop.timeEndPeriod(1);
            _highResTimerActive = false;
        }
    }

    private void EnsureBackdropTimer()
    {
        if (_backdropTimerActive) return;
        _backdropTimerActive = true;
        Win32Interop.SetTimer(_pillHwnd, BackdropTimerId, 33, nint.Zero);
    }

    private void StopBackdropTimer()
    {
        if (!_backdropTimerActive) return;
        _backdropTimerActive = false;
        Win32Interop.KillTimer(_pillHwnd, BackdropTimerId);
    }

    private static WorkAreaRect ComputeOffscreenSlideRect(WorkAreaRect rect, EdgeSide side) =>
        side switch
        {
            EdgeSide.Top => new WorkAreaRect(rect.Left, rect.Top - rect.Height, rect.Right, rect.Top),
            EdgeSide.Left => new WorkAreaRect(rect.Left - rect.Width, rect.Top, rect.Left, rect.Bottom),
            _ => new WorkAreaRect(rect.Right, rect.Top, rect.Right + rect.Width, rect.Bottom)
        };

    private static WorkAreaRect ComputeFlushSliver(WorkAreaRect rect, EdgeSide side) =>
        side switch
        {
            EdgeSide.Top => new WorkAreaRect(rect.Left, rect.Top, rect.Right, rect.Top + 2),
            EdgeSide.Left => new WorkAreaRect(rect.Left, rect.Top, rect.Left + 2, rect.Bottom),
            _ => new WorkAreaRect(rect.Right - 2, rect.Top, rect.Right, rect.Bottom)
        };

    private void RenderFrame()
    {
        int cw = Math.Max(2, _currentPillRect.Width);
        int ch = Math.Max(2, _currentPillRect.Height);

        if (_stage == PillStage.EdgeHandle)
            _windowAlpha = (byte)Math.Round(Math.Clamp(95 + 160 * _currentProgress, 0, 255));
        else if (_stage == PillStage.Expanded)
            _windowAlpha = (byte)Math.Round(Math.Clamp(135 + 120 * _currentProgress, 0, 255));
        else if (_stage == PillStage.Collapsing)
            _windowAlpha = (byte)Math.Round(Math.Clamp(255 * (1f - _currentProgress * _currentProgress), 0, 255));
        else
            _windowAlpha = 255;

        int pad = S(ShadowPadDip);
        int padL = _currentSide == EdgeSide.Left ? 0 : pad;
        int padR = _currentSide == EdgeSide.Right ? 0 : pad;
        int padT = _currentSide == EdgeSide.Top ? 0 : pad;
        int padB = pad;

        int dstX = _currentPillRect.Left - padL;
        int dstY = _currentPillRect.Top - padT;
        int winW = cw + padL + padR;
        int winH = ch + padT + padB;

        bool renderAsExpanded = _stage == PillStage.Expanded || (_stage == PillStage.Collapsing && _collapsingFromExpanded);
        float radius = _stage == PillStage.Collapsing
            ? _fixedCollapseRadius
            : (renderAsExpanded && cw >= S(48) && ch >= S(42) ? Sf(22f) : Math.Min(cw, ch) * 0.50f);

        RenderOpticalLayeredWindow(
            _pillHwnd, dstX, dstY, winW, winH,
            padL, padT, cw, ch,
            _currentSide, _windowAlpha, radius,
            isExpanded: renderAsExpanded,
            hoverHighlight: _dropHoverActive && _stage == PillStage.Expanded,
            g =>
            {
                if (_stage == PillStage.EdgeHandle)
                {
                    DrawMinimalHandleGrip(g, padL, padT, cw, ch);
                }
                else if (_stage == PillStage.Collapsing)
                {
                    if (_collapsingFromExpanded)
                    {
                        float fade = Math.Clamp(1f - _currentProgress * 1.15f, 0f, 1f);
                        if (fade > 0.03f)
                            DrawMinimalContent(g, padL, padT, cw, ch, fade);
                    }
                    else
                    {
                        DrawMinimalHandleGrip(g, padL, padT, cw, ch);
                    }
                }
                else if (_stage == PillStage.Expanded)
                {
                    float contentAlpha = Math.Clamp((_currentProgress - 0.25f) / 0.55f, 0f, 1f);
                    if (contentAlpha > 0.03f)
                        DrawMinimalContent(g, padL, padT, cw, ch, contentAlpha);
                }
            });
    }

    private void DrawMinimalHandleGrip(nint g, int ox, int oy, int w, int h)
    {
        if (w < 6 || h < 6) return;
        bool lightBg = _glass.IsLightBackdrop;
        uint col = lightBg ? 0x990F172Au : 0xCCFFFFFFu;
        Win32Interop.GdipCreateSolidFill(col, out nint barBrush);

        nint grip;
        if (_currentSide == EdgeSide.Top)
        {
            float gw = Math.Max(Sf(16f), Math.Min(Sf(26f), w * 0.42f));
            float gh = Sf(2.5f);
            grip = Win32Interop.CreateRoundedPath(ox + (w - gw) / 2f, oy + (h - gh) / 2f, gw, gh, gh / 2f);
        }
        else
        {
            float gw = Sf(2.5f);
            float gh = Math.Max(Sf(16f), Math.Min(Sf(24f), h * 0.44f));
            grip = Win32Interop.CreateRoundedPath(ox + (w - gw) / 2f, oy + (h - gh) / 2f, gw, gh, gw / 2f);
        }

        Win32Interop.GdipFillPath(g, barBrush, grip);
        Win32Interop.GdipDeletePath(grip);
        Win32Interop.GdipDeleteBrush(barBrush);
    }

    private void DrawMinimalContent(nint g, int ox, int oy, int w, int h, float alpha)
    {
        _slotRects.Clear();

        // Neutral adaptive ink (dark glass = crisp white ink, light glass = deep slate ink)
        bool lightText = !_glass.IsLightBackdrop;
        uint fgPrimary = lightText ? 0xFFFFFFFFu : 0xFF0F172Au;
        uint fgMuted = lightText ? 0xD8F1F5F9u : 0xC8334155u;

        int padX = S(14);
        int iconSz = S(15);

        if (_devices.Count == 0)
        {
            DrawCrispText(g, "No phone paired", 12f, bold: true, MultiplyAlpha(fgPrimary, alpha),
                new Win32Interop.RectF(ox + padX, oy + S(10), w - padX * 2, h - S(20)), center: true, lightText);
            return;
        }

        if (_deliveryMode == DeliveryMode.AskEveryTime && _devices.Count > 1)
        {
            int count = Math.Min(_devices.Count, 3);
            DrawCrispText(g, "Send to", 10.5f, bold: true, MultiplyAlpha(fgMuted, alpha),
                new Win32Interop.RectF(ox + padX, oy + S(10), w - padX * 2, S(16)), center: true, lightText);

            if (_currentSide == EdgeSide.Top)
            {
                int gap = S(6);
                int slotW = Math.Max(S(38), (w - padX * 2 - (count - 1) * gap) / count);
                for (int i = 0; i < count; i++)
                {
                    int sx = padX + i * (slotW + gap);
                    int sy = S(32);
                    int sh = Math.Max(S(26), h - S(42));
                    DrawNeutralSlot(g, ox + sx, oy + sy, slotW, sh, _devices[i].Name, i == _hoveredSlot, alpha, lightText);
                    _slotRects.Add((i, new Win32Interop.RECT { Left = sx, Top = sy, Right = sx + slotW, Bottom = sy + sh }, _devices[i].Id));
                }
            }
            else
            {
                for (int i = 0; i < count; i++)
                {
                    int sx = padX;
                    int sy = S(32) + i * S(34);
                    int sw = Math.Max(S(36), w - padX * 2);
                    int sh = S(28);
                    if (sy + sh > h - S(8)) break;
                    DrawNeutralSlot(g, ox + sx, oy + sy, sw, sh, _devices[i].Name, i == _hoveredSlot, alpha, lightText);
                    _slotRects.Add((i, new Win32Interop.RECT { Left = sx, Top = sy, Right = sx + sw, Bottom = sy + sh }, _devices[i].Id));
                }
            }
            return;
        }

        string target = _deliveryMode == DeliveryMode.AllDevices
            ? $"All {_devices.Count} phones"
            : (_devices.FirstOrDefault(d => d.IsDefault) ?? _devices[0]).Name;

        string chipText = _dropHoverActive ? "Release to send" : _currentHint;

        if (_currentSide == EdgeSide.Top)
        {
            int topY = oy + (h - iconSz) / 2;
            if (_gpLogoBitmap != nint.Zero)
                Win32Interop.GdipDrawImageRectI(g, _gpLogoBitmap, ox + padX, topY, iconSz, iconSz);

            int textX = ox + (_gpLogoBitmap != nint.Zero ? padX + iconSz + S(7) : padX);
            int chipW = Math.Min(S(92), Math.Max(S(56), w * 2 / 5));
            DrawCrispText(g, target, 12.5f, bold: true, MultiplyAlpha(fgPrimary, alpha),
                new Win32Interop.RectF(textX, oy + S(8), Math.Max(20, ox + w - textX - padX - chipW - S(8)), h - S(16)), center: false, lightText);
            DrawNeutralChip(g, ox + w - padX - chipW, oy + (h - S(26)) / 2, chipW, S(26), chipText, _dropHoverActive, alpha, lightText);
        }
        else
        {
            // Minimal two-line vertical glass card: [logo  Target  •] / [clean hint chip]
            int topY = oy + S(15);
            if (_gpLogoBitmap != nint.Zero)
                Win32Interop.GdipDrawImageRectI(g, _gpLogoBitmap, ox + padX, topY + S(2), iconSz, iconSz);

            uint dotCol = _devices.Count > 0 ? 0xFF2FD68Au : 0xFFF5B94Cu;
            Win32Interop.GdipCreateSolidFill(MultiplyAlpha(dotCol, alpha), out nint dotBr);
            float dotSz = Sf(6f);
            Win32Interop.GdipFillEllipse(g, dotBr, ox + w - padX - dotSz, topY + (S(19) - dotSz) / 2f, dotSz, dotSz);
            Win32Interop.GdipDeleteBrush(dotBr);

            int tx = ox + (_gpLogoBitmap != nint.Zero ? padX + iconSz + S(7) : padX);
            int tw = Math.Max(24, ox + w - tx - padX - S(12));
            DrawCrispText(g, target, 13f, bold: true, MultiplyAlpha(fgPrimary, alpha),
                new Win32Interop.RectF(tx, topY, tw, S(19)), center: false, lightText);

            int chipW = Math.Max(S(80), w - padX * 2);
            DrawNeutralChip(g, ox + padX, oy + S(44), chipW, S(28), chipText, _dropHoverActive, alpha, lightText);
        }
    }

    private void DrawNeutralSlot(nint g, int x, int y, int w, int h, string name, bool hovered, float alpha, bool lightText)
    {
        uint fill = hovered
            ? (lightText ? 0x52FFFFFFu : 0x360F172Au)
            : (lightText ? 0x1EFFFFFFu : 0x160F172Au);
        uint border = hovered
            ? (lightText ? 0xCCFFFFFFu : 0x660F172Au)
            : (lightText ? 0x42FFFFFFu : 0x260F172Au);

        nint path = Win32Interop.CreateRoundedPath(x, y, w, h, h / 2f);
        Win32Interop.GdipCreateSolidFill(MultiplyAlpha(fill, alpha), out nint brush);
        Win32Interop.GdipCreatePen1(MultiplyAlpha(border, alpha), Sf(1.0f), 2, out nint pen);
        Win32Interop.GdipFillPath(g, brush, path);
        Win32Interop.GdipDrawPath(g, pen, path);
        Win32Interop.GdipDeletePen(pen);
        Win32Interop.GdipDeleteBrush(brush);
        Win32Interop.GdipDeletePath(path);

        uint col = lightText ? 0xFFFFFFFFu : 0xFF0F172Au;
        DrawCrispText(g, name, 11.5f, bold: hovered, MultiplyAlpha(col, alpha),
            new Win32Interop.RectF(x + S(8), y, Math.Max(10, w - S(16)), h), center: true, lightText);
    }

    private void DrawNeutralChip(nint g, int x, int y, int w, int h, string text, bool highlighted, float alpha, bool lightText)
    {
        uint fill = highlighted
            ? (lightText ? 0x48FFFFFFu : 0x300F172Au)
            : (lightText ? 0x1FFFFFFFu : 0x160F172Au);
        uint border = highlighted
            ? (lightText ? 0xD8FFFFFFu : 0x660F172Au)
            : (lightText ? 0x48FFFFFFu : 0x280F172Au);

        nint path = Win32Interop.CreateRoundedPath(x, y, w, h, h / 2f);
        Win32Interop.GdipCreateSolidFill(MultiplyAlpha(fill, alpha), out nint brush);
        Win32Interop.GdipCreatePen1(MultiplyAlpha(border, alpha), Sf(1.0f), 2, out nint pen);
        Win32Interop.GdipFillPath(g, brush, path);
        Win32Interop.GdipDrawPath(g, pen, path);
        Win32Interop.GdipDeletePen(pen);
        Win32Interop.GdipDeleteBrush(brush);
        Win32Interop.GdipDeletePath(path);

        uint fg = lightText ? 0xFFFFFFFFu : 0xFF0F172Au;
        DrawCrispText(g, text, 11f, bold: highlighted, MultiplyAlpha(fg, alpha),
            new Win32Interop.RectF(x + S(8), y, Math.Max(10, w - S(16)), h), center: true, lightText);
    }

    private void DrawCrispText(nint g, string text, float dipSize, bool bold, uint argb, Win32Interop.RectF rect, bool center, bool lightText)
    {
        if (_fontFamily == nint.Zero || string.IsNullOrEmpty(text)) return;
        Win32Interop.GdipCreateFont(_fontFamily, Sf(dipSize), bold ? 1 : 0, 2, out nint font);
        Win32Interop.GdipCreateStringFormat(Win32Interop.StringFormatFlagsNoWrap, 0, out nint fmt);
        Win32Interop.GdipSetStringFormatAlign(fmt, center ? 1 : 0);
        Win32Interop.GdipSetStringFormatLineAlign(fmt, 1);
        Win32Interop.GdipSetStringFormatTrimming(fmt, Win32Interop.StringTrimmingEllipsisCharacter);

        // Soft legibility shadow so text stays crisp over moving glass
        uint shCol = MultiplyAlpha(lightText ? 0x36000000u : 0x36FFFFFFu, ((argb >> 24) & 0xFF) / 255f);
        var shRect = new Win32Interop.RectF(rect.X, rect.Y + Sf(0.6f), rect.Width, rect.Height);
        Win32Interop.GdipCreateSolidFill(shCol, out nint shBrush);
        Win32Interop.GdipDrawString(g, text, text.Length, font, ref shRect, fmt, shBrush);
        Win32Interop.GdipDeleteBrush(shBrush);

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
            string pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "icon-192.png");
            if (File.Exists(pngPath) && Win32Interop.GdipLoadImageFromFile(pngPath, out nint pngBmp) == 0 && pngBmp != nint.Zero)
                return pngBmp;

            foreach (var file in new[] { "app.ico", "tray.ico" })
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

    private void RenderOpticalLayeredWindow(
        nint hwnd, int dstX, int dstY, int winW, int winH,
        int ox, int oy, int cw, int ch, EdgeSide side,
        byte windowAlpha, float radius,
        bool isExpanded, bool hoverHighlight,
        Action<nint> drawAction)
    {
        nint screenDc = Win32Interop.GetDC(nint.Zero);
        nint memDc = Win32Interop.CreateCompatibleDC(screenDc);
        var bmi = new Win32Interop.BITMAPINFO
        {
            bmiHeader = new Win32Interop.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Win32Interop.BITMAPINFOHEADER>(),
                biWidth = winW,
                biHeight = -winH,
                biPlanes = 1,
                biBitCount = 32
            }
        };

        nint dib = Win32Interop.CreateDIBSection(memDc, ref bmi, 0, out nint bitsPtr, nint.Zero, 0);
        nint old = Win32Interop.SelectObject(memDc, dib);

        _glass.RenderOpticalCapsule(bitsPtr, winW, winH, dstX, dstY, ox, oy, cw, ch, side, radius, isExpanded, hoverHighlight);

        Win32Interop.GdipCreateFromHDC(memDc, out nint g);
        Win32Interop.GdipSetSmoothingMode(g, 4 /* AntiAlias */);
        Win32Interop.GdipSetTextRenderingHint(g, 4 /* AntiAlias — silky smooth on alpha-layered glass */);
        Win32Interop.GdipSetPixelOffsetMode(g, 4 /* HighQuality */);
        Win32Interop.GdipSetInterpolationMode(g, 7 /* HighQualityBicubic */);

        drawAction(g);
        Win32Interop.GdipDeleteGraphics(g);

        var ptDst = new Win32Interop.POINT { x = dstX, y = dstY };
        var ptZero = new Win32Interop.POINT { x = 0, y = 0 };
        var size = new Win32Interop.SIZE { cx = winW, cy = winH };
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

    private static float SilkyEaseOut(float t)
    {
        if (t <= 0f) return 0f;
        if (t >= 1f) return 1f;
        // Critically-damped smooth fluid ease (no jitter, no clunky bounce)
        float inv = 1f - t;
        return 1f - inv * inv * inv * inv;
    }

    private nint PillWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == Win32Interop.WM_TIMER && wParam == BackdropTimerId)
        {
            if (_stage is PillStage.EdgeHandle or PillStage.Expanded && _backdropRect.Width > 0)
            {
                bool changed = _glass.CaptureBackdrop(
                    _backdropRect.Left, _backdropRect.Top,
                    _backdropRect.Width, _backdropRect.Height,
                    blurRadius: Math.Max(3, S(4)), force: false);
                if (changed)
                    RenderFrame();
            }
            return nint.Zero;
        }

        if (msg == Win32Interop.WM_TIMER && wParam == AnimTimerId)
        {
            double elapsedMs = (Stopwatch.GetTimestamp() - _animStartTimestamp) * 1000.0 / Stopwatch.Frequency;
            float t = Math.Clamp((float)(elapsedMs / _animDurationMs), 0f, 1f);
            float ease = _stage == PillStage.Collapsing
                ? t * t * (3f - 2f * t)
                : SilkyEaseOut(t);
            _currentProgress = ease;

            // Keep live backdrop moving even during the opening/expanding morph
            if (_stage is PillStage.EdgeHandle or PillStage.Expanded && _backdropRect.Width > 0)
            {
                _glass.CaptureBackdrop(
                    _backdropRect.Left, _backdropRect.Top,
                    _backdropRect.Width, _backdropRect.Height,
                    blurRadius: Math.Max(3, S(4)), force: false);
            }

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
                StopAnimTimer();
                if (_stage == PillStage.Collapsing)
                {
                    Win32Interop.ShowWindow(hWnd, Win32Interop.SW_HIDE);
                    _stage = PillStage.Hidden;
                    _currentPillRect = default;
                    _glass.ClearBackdrop();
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
        StopAnimTimer();
        StopBackdropTimer();
        _glass.Dispose();
        if (_gpLogoBitmap != nint.Zero) Win32Interop.GdipDisposeImage(_gpLogoBitmap);
        if (_fontFamily != nint.Zero) Win32Interop.GdipDeleteFontFamily(_fontFamily);
        if (_pillHwnd != nint.Zero) Win32Interop.DestroyWindow(_pillHwnd);
    }
}
