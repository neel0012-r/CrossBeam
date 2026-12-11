using System.Diagnostics;
using System.Runtime.InteropServices;
using CrossBeam.Core.Edge;
using CrossBeam.Core.Models;
using CrossBeam.Worker.Native;

namespace CrossBeam.Worker.Edge;

/// <summary>Compact Win11-Snap-style native GDI+ layered glass pill visible ONLY while dragging a supported item near the edge.</summary>
internal sealed class NativeDropPillWindow : IDisposable
{
    private const string PillClassName = "CrossBeamDropPillWindow";
    private const string ToastClassName = "CrossBeamCornerToastWindow";
    private const nint ToastTimerId = 101;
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
    private readonly Win32Interop.WndProcDelegate _toastProc;
    private readonly nint _pillHwnd;
    private readonly nint _toastHwnd;
    private readonly nint _fontFamily;

    private WorkAreaRect _currentPillRect;
    private WorkAreaRect _animFromRect;
    private WorkAreaRect _animToRect;
    private long _animStartTimestamp;
    private double _animDurationMs = 180;
    private byte _currentWindowAlpha = 255;
    private PillStage _stage = PillStage.Hidden;
    private string _currentHint = "items";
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

        nint hInst = Win32Interop.GetModuleHandleW(null);
        _pillHwnd = Win32Interop.CreateWindowExW(
            Win32Interop.WS_EX_TOPMOST | Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_LAYERED | Win32Interop.WS_EX_NOACTIVATE | Win32Interop.WS_EX_TRANSPARENT,
            PillClassName, "CrossBeamPill", Win32Interop.WS_POPUP,
            0, 0, 184, 210, nint.Zero, nint.Zero, hInst, nint.Zero);

        _toastHwnd = Win32Interop.CreateWindowExW(
            Win32Interop.WS_EX_TOPMOST | Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_LAYERED | Win32Interop.WS_EX_NOACTIVATE | Win32Interop.WS_EX_TRANSPARENT,
            ToastClassName, "CrossBeamToast", Win32Interop.WS_POPUP,
            0, 0, 310, 68, nint.Zero, nint.Zero, hInst, nint.Zero);
    }

    public bool IsExpanded => _stage == PillStage.Expanded;
    public bool IsVisible => _stage is PillStage.EdgeHandle or PillStage.Expanded;

    public WorkAreaRect ComputeTargetPillRect(WorkAreaRect triggerRect, WorkAreaRect monitorRect, EdgeSide side, DeliveryMode mode, IReadOnlyList<BondedDevice> devices)
    {
        int w = side == EdgeSide.Top ? 310 : 214;
        int h = side == EdgeSide.Top
            ? (mode == DeliveryMode.AskEveryTime && devices.Count > 1 ? 124 : 102)
            : (mode == DeliveryMode.AskEveryTime && devices.Count > 1 ? 86 + devices.Count * 46 : 182);
        return MonitorEdgeLocator.ComputePillRect(monitorRect, triggerRect, side, w, h, marginPx: 14);
    }

    public void ShowEdgeHandle(WorkAreaRect triggerRect, WorkAreaRect monitorRect, EdgeSide side)
    {
        if (_stage == PillStage.Expanded || _stage == PillStage.EdgeHandle)
            return;

        _currentSide = side;
        _stage = PillStage.EdgeHandle;

        var target = ComputeHandleRect(monitorRect, triggerRect, side);
        var from = _currentPillRect.Width > 0 && _currentPillRect.Height > 0
            ? _currentPillRect
            : ComputeCollapsedSliver(target, side);

        StartAnimation(from, target, durationMs: 160);
        Win32Interop.ShowWindow(_pillHwnd, Win32Interop.SW_SHOWNOACTIVATE);
    }

    public void ExpandToPill(WorkAreaRect triggerRect, WorkAreaRect monitorRect, EdgeSide side, DeliveryMode mode, IReadOnlyList<BondedDevice> devices, string hintText)
    {
        _currentSide = side;
        _deliveryMode = mode;
        _devices = devices;
        _currentHint = hintText;
        _hoveredSlot = -1;

        var handleRect = ComputeHandleRect(monitorRect, triggerRect, side);
        var fromRect = _currentPillRect.Width > 0 && _currentPillRect.Height > 0
            ? _currentPillRect
            : ComputeCollapsedSliver(handleRect, side);

        _stage = PillStage.Expanded;

        var target = ComputeTargetPillRect(triggerRect, monitorRect, side, mode, devices);
        StartAnimation(fromRect, target, durationMs: 240);
        Win32Interop.ShowWindow(_pillHwnd, Win32Interop.SW_SHOWNOACTIVATE);
    }

    public void Show(WorkAreaRect triggerRect, WorkAreaRect monitorRect, EdgeSide side, DeliveryMode mode, IReadOnlyList<BondedDevice> devices, string hintText) =>
        ExpandToPill(triggerRect, monitorRect, side, mode, devices, hintText);

    public WorkAreaRect CurrentPillRect => _stage == PillStage.Expanded ? _animToRect : _currentPillRect;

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
            RenderPill(hintText);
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
            UpdateHover(screenPt, "Beam");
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
        StartAnimation(_currentPillRect, collapsed, durationMs: 140);
    }

    public void Hide()
    {
        Win32Interop.KillTimer(_pillHwnd, AnimTimerId);
        Win32Interop.ShowWindow(_pillHwnd, Win32Interop.SW_HIDE);
        _stage = PillStage.Hidden;
        _hoveredSlot = -1;
        _currentPillRect = default;
    }

    private void StartAnimation(WorkAreaRect fromRect, WorkAreaRect toRect, double durationMs)
    {
        _animFromRect = fromRect;
        _animToRect = toRect;
        _animDurationMs = Math.Max(1.0, durationMs);
        _animStartTimestamp = Stopwatch.GetTimestamp();
        _currentPillRect = fromRect;
        RenderCurrentStage(progress: 0.0f);
        Win32Interop.KillTimer(_pillHwnd, AnimTimerId);
        Win32Interop.SetTimer(_pillHwnd, AnimTimerId, 10, nint.Zero);
    }

    private static WorkAreaRect ComputeHandleRect(WorkAreaRect monitor, WorkAreaRect triggerRect, EdgeSide side)
    {
        if (side == EdgeSide.Top)
        {
            int w = 144, h = 20;
            int left = Math.Clamp(triggerRect.Left + (triggerRect.Width - w) / 2, monitor.Left + 8, Math.Max(monitor.Left + 8, monitor.Right - w - 8));
            return new WorkAreaRect(left, monitor.Top + 6, left + w, monitor.Top + 6 + h);
        }

        int hw = 20, hh = 140;
        int top = Math.Clamp(triggerRect.Top + (triggerRect.Height - hh) / 2, monitor.Top + 8, Math.Max(monitor.Top + 8, monitor.Bottom - hh - 8));
        int leftEdge = side == EdgeSide.Left ? monitor.Left + 6 : monitor.Right - hw - 6;
        return new WorkAreaRect(leftEdge, top, leftEdge + hw, top + hh);
    }

    private static WorkAreaRect ComputeCollapsedSliver(WorkAreaRect rect, EdgeSide side) =>
        side switch
        {
            EdgeSide.Top => new WorkAreaRect(rect.Left + rect.Width / 4, rect.Top, rect.Right - rect.Width / 4, rect.Top + 4),
            EdgeSide.Left => new WorkAreaRect(rect.Left, rect.Top + rect.Height / 4, rect.Left + 4, rect.Bottom - rect.Height / 4),
            _ => new WorkAreaRect(rect.Right - 4, rect.Top + rect.Height / 4, rect.Right, rect.Bottom - rect.Height / 4)
        };

    private void RenderCurrentStage(float progress)
    {
        if (_stage == PillStage.EdgeHandle)
        {
            _currentWindowAlpha = (byte)Math.Round(100 + 155 * Math.Clamp(progress * 1.4f, 0f, 1f));
            RenderHandle(1.0f);
            return;
        }

        if (_stage == PillStage.Collapsing)
        {
            float fadeOut = 1.0f - Math.Clamp(progress, 0f, 1f);
            _currentWindowAlpha = (byte)Math.Round(255 * fadeOut);
            RenderHandle(fadeOut);
            return;
        }

        if (_stage == PillStage.Expanded)
        {
            _currentWindowAlpha = 255;
            float contentAlpha = Math.Clamp((progress - 0.18f) / 0.65f, 0f, 1f);
            RenderPill(_currentHint, contentAlpha);
        }
    }

    private void RenderHandle(float accentAlpha)
    {
        int w = Math.Max(4, _currentPillRect.Width);
        int h = Math.Max(4, _currentPillRect.Height);

        RenderGlassCard(_pillHwnd, _currentPillRect.Left, _currentPillRect.Top, w, h, _currentWindowAlpha, 0x7A38BDF8u, g =>
        {
            // Soft cyan ambient glow halo behind core indicator
            uint glowCol = MultiplyAlpha(0x3638BDF8u, accentAlpha);
            Win32Interop.GdipCreateSolidFill(glowCol, out nint glowBrush);
            nint glowPath = _currentSide == EdgeSide.Top
                ? Win32Interop.CreateRoundedPath(Math.Max(4f, w * 0.16f), Math.Max(2f, (h - 10f) / 2f), Math.Max(4f, w * 0.68f), Math.Min(10f, h - 4f), 5f)
                : Win32Interop.CreateRoundedPath(Math.Max(2f, (w - 10f) / 2f), Math.Max(4f, h * 0.16f), Math.Min(10f, w - 4f), Math.Max(4f, h * 0.68f), 5f);
            Win32Interop.GdipFillPath(g, glowBrush, glowPath);
            Win32Interop.GdipDeletePath(glowPath);
            Win32Interop.GdipDeleteBrush(glowBrush);

            // Crisp luminous core capsule
            uint col = MultiplyAlpha(0xFF38BDF8u, accentAlpha);
            Win32Interop.GdipCreateSolidFill(col, out nint barBrush);
            nint bar = _currentSide == EdgeSide.Top
                ? Win32Interop.CreateRoundedPath(Math.Max(4f, w * 0.25f), Math.Max(2f, (h - 4f) / 2f), Math.Max(4f, w * 0.50f), Math.Min(4f, h - 4f), 2f)
                : Win32Interop.CreateRoundedPath(Math.Max(2f, (w - 4f) / 2f), Math.Max(4f, h * 0.25f), Math.Min(4f, w - 4f), Math.Max(4f, h * 0.50f), 2f);
            Win32Interop.GdipFillPath(g, barBrush, bar);
            Win32Interop.GdipDeletePath(bar);
            Win32Interop.GdipDeleteBrush(barBrush);

            // Bright crisp center highlight dot
            if (w >= 14 && h >= 14)
            {
                uint dotCol = MultiplyAlpha(0xFFF0F9FFu, accentAlpha);
                Win32Interop.GdipCreateSolidFill(dotCol, out nint dotBrush);
                Win32Interop.GdipFillEllipse(g, dotBrush, w / 2f - 2.5f, h / 2f - 2.5f, 5f, 5f);
                Win32Interop.GdipDeleteBrush(dotBrush);
            }
        });
    }

    public void ShowToast(string title, string subtitle)
    {
        var monitors = Win32Interop.GetMonitorWorkAreas();
        var primary = monitors[0];
        int w = 316, h = 68;
        int x = primary.Right - w - 18;
        int y = primary.Bottom - h - 18;

        RenderGlassCard(_toastHwnd, x, y, w, h, 255, 0x44FFFFFFu, g =>
        {
            Win32Interop.GdipCreateSolidFill(0xFF38BDF8, out nint dotBrush);
            Win32Interop.GdipFillEllipse(g, dotBrush, 16, 20, 10, 10);
            Win32Interop.GdipDeleteBrush(dotBrush);

            DrawText(g, title, 12.5f, bold: true, 0xFFF3F6FC, new Win32Interop.RectF(34, 12, w - 48, 22), center: false);
            DrawText(g, subtitle, 11f, bold: false, 0xFF9AA7BD, new Win32Interop.RectF(34, 34, w - 48, 22), center: false);
        });

        Win32Interop.ShowWindow(_toastHwnd, Win32Interop.SW_SHOWNOACTIVATE);
        Win32Interop.KillTimer(_toastHwnd, ToastTimerId);
        Win32Interop.SetTimer(_toastHwnd, ToastTimerId, 3200, nint.Zero);
    }

    private void RenderPill(string hintText, float contentAlpha = 1.0f)
    {
        int w = _currentPillRect.Width;
        int h = _currentPillRect.Height;
        _slotRects.Clear();

        RenderGlassCard(_pillHwnd, _currentPillRect.Left, _currentPillRect.Top, w, h, 255, 0x5538BDF8u, g =>
        {
            // Top subtle accent capsule
            Win32Interop.GdipCreateSolidFill(0xFF38BDF8, out nint accentBrush);
            float barW = Math.Min(40f, Math.Max(4f, w - 16f));
            nint bar = Win32Interop.CreateRoundedPath(w / 2f - barW / 2f, 10f, barW, 4f, 2f);
            Win32Interop.GdipFillPath(g, accentBrush, bar);
            Win32Interop.GdipDeletePath(bar);
            Win32Interop.GdipDeleteBrush(accentBrush);

            if (contentAlpha <= 0.02f || w < 120 || h < 68)
                return;

            DrawText(g, "CrossBeam", 13.5f, bold: true, MultiplyAlpha(0xFFF8FAFC, contentAlpha), new Win32Interop.RectF(14, 18, w - 28, 22), center: true);

            if (_devices.Count == 0)
            {
                DrawText(g, "No phone paired yet\nOpen CrossBeam", 11f, bold: false, MultiplyAlpha(0xFFF59E0B, contentAlpha), new Win32Interop.RectF(14, 54, w - 28, h - 68), center: true);
                return;
            }

            if (_deliveryMode == DeliveryMode.AskEveryTime && _devices.Count > 1)
            {
                DrawText(g, $"Drop {hintText} on:", 10.5f, bold: false, MultiplyAlpha(0xFF94A3B8, contentAlpha), new Win32Interop.RectF(14, 42, w - 28, 18), center: true);

                if (_currentSide == EdgeSide.Top)
                {
                    int slotW = Math.Max(36, (w - 32 - (_devices.Count - 1) * 8) / _devices.Count);
                    for (int i = 0; i < _devices.Count; i++)
                    {
                        int sx = 16 + i * (slotW + 8);
                        int sy = 64;
                        int sh = Math.Max(24, Math.Min(42, h - 76));
                        DrawDeviceChip(g, sx, sy, slotW, sh, _devices[i].Name, null, i == _hoveredSlot, contentAlpha);
                        _slotRects.Add((i, new Win32Interop.RECT { Left = sx, Top = sy, Right = sx + slotW, Bottom = sy + sh }, _devices[i].Id));
                    }
                }
                else
                {
                    for (int i = 0; i < _devices.Count; i++)
                    {
                        int sx = 16;
                        int sy = 68 + i * 44;
                        int sw = Math.Max(30, w - 32);
                        int sh = 38;
                        if (sy + sh > h - 10) break;
                        DrawDeviceChip(g, sx, sy, sw, sh, _devices[i].Name, null, i == _hoveredSlot, contentAlpha);
                        _slotRects.Add((i, new Win32Interop.RECT { Left = sx, Top = sy, Right = sx + sw, Bottom = sy + sh }, _devices[i].Id));
                    }
                }
            }
            else
            {
                string subText = _deliveryMode == DeliveryMode.AllDevices
                    ? $"All {_devices.Count} paired phones"
                    : (_devices.FirstOrDefault(d => d.IsDefault) ?? _devices[0]).Name;

                DrawText(g, "Ready to beam", 10.5f, bold: false, MultiplyAlpha(0xFF10E88A, contentAlpha), new Win32Interop.RectF(14, 40, w - 28, 18), center: true);
                DrawDeviceChip(g, 16, 66, Math.Max(30, w - 32), Math.Max(30, h - 82), $"Drop {hintText}", $"→ {subText}", highlighted: true, contentAlpha);
            }
        });
    }

    private static uint MultiplyAlpha(uint argb, float alphaFactor)
    {
        uint a = (argb >> 24) & 0xFF;
        uint scaled = (uint)Math.Clamp((int)Math.Round(a * alphaFactor), 0, 255);
        return (scaled << 24) | (argb & 0x00FFFFFF);
    }

    private void DrawDeviceChip(nint g, int x, int y, int w, int h, string primaryLabel, string? secondaryLabel, bool highlighted, float alpha)
    {
        uint fillColor = MultiplyAlpha(highlighted ? 0x3D0EA5E9u : 0x1EFFFFFFu, alpha);
        uint borderColor = MultiplyAlpha(highlighted ? 0xD938BDF8u : 0x38FFFFFFu, alpha);

        nint path = Win32Interop.CreateRoundedPath(x, y, w, h, 12f);
        Win32Interop.GdipCreateSolidFill(fillColor, out nint brush);
        Win32Interop.GdipCreatePen1(borderColor, 1.3f, 2, out nint pen);
        Win32Interop.GdipFillPath(g, brush, path);
        Win32Interop.GdipDrawPath(g, pen, path);
        Win32Interop.GdipDeletePen(pen);
        Win32Interop.GdipDeleteBrush(brush);
        Win32Interop.GdipDeletePath(path);

        if (string.IsNullOrEmpty(secondaryLabel))
        {
            DrawText(g, primaryLabel, 11.5f, bold: highlighted, MultiplyAlpha(0xFFF8FAFC, alpha), new Win32Interop.RectF(x + 8, y + 4, Math.Max(10, w - 16), Math.Max(10, h - 8)), center: true);
        }
        else
        {
            float mid = y + h * 0.48f;
            DrawText(g, primaryLabel, 12f, bold: true, MultiplyAlpha(0xFFFFFFFFu, alpha), new Win32Interop.RectF(x + 8, y + 8, Math.Max(10, w - 16), Math.Max(14, mid - y - 4)), center: true);
            DrawText(g, secondaryLabel, 10.5f, bold: false, MultiplyAlpha(0xFF7DD3FCu, alpha), new Win32Interop.RectF(x + 8, mid, Math.Max(10, w - 16), Math.Max(14, y + h - mid - 8)), center: true);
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

    private static void RenderGlassCard(nint hwnd, int dstX, int dstY, int w, int h, byte windowAlpha, uint borderArgb, Action<nint> drawAction)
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
        Win32Interop.GdipSetSmoothingMode(g, 4);      // AntiAlias
        Win32Interop.GdipSetTextRenderingHint(g, 4); // AntiAliasGridFit
        Win32Interop.GdipGraphicsClear(g, 0x00000000);

        // Dark frosted rounded backdrop with subtle luminous rim
        float radius = Math.Max(2f, Math.Min(20f, Math.Min(w - 2f, h - 2f) * 0.46f));
        nint bgPath = Win32Interop.CreateRoundedPath(1f, 1f, Math.Max(2f, w - 2f), Math.Max(2f, h - 2f), radius);
        Win32Interop.GdipCreateSolidFill(0xF20D1119, out nint bgBrush);
        Win32Interop.GdipCreatePen1(borderArgb, 1.2f, 2, out nint borderPen);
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
        if (msg == Win32Interop.WM_TIMER && wParam == AnimTimerId)
        {
            double elapsedMs = (Stopwatch.GetTimestamp() - _animStartTimestamp) * 1000.0 / Stopwatch.Frequency;
            float t = Math.Clamp((float)(elapsedMs / _animDurationMs), 0f, 1f);
            float ease = 1f - (1f - t) * (1f - t) * (1f - t);

            int l = (int)Math.Round(_animFromRect.Left + (_animToRect.Left - _animFromRect.Left) * ease);
            int top = (int)Math.Round(_animFromRect.Top + (_animToRect.Top - _animFromRect.Top) * ease);
            int r = (int)Math.Round(_animFromRect.Right + (_animToRect.Right - _animFromRect.Right) * ease);
            int b = (int)Math.Round(_animFromRect.Bottom + (_animToRect.Bottom - _animFromRect.Bottom) * ease);
            _currentPillRect = new WorkAreaRect(l, top, Math.Max(l + 4, r), Math.Max(top + 4, b));

            RenderCurrentStage(ease);

            if (t >= 1f)
            {
                _currentPillRect = _animToRect;
                Win32Interop.KillTimer(hWnd, AnimTimerId);
                if (_stage == PillStage.Collapsing)
                {
                    Win32Interop.ShowWindow(hWnd, Win32Interop.SW_HIDE);
                    _stage = PillStage.Hidden;
                    _currentPillRect = default;
                }
                else
                {
                    RenderCurrentStage(1f);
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
        if (_fontFamily != nint.Zero) Win32Interop.GdipDeleteFontFamily(_fontFamily);
        if (_pillHwnd != nint.Zero) Win32Interop.DestroyWindow(_pillHwnd);
        if (_toastHwnd != nint.Zero) Win32Interop.DestroyWindow(_toastHwnd);
    }
}
