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
            ".heic" => "image/heic",
            ".heif" => "image/heif",
            ".mp4" or ".m4v" => "video/mp4",
            ".webm" => "video/webm",
            ".mkv" => "video/x-matroska",
            ".mov" => "video/quicktime",
            ".avi" => "video/x-msvideo",
            ".3gp" => "video/3gpp",
            ".mp3" => "audio/mpeg",
            ".m4a" => "audio/mp4",
            ".aac" => "audio/aac",
            ".ogg" or ".opus" => "audio/ogg",
            ".flac" => "audio/flac",
            ".wav" => "audio/wav",
            ".pdf" => "application/pdf",
            ".zip" => "application/zip",
            ".7z" => "application/x-7z-compressed",
            ".rar" => "application/vnd.rar",
            ".tar" => "application/x-tar",
            ".gz" => "application/gzip",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ".csv" => "text/csv",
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
