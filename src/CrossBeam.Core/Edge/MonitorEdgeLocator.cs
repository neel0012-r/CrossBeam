using CrossBeam.Core.Models;

namespace CrossBeam.Core.Edge;

public readonly record struct WorkAreaRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Math.Max(0, Right - Left);
    public int Height => Math.Max(0, Bottom - Top);
}

/// <summary>Computes outermost multi-monitor work-area coordinates for the CrossBeam trigger strip and drop pill.</summary>
public static class MonitorEdgeLocator
{
    public static WorkAreaRect SelectOutermostMonitor(IReadOnlyList<WorkAreaRect> monitors, EdgeSide side)
    {
        if (monitors is null || monitors.Count == 0)
            return new WorkAreaRect(0, 0, 1920, 1040);

        return side switch
        {
            EdgeSide.Right => monitors.OrderByDescending(m => m.Right).ThenBy(m => m.Top).First(),
            EdgeSide.Left => monitors.OrderBy(m => m.Left).ThenBy(m => m.Top).First(),
            EdgeSide.Top => monitors.OrderBy(m => m.Top).ThenByDescending(m => m.Width).First(),
            _ => monitors[0]
        };
    }

    public static WorkAreaRect ComputeTriggerRect(
        IReadOnlyList<WorkAreaRect> monitors,
        EdgeSide side,
        int offsetPercent,
        int lengthPercent,
        int thicknessPx = 6)
    {
        var mon = SelectOutermostMonitor(monitors, side);
        int offset = Math.Clamp(offsetPercent, 5, 85);
        int length = Math.Clamp(lengthPercent, 10, 80);
        int thick = Math.Clamp(thicknessPx, 3, 24);

        if (side == EdgeSide.Top)
        {
            int spanW = Math.Max(140, mon.Width * length / 100);
            int centerX = mon.Left + mon.Width * offset / 100;
            int left = Math.Clamp(centerX - spanW / 2, mon.Left, Math.Max(mon.Left, mon.Right - spanW));
            return new WorkAreaRect(left, mon.Top, left + spanW, mon.Top + thick);
        }

        int spanH = Math.Max(120, mon.Height * length / 100);
        int top = mon.Top + (mon.Height * offset / 100);
        top = Math.Clamp(top, mon.Top, Math.Max(mon.Top, mon.Bottom - spanH));

        return side == EdgeSide.Left
            ? new WorkAreaRect(mon.Left, top, mon.Left + thick, top + spanH)
            : new WorkAreaRect(mon.Right - thick, top, mon.Right, top + spanH);
    }

    public static WorkAreaRect ComputePillRect(
        WorkAreaRect monitor,
        WorkAreaRect triggerRect,
        EdgeSide side,
        int widthPx,
        int heightPx,
        int marginPx = 12)
    {
        int left, top;
        if (side == EdgeSide.Top)
        {
            left = triggerRect.Left + (triggerRect.Width - widthPx) / 2;
            top = monitor.Top + marginPx;
        }
        else if (side == EdgeSide.Left)
        {
            left = monitor.Left + marginPx;
            top = triggerRect.Top + (triggerRect.Height - heightPx) / 2;
        }
        else
        {
            left = monitor.Right - marginPx - widthPx;
            top = triggerRect.Top + (triggerRect.Height - heightPx) / 2;
        }

        left = Math.Clamp(left, monitor.Left + marginPx, Math.Max(monitor.Left + marginPx, monitor.Right - marginPx - widthPx));
        top = Math.Clamp(top, monitor.Top + marginPx, Math.Max(monitor.Top + marginPx, monitor.Bottom - marginPx - heightPx));

        return new WorkAreaRect(left, top, left + widthPx, top + heightPx);
    }
}
