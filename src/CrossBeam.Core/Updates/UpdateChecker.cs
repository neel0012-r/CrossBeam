using System.Text.Json;

namespace CrossBeam.Core.Updates;

public sealed class UpdateCheckResult
{
    public bool Success { get; set; }
    public bool UpdateAvailable { get; set; }
    public string CurrentVersion { get; set; } = "1.0.0";
    public string? LatestVersion { get; set; }
    public string? ReleaseUrl { get; set; }
    public string? InstallerDownloadUrl { get; set; }
    public string? ReleaseNotes { get; set; }
    public string? ErrorMessage { get; set; }
}

/// <summary>Checks GitHub Releases API once daily or on manual click.</summary>
public static class UpdateChecker
{
    public static bool ShouldAutoCheckToday(DateTimeOffset lastCheckUtc, DateTimeOffset nowUtc) =>
        (nowUtc - lastCheckUtc) >= TimeSpan.FromHours(24);

    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(
        string currentVersion,
        string githubRepo,
        HttpMessageInvoker? http = null,
        CancellationToken ct = default)
    {
        var result = new UpdateCheckResult { CurrentVersion = NormalizeVersionString(currentVersion) };
        bool ownsClient = http is null;
        var invoker = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{githubRepo}/releases/latest");
            req.Headers.TryAddWithoutValidation("User-Agent", $"CrossBeam/{result.CurrentVersion}");
            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");

            using var resp = await invoker.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                result.ErrorMessage = $"GitHub returned {(int)resp.StatusCode}";
                return result;
            }

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var tEl) ? tEl.GetString() : null;
            var htmlUrl = root.TryGetProperty("html_url", out var hEl) ? hEl.GetString() : null;
            var body = root.TryGetProperty("body", out var bEl) ? bEl.GetString() : null;

            string? setupUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                    var dl = asset.TryGetProperty("browser_download_url", out var dEl) ? dEl.GetString() : null;
                    if (!string.IsNullOrEmpty(name) &&
                        name.Contains("Setup", StringComparison.OrdinalIgnoreCase) &&
                        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        setupUrl = dl;
                        break;
                    }
                }
            }

            var latestNorm = NormalizeVersionString(tag);
            result.Success = true;
            result.LatestVersion = latestNorm;
            result.ReleaseUrl = htmlUrl;
            result.InstallerDownloadUrl = setupUrl ?? htmlUrl;
            result.ReleaseNotes = body;
            result.UpdateAvailable = IsNewer(latestNorm, result.CurrentVersion);
            return result;
        }
        catch (Exception ex)
        {
            result.ErrorMessage = ex.Message;
            return result;
        }
        finally
        {
            if (ownsClient && invoker is IDisposable disp)
                disp.Dispose();
        }
    }

    public static string NormalizeVersionString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "0.0.0";
        var s = raw.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s[1..];
        int dash = s.IndexOf('-');
        if (dash > 0) s = s[..dash];
        return s;
    }

    public static bool IsNewer(string candidate, string current)
    {
        if (!Version.TryParse(NormalizeVersionString(candidate), out var cVer)) return false;
        if (!Version.TryParse(NormalizeVersionString(current), out var curVer)) return true;
        return cVer > curVer;
    }
}
