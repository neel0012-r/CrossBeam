using CrossBeam.Core.Security;
using Xunit;

namespace CrossBeam.Tests;

public sealed class FilenameSanitizerTests
{
    [Fact]
    public void SanitizeFileName_StripsTraversalAndControlChars()
    {
        Assert.Equal("win.ini", FilenameSanitizer.SanitizeFileName("../../Windows/win.ini"));
        Assert.Equal("win.ini", FilenameSanitizer.SanitizeFileName(@"..\..\Windows\win.ini"));
        Assert.Equal("bad_name_.txt", FilenameSanitizer.SanitizeFileName("bad\0name?.txt"));
        Assert.Equal("file.bin", FilenameSanitizer.SanitizeFileName("   ...   "));
    }

    [Fact]
    public void SanitizeFileName_PrefixesReservedWindowsNames()
    {
        Assert.Equal("_CON.txt", FilenameSanitizer.SanitizeFileName("CON.txt"));
        Assert.Equal("_nul", FilenameSanitizer.SanitizeFileName("nul"));
        Assert.Equal("_COM1.log", FilenameSanitizer.SanitizeFileName("COM1.log"));
        Assert.Equal("_CON.tar.gz", FilenameSanitizer.SanitizeFileName("CON.tar.gz"));
        Assert.Equal("_NUL .txt", FilenameSanitizer.SanitizeFileName("NUL .txt"));
    }

    [Fact]
    public void SanitizeFileName_TruncatesOverlongNamesPreservingExtension()
    {
        var longBase = new string('a', 260) + ".mp4";
        var sanitized = FilenameSanitizer.SanitizeFileName(longBase);

        Assert.True(sanitized.Length <= 180);
        Assert.EndsWith(".mp4", sanitized, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ResolveUniqueSafePath_StaysInsideTargetDirectoryAndAutoNumbersCollisions()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "CrossBeamTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var first = FilenameSanitizer.ResolveUniqueSafePath(tempRoot, @"..\..\evil\photo.jpg");
            Assert.StartsWith(Path.GetFullPath(tempRoot) + Path.DirectorySeparatorChar, first, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("photo.jpg", Path.GetFileName(first));

            File.WriteAllText(first, "one");
            var second = FilenameSanitizer.ResolveUniqueSafePath(tempRoot, "photo.jpg");
            Assert.Equal("photo (1).jpg", Path.GetFileName(second));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, true);
        }
    }
}
