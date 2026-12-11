using System.Text;
using CrossBeam.Core.Qr;
using Xunit;

namespace CrossBeam.Tests;

public sealed class QrMatrixEncoderTests
{
    [Fact]
    public void QrMatrixEncoder_ProducesValidSquareMatrixWithFinderPatternsAndSvg()
    {
        var payload = "http://desktop-hp.local:58921/?pair=A1B2C3D4E5F6&v=1";
        bool[,] matrix = QrMatrixEncoder.Encode(payload);

        int size = matrix.GetLength(0);
        Assert.Equal(size, matrix.GetLength(1));
        Assert.True(size >= 21);
        Assert.Equal(0, (size - 17) % 4);

        for (int i = 0; i < 7; i++)
        {
            Assert.True(matrix[0, i]);
            Assert.True(matrix[6, i]);
            Assert.True(matrix[i, 0]);
            Assert.True(matrix[i, 6]);
        }
        Assert.False(matrix[1, 1]);
        Assert.True(matrix[3, 3]);
        Assert.True(matrix[3, size - 4]);
        Assert.True(matrix[size - 4, 3]);
        // Mandatory ISO 18004 dark module at (y = n - 8, x = 8)
        Assert.True(matrix[size - 8, 8]);

        string svg = QrMatrixEncoder.ToSvg(payload, modulePixels: 4);
        Assert.Contains("<svg", svg, StringComparison.Ordinal);
        Assert.Contains("</svg>", svg, StringComparison.Ordinal);
    }

    [Fact]
    public void QrMatrixEncoder_FormatInfoDecodesWithValidBchAndUnmasksPayload()
    {
        // 34 bytes -> Version 3-M (single RS block) so every byte decodes sequentially
        var payload = "http://pc.local:58921/?pair=ABC123";
        bool[,] m = QrMatrixEncoder.Encode(payload);
        int n = m.GetLength(0);

        // Read 15 format bits MSB->LSB from standard top-left strip (k=0..14)
        int fmtTopLeft = 0;
        for (int k = 0; k < 6; k++) fmtTopLeft = (fmtTopLeft << 1) | (m[8, k] ? 1 : 0);
        fmtTopLeft = (fmtTopLeft << 1) | (m[8, 7] ? 1 : 0);
        fmtTopLeft = (fmtTopLeft << 1) | (m[8, 8] ? 1 : 0);
        fmtTopLeft = (fmtTopLeft << 1) | (m[7, 8] ? 1 : 0);
        for (int k = 9; k <= 14; k++) fmtTopLeft = (fmtTopLeft << 1) | (m[14 - k, 8] ? 1 : 0);

        // Read mirror 15 format bits MSB->LSB from bottom-left & top-right strips
        int fmtMirror = 0;
        for (int k = 0; k <= 6; k++) fmtMirror = (fmtMirror << 1) | (m[n - 1 - k, 8] ? 1 : 0);
        for (int k = 7; k <= 14; k++) fmtMirror = (fmtMirror << 1) | (m[8, n - 15 + k] ? 1 : 0);

        Assert.Equal(fmtTopLeft, fmtMirror);

        int raw = fmtTopLeft ^ 0x5412;
        int eccLevel = (raw >> 13) & 0b11;
        int mask = (raw >> 10) & 0b111;
        Assert.Equal(0b00, eccLevel); // ECC Level M = 00

        // Verify BCH(15,5) syndrome == 0
        int rem = raw;
        for (int bit = 14; bit >= 10; bit--)
        {
            if (((rem >> bit) & 1) != 0)
                rem ^= 0x537 << (bit - 10);
        }
        Assert.Equal(0, rem);

        // Unmask first 2 codewords and verify Byte mode (0100) + exact payload length
        var bytes = ReadFirstDataBytes(m, n, mask, 2 + payload.Length);
        int mode = (bytes[0] >> 4) & 0xF;
        int len = ((bytes[0] & 0xF) << 4) | ((bytes[1] >> 4) & 0xF);
        Assert.Equal(0b0100, mode);
        Assert.Equal(Encoding.UTF8.GetByteCount(payload), len);

        var decoded = new byte[len];
        for (int i = 0; i < len; i++)
            decoded[i] = (byte)(((bytes[i + 1] & 0xF) << 4) | ((bytes[i + 2] >> 4) & 0xF));
        Assert.Equal(payload, Encoding.UTF8.GetString(decoded));
    }

    [Fact]
    public void QrMatrixEncoder_Version7PlacesTimingOverlappingAlignmentPatterns()
    {
        // 115 bytes selects Version 7 (45x45), whose alignment centers are [6, 22, 38]
        var payload = "http://very-long-desktop-host.local:58921/?pair=" + new string('A', 67);
        bool[,] m = QrMatrixEncoder.Encode(payload);
        int n = m.GetLength(0);
        Assert.Equal(45, n);

        // Alignment pattern at (cx=22, cy=6) and (cx=6, cy=22): center dark, 3x3 ring light, 5x5 border dark
        Assert.True(m[6, 22]);
        Assert.False(m[5, 22]);
        Assert.True(m[4, 22]);
        Assert.True(m[22, 6]);
        Assert.False(m[22, 5]);
        Assert.True(m[22, 4]);
    }

    private static byte[] ReadFirstDataBytes(bool[,] m, int n, int mask, int count)
    {
        // Version 1-6: mark function modules via standard positions around top-right / bottom-right corner where first bytes live
        var result = new List<byte>();
        int curByte = 0, curBits = 0;
        bool upward = true;

        for (int right = n - 1; right >= 1 && result.Count < count; right -= 2)
        {
            if (right == 6) right = 5;
            for (int vert = 0; vert < n && result.Count < count; vert++)
            {
                int y = upward ? (n - 1 - vert) : vert;
                for (int dx = 0; dx < 2 && result.Count < count; dx++)
                {
                    int x = right - dx;
                    if (IsReservedV1ToV6(n, x, y)) continue;
                    bool bit = m[y, x] ^ ShouldInvert(mask, x, y);
                    curByte = (curByte << 1) | (bit ? 1 : 0);
                    curBits++;
                    if (curBits == 8)
                    {
                        result.Add((byte)curByte);
                        curByte = 0;
                        curBits = 0;
                    }
                }
            }
            upward = !upward;
        }
        return result.ToArray();
    }

    private static bool IsReservedV1ToV6(int n, int x, int y)
    {
        if (x < 9 && y < 9) return true;
        if (x >= n - 8 && y < 9) return true;
        if (x < 9 && y >= n - 8) return true;
        if (x == 6 || y == 6) return true;
        if (n >= 25)
        {
            int c = n - 7;
            if (Math.Abs(x - c) <= 2 && Math.Abs(y - c) <= 2) return true;
        }
        return false;
    }

    private static bool ShouldInvert(int mask, int x, int y) => mask switch
    {
        0 => ((x + y) & 1) == 0,
        1 => (y & 1) == 0,
        2 => (x % 3) == 0,
        3 => ((x + y) % 3) == 0,
        4 => (((y / 2) + (x / 3)) & 1) == 0,
        5 => ((x * y) % 2 + (x * y) % 3) == 0,
        6 => ((((x * y) % 2) + ((x * y) % 3)) & 1) == 0,
        7 => ((((x + y) % 2) + ((x * y) % 3)) & 1) == 0,
        _ => false
    };
}
