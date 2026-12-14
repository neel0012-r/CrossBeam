using CrossBeam.Core.Edge;
using CrossBeam.Core.Models;
using Xunit;

namespace CrossBeam.Tests;

public sealed class MonitorEdgeLocatorTests
{
    [Fact]
    public void ComputeTriggerRect_DualHorizontalMonitors_RightEdgeUsesRightmostWorkAreaAndExcludesTaskbar()
    {
        var monitors = new[]
        {
            new WorkAreaRect(0, 0, 1920, 1040),
            new WorkAreaRect(1920, 0, 3840, 1032)
        };

        var trigger = MonitorEdgeLocator.ComputeTriggerRect(monitors, EdgeSide.Right, offsetPercent: 28, lengthPercent: 25, thicknessPx: 6);

        Assert.Equal(3834, trigger.Left);
        Assert.Equal(3840, trigger.Right);
        Assert.InRange(trigger.Top, 100, 350);
        Assert.True(trigger.Bottom <= 1032);
    }

    [Fact]
    public void ComputeTriggerRect_LeftAndTopEdgesAttachToOutermostWorkArea()
    {
        var monitors = new[]
        {
            new WorkAreaRect(-1920, 0, 0, 1040),
            new WorkAreaRect(0, 0, 1920, 1040)
        };

        var leftTrigger = MonitorEdgeLocator.ComputeTriggerRect(monitors, EdgeSide.Left, offsetPercent: 28, lengthPercent: 25, thicknessPx: 6);
        Assert.Equal(-1920, leftTrigger.Left);
        Assert.Equal(-1914, leftTrigger.Right);

        var topTrigger = MonitorEdgeLocator.ComputeTriggerRect(monitors, EdgeSide.Top, offsetPercent: 50, lengthPercent: 25, thicknessPx: 6);
        Assert.Equal(0, topTrigger.Top);
        Assert.Equal(6, topTrigger.Bottom);
    }

    [Fact]
    public void ComputePillRect_StaysInsideMonitorWorkArea()
    {
        var monitors = new[] { new WorkAreaRect(0, 0, 1920, 1040) };
        var trigger = MonitorEdgeLocator.ComputeTriggerRect(monitors, EdgeSide.Right, offsetPercent: 28, lengthPercent: 25, thicknessPx: 6);
        var pill = MonitorEdgeLocator.ComputePillRect(monitors[0], trigger, EdgeSide.Right, widthPx: 184, heightPx: 210, marginPx: 12);

        Assert.True(pill.Right <= 1920 - 12);
        Assert.True(pill.Left >= 0);
        Assert.True(pill.Top >= 0);
        Assert.True(pill.Bottom <= 1040);
    }

    [Fact]
    public void SelectMonitor_SupportsAutoPrimaryFollowCursorAndExplicitDisplay()
    {
        var monitors = new List<MonitorDescriptor>
        {
            new(@"\\.\DISPLAY1", new WorkAreaRect(0, 0, 1920, 1040), new WorkAreaRect(0, 0, 1920, 1080), true, "Display 1"),
            new(@"\\.\DISPLAY2", new WorkAreaRect(1920, 0, 3840, 1040), new WorkAreaRect(1920, 0, 3840, 1080), false, "Display 2")
        };

        Assert.Equal(@"\\.\DISPLAY2", MonitorEdgeLocator.SelectMonitor(monitors, EdgeSide.Right, MonitorEdgeLocator.MonitorModeAuto).DeviceName);
        Assert.Equal(@"\\.\DISPLAY1", MonitorEdgeLocator.SelectMonitor(monitors, EdgeSide.Right, MonitorEdgeLocator.MonitorModePrimary).DeviceName);
        Assert.Equal(@"\\.\DISPLAY1", MonitorEdgeLocator.SelectMonitor(monitors, EdgeSide.Right, MonitorEdgeLocator.MonitorModeFollowCursor, cursorX: 500, cursorY: 500).DeviceName);
        Assert.Equal(@"\\.\DISPLAY2", MonitorEdgeLocator.SelectMonitor(monitors, EdgeSide.Right, MonitorEdgeLocator.MonitorModeFollowCursor, cursorX: 2500, cursorY: 500).DeviceName);
        Assert.Equal(@"\\.\DISPLAY1", MonitorEdgeLocator.SelectMonitor(monitors, EdgeSide.Right, @"\\.\DISPLAY1").DeviceName);
        Assert.Equal(@"\\.\DISPLAY2", MonitorEdgeLocator.SelectMonitor(monitors, EdgeSide.Right, @"\\.\DISPLAY9").DeviceName);
    }

    [Fact]
    public void ComputePillRect_ZeroMargin_DocksFlushToScreenEdge()
    {
        var mon = new WorkAreaRect(0, 0, 1920, 1040);
        var trigger = new WorkAreaRect(1912, 300, 1920, 400);

        var rightFlush = MonitorEdgeLocator.ComputePillRect(mon, trigger, EdgeSide.Right, widthPx: 176, heightPx: 124, marginPx: 0);
        Assert.Equal(1920, rightFlush.Right);
        Assert.Equal(1744, rightFlush.Left);

        var topFlush = MonitorEdgeLocator.ComputePillRect(mon, trigger, EdgeSide.Top, widthPx: 248, heightPx: 84, marginPx: 0);
        Assert.Equal(0, topFlush.Top);
        Assert.Equal(84, topFlush.Bottom);
    }
}
