using System.IO.Compression;
using CrossBeam.Core.Security;

namespace CrossBeam.Core.Storage;

/// <summary>Creates staging ZIP archives for dropped directories and resolves MIME types.</summary>
public static class FolderArchiver
{
    public static Task<string> CreateZipAsync(string sourceFolderPath, string stagingDirectory, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFolderPath);
        if (!Directory.Exists(sourceFolderPath))
            throw new DirectoryNotFoundException($"Directory not found: {sourceFolderPath}");

        Directory.CreateDirectory(stagingDirectory);
        var folderName = Path.GetFileName(sourceFolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var zipName = FilenameSanitizer.SanitizeFileName((string.IsNullOrWhiteSpace(folderName) ? "folder" : folderName) + ".zip");
        var destPath = FilenameSanitizer.ResolveUniqueSafePath(stagingDirectory, zipName);

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            ZipFile.CreateFromDirectory(sourceFolderPath, destPath, CompressionLevel.Fastest, includeBaseDirectory: true);
            return destPath;
        }, ct);
    }

    public static string GetMimeType(string fileName)
    {
        return Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            ".svg" => "image/svg+xml",
            ".mp4" => "video/mp4",
            ".mkv" => "video/x-matroska",
            ".mov" => "video/quicktime",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".pdf" => "application/pdf",
            ".zip" => "application/zip",
            ".txt" or ".log" or ".md" => "text/plain",
            ".json" => "application/json",
            ".apk" => "application/vnd.android.package-archive",
            _ => "application/octet-stream"
        };
    }

    public static bool IsImageExtension(string fileName)
    {
        return Path.GetExtension(fileName).ToLowerInvariant() is
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp";
    }
}
