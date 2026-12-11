using System.Text;

namespace CrossBeam.Core.Qr;

/// <summary>Zero-dependency ISO/IEC 18004 QR Code encoder (Byte mode, ECC Level M, Versions 1-10).</summary>
public static class QrMatrixEncoder
{
    private readonly record struct VersionSpec(
        int Version,
        int DataCodewords,
        int EcPerBlock,
        int Group1Blocks,
        int Group1Data,
        int Group2Blocks,
        int Group2Data,
        int[] AlignmentCenters);

    private static readonly VersionSpec[] Specs =
    [
        new(1, 16, 10, 1, 16, 0, 0, []),
        new(2, 28, 16, 1, 28, 0, 0, [6, 18]),
        new(3, 44, 26, 1, 44, 0, 0, [6, 22]),
        new(4, 64, 18, 2, 32, 0, 0, [6, 26]),
        new(5, 86, 24, 2, 43, 0, 0, [6, 30]),
        new(6, 108, 16, 4, 27, 0, 0, [6, 34]),
        new(7, 124, 18, 4, 31, 0, 0, [6, 22, 38]),
        new(8, 154, 22, 2, 38, 2, 39, [6, 24, 42]),
        new(9, 182, 22, 3, 36, 2, 37, [6, 26, 46]),
        new(10, 216, 26, 4, 43, 1, 44, [6, 28, 50])
    ];

    private static readonly byte[] GfExp = new byte[512];
    private static readonly byte[] GfLog = new byte[256];

    static QrMatrixEncoder()
    {
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            GfExp[i] = (byte)x;
            GfLog[x] = (byte)i;
            x <<= 1;
            if ((x & 0x100) != 0)
                x ^= 0x11D;
        }
        for (int i = 255; i < 512; i++)
            GfExp[i] = GfExp[i - 255];
    }

    public static bool[,] Encode(string payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        byte[] dataBytes = Encoding.UTF8.GetBytes(payload);
        var spec = SelectVersion(dataBytes.Length);
        int size = 17 + 4 * spec.Version;

        byte[] codewords = BuildCodewords(dataBytes, spec);
        bool[,] bestMatrix = new bool[size, size];
        int bestPenalty = int.MaxValue;

        for (int mask = 0; mask < 8; mask++)
        {
            var modules = new bool[size, size];
            var reserved = new bool[size, size];
            DrawFunctionPatterns(modules, reserved, spec);
            PlaceDataBits(modules, reserved, codewords, mask);
            DrawFormatInfo(modules, mask);
            if (spec.Version >= 7)
                DrawVersionInfo(modules, spec.Version);

            int penalty = ComputePenalty(modules);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMatrix = modules;
            }
        }

        return bestMatrix;
    }

    public static string ToSvg(string payload, int modulePixels = 6, int quietModules = 2)
    {
        var matrix = Encode(payload);
        int n = matrix.GetLength(0);
        int total = (n + quietModules * 2) * modulePixels;

        var sb = new StringBuilder();
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {total} {total}\" shape-rendering=\"crispEdges\">");
        sb.Append($"<rect width=\"{total}\" height=\"{total}\" fill=\"#FFFFFF\"/>");
        sb.Append("<path fill=\"#0D1117\" d=\"");
        for (int y = 0; y < n; y++)
        {
            for (int x = 0; x < n; x++)
            {
                if (!matrix[y, x])
                    continue;
                int px = (x + quietModules) * modulePixels;
                int py = (y + quietModules) * modulePixels;
                sb.Append($"M{px},{py}h{modulePixels}v{modulePixels}h-{modulePixels}z");
            }
        }
        sb.Append("\"/></svg>");
        return sb.ToString();
    }

    private static VersionSpec SelectVersion(int byteCount)
    {
        foreach (var spec in Specs)
        {
            int headerBits = 4 + (spec.Version >= 10 ? 16 : 8);
            int capacityBits = spec.DataCodewords * 8;
            if (headerBits + byteCount * 8 <= capacityBits)
                return spec;
        }
        throw new ArgumentException("QR payload exceeds Version 10 ECC-M capacity.", nameof(byteCount));
    }

    private static byte[] BuildCodewords(byte[] input, VersionSpec spec)
    {
        var bits = new List<bool>(spec.DataCodewords * 8);
        AppendBits(bits, 0b0100, 4); // Byte mode
        AppendBits(bits, input.Length, spec.Version >= 10 ? 16 : 8);
        foreach (byte b in input)
            AppendBits(bits, b, 8);

        int maxBits = spec.DataCodewords * 8;
        int terminator = Math.Min(4, maxBits - bits.Count);
        AppendBits(bits, 0, terminator);
        while (bits.Count % 8 != 0)
            bits.Add(false);

        var data = new byte[spec.DataCodewords];
        int byteIndex = 0;
        for (int i = 0; i < bits.Count; i += 8)
        {
            byte val = 0;
            for (int b = 0; b < 8; b++)
                if (bits[i + b]) val |= (byte)(1 << (7 - b));
            data[byteIndex++] = val;
        }

        byte[] pad = [0xEC, 0x11];
        for (int p = 0; byteIndex < data.Length; p++)
            data[byteIndex++] = pad[p & 1];

        var dataBlocks = new List<byte[]>();
        var ecBlocks = new List<byte[]>();
        int offset = 0;
        for (int i = 0; i < spec.Group1Blocks; i++)
        {
            var blk = data[offset..(offset + spec.Group1Data)];
            offset += spec.Group1Data;
            dataBlocks.Add(blk);
            ecBlocks.Add(ComputeReedSolomon(blk, spec.EcPerBlock));
        }
        for (int i = 0; i < spec.Group2Blocks; i++)
        {
            var blk = data[offset..(offset + spec.Group2Data)];
            offset += spec.Group2Data;
            dataBlocks.Add(blk);
            ecBlocks.Add(ComputeReedSolomon(blk, spec.EcPerBlock));
        }

        var interleaved = new List<byte>(spec.DataCodewords + ecBlocks.Count * spec.EcPerBlock);
        int maxDataLen = dataBlocks.Max(b => b.Length);
        for (int i = 0; i < maxDataLen; i++)
            foreach (var blk in dataBlocks)
                if (i < blk.Length) interleaved.Add(blk[i]);

        for (int i = 0; i < spec.EcPerBlock; i++)
            foreach (var ec in ecBlocks)
                interleaved.Add(ec[i]);

        return interleaved.ToArray();
    }

    private static byte[] ComputeReedSolomon(byte[] data, int ecCount)
    {
        var gen = BuildGeneratorPoly(ecCount);
        var rem = new byte[ecCount];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, ecCount - 1);
            rem[ecCount - 1] = 0;
            for (int j = 0; j < ecCount; j++)
                rem[j] ^= GfMultiply(gen[j + 1], factor);
        }
        return rem;
    }

    private static byte[] BuildGeneratorPoly(int degree)
    {
        var poly = new byte[degree + 1];
        poly[0] = 1;
        for (int i = 0; i < degree; i++)
        {
            byte root = GfExp[i];
            for (int j = i + 1; j >= 1; j--)
                poly[j] = (byte)(poly[j] ^ GfMultiply(poly[j - 1], root));
        }
        return poly;
    }

    private static byte GfMultiply(byte a, byte b) =>
        (a == 0 || b == 0) ? (byte)0 : GfExp[GfLog[a] + GfLog[b]];

    private static void AppendBits(List<bool> list, int val, int bitCount)
    {
        for (int i = bitCount - 1; i >= 0; i--)
            list.Add(((val >> i) & 1) != 0);
    }

    private static void DrawFunctionPatterns(bool[,] modules, bool[,] reserved, VersionSpec spec)
    {
        int n = modules.GetLength(0);
        DrawFinder(modules, reserved, 0, 0);
        DrawFinder(modules, reserved, n - 7, 0);
        DrawFinder(modules, reserved, 0, n - 7);

        // Timing patterns
        for (int i = 8; i < n - 8; i++)
        {
            bool dark = (i & 1) == 0;
            SetReserved(modules, reserved, i, 6, dark);
            SetReserved(modules, reserved, 6, i, dark);
        }

        // Alignment patterns (skip only the 3 finder corners, allowing overlap with timing strips)
        foreach (int cy in spec.AlignmentCenters)
        {
            foreach (int cx in spec.AlignmentCenters)
            {
                if ((cx <= 7 && cy <= 7) || (cx >= n - 8 && cy <= 7) || (cx <= 7 && cy >= n - 8))
                    continue;
                DrawAlignment(modules, reserved, cx, cy);
            }
        }

        // Reserve format info strips
        for (int i = 0; i < 9; i++)
        {
            if (i != 6)
            {
                reserved[8, i] = true;
                reserved[i, 8] = true;
            }
        }
        for (int i = 0; i < 8; i++)
        {
            reserved[8, n - 1 - i] = true;
            reserved[n - 1 - i, 8] = true;
        }
        SetReserved(modules, reserved, 8, n - 8, true); // Dark module

        if (spec.Version >= 7)
        {
            for (int i = 0; i < 6; i++)
            {
                for (int j = 0; j < 3; j++)
                {
                    reserved[i, n - 11 + j] = true;
                    reserved[n - 11 + j, i] = true;
                }
            }
        }
    }

    private static void DrawFinder(bool[,] modules, bool[,] reserved, int startX, int startY)
    {
        int n = modules.GetLength(0);
        for (int dy = -1; dy <= 7; dy++)
        {
            for (int dx = -1; dx <= 7; dx++)
            {
                int x = startX + dx;
                int y = startY + dy;
                if (x < 0 || y < 0 || x >= n || y >= n)
                    continue;

                bool inBox = dx >= 0 && dx <= 6 && dy >= 0 && dy <= 6;
                bool dark = inBox && (dx == 0 || dx == 6 || dy == 0 || dy == 6 || (dx >= 2 && dx <= 4 && dy >= 2 && dy <= 4));
                SetReserved(modules, reserved, x, y, dark);
            }
        }
    }

    private static void DrawAlignment(bool[,] modules, bool[,] reserved, int cx, int cy)
    {
        for (int dy = -2; dy <= 2; dy++)
        {
            for (int dx = -2; dx <= 2; dx++)
            {
                bool dark = Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1;
                SetReserved(modules, reserved, cx + dx, cy + dy, dark);
            }
        }
    }

    private static void PlaceDataBits(bool[,] modules, bool[,] reserved, byte[] codewords, int mask)
    {
        int n = modules.GetLength(0);
        int bitIdx = 0;
        int totalBits = codewords.Length * 8;
        bool upward = true;

        for (int right = n - 1; right >= 1; right -= 2)
        {
            if (right == 6)
                right = 5;

            for (int vert = 0; vert < n; vert++)
            {
                int y = upward ? (n - 1 - vert) : vert;
                for (int dx = 0; dx < 2; dx++)
                {
                    int x = right - dx;
                    if (reserved[y, x])
                        continue;

                    bool bit = false;
                    if (bitIdx < totalBits)
                    {
                        bit = ((codewords[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                        bitIdx++;
                    }
                    if (ShouldInvertMask(mask, x, y))
                        bit = !bit;
                    modules[y, x] = bit;
                }
            }
            upward = !upward;
        }
    }

    private static bool ShouldInvertMask(int mask, int x, int y) => mask switch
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

    private static void DrawFormatInfo(bool[,] modules, int mask)
    {
        int n = modules.GetLength(0);
        // ECC Level M = 00
        int data = (0b00 << 3) | mask;
        int rem = data;
        for (int i = 0; i < 10; i++)
            rem = (rem << 1) ^ (((rem >> 9) != 0) ? 0x537 : 0);
        int bits = ((data << 10) | rem) ^ 0x5412;

        for (int k = 0; k < 15; k++)
        {
            bool bit = ((bits >> (14 - k)) & 1) != 0;

            if (k < 6)
                modules[8, k] = bit;
            else if (k == 6)
                modules[8, 7] = bit;
            else if (k == 7)
                modules[8, 8] = bit;
            else if (k == 8)
                modules[7, 8] = bit;
            else
                modules[14 - k, 8] = bit;

            if (k < 7)
                modules[n - 1 - k, 8] = bit;
            else
                modules[8, n - 15 + k] = bit;
        }
    }

    private static void DrawVersionInfo(bool[,] modules, int version)
    {
        int n = modules.GetLength(0);
        int rem = version;
        for (int i = 0; i < 12; i++)
            rem = (rem << 1) ^ (((rem >> 11) != 0) ? 0x1F25 : 0);
        int bits = (version << 12) | rem;

        for (int i = 0; i < 18; i++)
        {
            bool bit = ((bits >> i) & 1) != 0;
            int a = n - 11 + (i % 3);
            int b = i / 3;
            modules[b, a] = bit;
            modules[a, b] = bit;
        }
    }

    private static void SetReserved(bool[,] modules, bool[,] reserved, int x, int y, bool dark)
    {
        modules[y, x] = dark;
        reserved[y, x] = true;
    }

    private static int ComputePenalty(bool[,] m)
    {
        int n = m.GetLength(0);
        int penalty = 0;

        for (int y = 0; y < n; y++)
        {
            int run = 1;
            for (int x = 1; x < n; x++)
            {
                if (m[y, x] == m[y, x - 1])
                {
                    run++;
                    if (run == 5) penalty += 3;
                    else if (run > 5) penalty++;
                }
                else run = 1;
            }
        }
        for (int x = 0; x < n; x++)
        {
            int run = 1;
            for (int y = 1; y < n; y++)
            {
                if (m[y, x] == m[y - 1, x])
                {
                    run++;
                    if (run == 5) penalty += 3;
                    else if (run > 5) penalty++;
                }
                else run = 1;
            }
        }
        for (int y = 0; y < n - 1; y++)
        {
            for (int x = 0; x < n - 1; x++)
            {
                bool c = m[y, x];
                if (c == m[y, x + 1] && c == m[y + 1, x] && c == m[y + 1, x + 1])
                    penalty += 3;
            }
        }
        return penalty;
    }
}
