using System.Net;
using System.Text;
using CrossBeam.Core.Updates;
using Xunit;

namespace CrossBeam.Tests;

public sealed class UpdateCheckerTests
{
    private sealed class StubHandler(string json, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
    }

    [Fact]
    public async Task CheckForUpdatesAsync_DetectsNewerVersionAndInstallerAsset()
    {
        var json = """
        {
          "tag_name": "v1.2.0",
          "html_url": "https://github.com/neel0012-r/CrossBeam/releases/tag/v1.2.0",
          "body": "Bug fixes and speed improvements",
          "assets": [
            {
              "name": "CrossBeamSetup.exe",
              "browser_download_url": "https://github.com/neel0012-r/CrossBeam/releases/download/v1.2.0/CrossBeamSetup.exe"
            }
          ]
        }
        """;

        using var invoker = new HttpMessageInvoker(new StubHandler(json));
        var res = await UpdateChecker.CheckForUpdatesAsync("1.0.0", "neel0012-r/CrossBeam", invoker);

        Assert.True(res.Success);
        Assert.True(res.UpdateAvailable);
        Assert.Equal("1.2.0", res.LatestVersion);
        Assert.EndsWith("CrossBeamSetup.exe", res.InstallerDownloadUrl);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_ReturnsUpToDateWhenVersionMatchesAndRespects24HourCadence()
    {
        var json = """{ "tag_name": "v1.0.0", "html_url": "https://github.com/neel0012-r/CrossBeam/releases/tag/v1.0.0", "assets": [] }""";
        using var invoker = new HttpMessageInvoker(new StubHandler(json));
        var res = await UpdateChecker.CheckForUpdatesAsync("1.0.0", "neel0012-r/CrossBeam", invoker);

        Assert.True(res.Success);
        Assert.False(res.UpdateAvailable);

        var now = DateTimeOffset.UtcNow;
        Assert.False(UpdateChecker.ShouldAutoCheckToday(now.AddHours(-12), now));
        Assert.True(UpdateChecker.ShouldAutoCheckToday(now.AddHours(-25), now));
    }
}
