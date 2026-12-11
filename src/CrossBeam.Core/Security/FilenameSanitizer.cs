namespace CrossBeam.Core.Security;

/// <summary>Sanitizes untrusted filenames and guarantees writes stay inside the target directory.</summary>
public static class FilenameSanitizer
{
    private const int MaxFileNameLength = 180;

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly char[] ExtraInvalidChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*', '\0'];

    public static string SanitizeFileName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return "file.bin";

        // Normalize both slash directions before extracting basename to neutralize traversal attempts.
        var normalized = rawName.Replace('\\', '/').Trim();
        var lastSlash = normalized.LastIndexOf('/');
        var baseName = lastSlash >= 0 ? normalized[(lastSlash + 1)..] : normalized;

        var invalidSet = Path.GetInvalidFileNameChars().Concat(ExtraInvalidChars).ToHashSet();
        var buffer = new char[baseName.Length];
        for (int i = 0; i < baseName.Length; i++)
        {
            var ch = baseName[i];
            buffer[i] = (ch < 32 || invalidSet.Contains(ch)) ? '_' : ch;
        }

        var cleaned = new string(buffer).Trim().TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
            return "file.bin";

        int firstDot = cleaned.IndexOf('.');
        var firstSegment = (firstDot >= 0 ? cleaned[..firstDot] : cleaned).TrimEnd(' ');
        if (ReservedDeviceNames.Contains(firstSegment))
            cleaned = "_" + cleaned;

        var stem = Path.GetFileNameWithoutExtension(cleaned);
        var ext = Path.GetExtension(cleaned);

        if (ReservedDeviceNames.Contains(stem))
            stem = "_" + stem;

        if (string.IsNullOrWhiteSpace(stem))
            stem = "file";

        var maxStemLen = Math.Max(1, MaxFileNameLength - ext.Length);
        if (stem.Length > maxStemLen)
            stem = stem[..maxStemLen];

        var result = stem + ext;
        return result.Length > MaxFileNameLength ? result[..MaxFileNameLength] : result;
    }

    public static string ResolveUniqueSafePath(string targetDirectory, string? rawName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDirectory);

        var rootFull = Path.GetFullPath(targetDirectory);
        Directory.CreateDirectory(rootFull);

        var safeName = SanitizeFileName(rawName);
        var stem = Path.GetFileNameWithoutExtension(safeName);
        var ext = Path.GetExtension(safeName);

        var candidate = Path.GetFullPath(Path.Combine(rootFull, safeName));
        EnsureContained(rootFull, candidate);

        int index = 1;
        while (File.Exists(candidate) || Directory.Exists(candidate))
        {
            var numbered = $"{stem} ({index}){ext}";
            candidate = Path.GetFullPath(Path.Combine(rootFull, numbered));
            EnsureContained(rootFull, candidate);
            index++;
        }

        return candidate;
    }

    private static void EnsureContained(string rootFull, string candidateFull)
    {
        var prefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;

        if (!candidateFull.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Resolved path escaped target directory.");
    }
}
