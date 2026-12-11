using System.Text.Json;
using CrossBeam.Core.Models;

namespace CrossBeam.Core.Storage;

/// <summary>Atomic JSON settings persistence with validation/clamping.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _filePath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SettingsStore(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? AppPaths.SettingsFilePath : filePath;
    }

    public async Task<CrossBeamSettings> LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_filePath))
                return new CrossBeamSettings();

            var json = await File.ReadAllTextAsync(_filePath, ct).ConfigureAwait(false);
            var parsed = JsonSerializer.Deserialize<CrossBeamSettings>(json, JsonOptions);
            return parsed?.CloneNormalized() ?? new CrossBeamSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return new CrossBeamSettings();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(CrossBeamSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var normalized = settings.CloneNormalized();

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var tempPath = _filePath + ".tmp." + Guid.NewGuid().ToString("N");
            var json = JsonSerializer.Serialize(normalized, JsonOptions);
            await File.WriteAllTextAsync(tempPath, json, ct).ConfigureAwait(false);
            File.Move(tempPath, _filePath, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }
}
