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
}
