using System.Runtime.InteropServices;
using CrossBeam.Core.Edge;
using CrossBeam.Core.Models;
using CrossBeam.Worker.Native;

namespace CrossBeam.Worker.Edge;

/// <summary>
/// Pure unsafe native optical Liquid Glass shader operating directly on Win32 DIB pixels:
/// real live backdrop capture (paired with WDA_EXCLUDEFROMCAPTURE), zero-alloc buffer reuse,
/// sparse-hash change detection, 2-pass separable box blur, SDF curved meniscus refraction,
/// subtle chromatic rim dispersion, Fresnel specular highlights, and adaptive light/dark contrast.
/// Pure neutral crystal glass (no purple tint). Runs only during active drags (0% idle CPU).
/// </summary>
internal sealed class LiquidGlassRenderer : IDisposable
{
    private int _capX, _capY, _capW, _capH;
    private uint[]? _sharpBg;
    private uint[]? _blurBg;
    private uint[]? _tempBlur;
    private ulong _lastSignature;
    private float _avgLuminance = 40f;

    // Reused capture DIB so live 30fps refreshes do zero GDI/heap churn
    private nint _capMemDc;
    private nint _capDib;
    private nint _capOld;
    private nint _capBitsPtr;
    private int _capBufW;
    private int _capBufH;

    public bool HasBackdrop => _sharpBg is not null && _capW > 0 && _capH > 0;
    public bool IsLightBackdrop => _avgLuminance >= 142f;

    public void ClearBackdrop()
    {
        _lastSignature = 0;
        _capW = 0;
        _capH = 0;
    }

    /// <summary>
    /// Captures or live-refreshes the desktop region behind the glass capsule.
    /// Returns true if the region changed and was re-blurred, false if unchanged.
    /// </summary>
    public bool CaptureBackdrop(int x, int y, int w, int h, int blurRadius = 4, bool force = false)
    {
        w = Math.Clamp(w, 8, 420);
        h = Math.Clamp(h, 8, 420);

        bool geomChanged = _capX != x || _capY != y || _capW != w || _capH != h;
        _capX = x;
        _capY = y;
        _capW = w;
        _capH = h;

        EnsureCaptureBuffer(w, h);
        nint screenDc = Win32Interop.GetDC(nint.Zero);
        // SRCCOPY = 0x00CC0020 (WDA_EXCLUDEFROMCAPTURE prevents capturing the glass pill itself)
        Win32Interop.BitBlt(_capMemDc, 0, 0, w, h, screenDc, x, y, 0x00CC0020);
        Win32Interop.ReleaseDC(nint.Zero, screenDc);

        if (_capBitsPtr == nint.Zero || _sharpBg is null || _blurBg is null || _tempBlur is null)
            return false;

        int count = w * h;
        ulong sig = ComputeSparseSignature(_capBitsPtr, w, h);
        if (!force && !geomChanged && sig == _lastSignature)
            return false;
        _lastSignature = sig;

        unsafe
        {
            fixed (uint* pDst = _sharpBg)
            {
                Buffer.MemoryCopy((void*)_capBitsPtr, pDst, count * 4L, count * 4L);
            }
        }

        FastBoxBlur2Pass(_sharpBg, _tempBlur, _blurBg, w, h, Math.Clamp(blurRadius, 2, 8));

        double sumLum = 0;
        int samples = 0;
        for (int yy = 0; yy < h; yy += 4)
        {
            int row = yy * w;
            for (int xx = 0; xx < w; xx += 4)
            {
                uint c = _blurBg[row + xx];
                double r = (c >> 16) & 0xFF;
                double g = (c >> 8) & 0xFF;
                double b = c & 0xFF;
                sumLum += 0.2126 * r + 0.7152 * g + 0.0722 * b;
                samples++;
            }
        }
        _avgLuminance = samples > 0 ? (float)(sumLum / samples) : 40f;
        return true;
    }

    private void EnsureCaptureBuffer(int w, int h)
    {
        if (_capDib != nint.Zero && w <= _capBufW && h <= _capBufH && _capBufW == w && _capBufH == h)
            return;

        ReleaseCaptureDib();
        nint screenDc = Win32Interop.GetDC(nint.Zero);
        _capMemDc = Win32Interop.CreateCompatibleDC(screenDc);
        var bmi = new Win32Interop.BITMAPINFO
        {
            bmiHeader = new Win32Interop.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Win32Interop.BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h,
                biPlanes = 1,
                biBitCount = 32
            }
        };
        _capDib = Win32Interop.CreateDIBSection(_capMemDc, ref bmi, 0, out _capBitsPtr, nint.Zero, 0);
        _capOld = Win32Interop.SelectObject(_capMemDc, _capDib);
        Win32Interop.ReleaseDC(nint.Zero, screenDc);

        _capBufW = w;
        _capBufH = h;
        int count = w * h;
        _sharpBg = new uint[count];
        _blurBg = new uint[count];
        _tempBlur = new uint[count];
    }

    private static unsafe ulong ComputeSparseSignature(nint bitsPtr, int w, int h)
    {
        uint* p = (uint*)bitsPtr;
        ulong hash = 14695981039346656037UL;
        int stepX = Math.Max(1, w / 8);
        int stepY = Math.Max(1, h / 6);
        for (int y = 0; y < h; y += stepY)
        {
            int row = y * w;
            for (int x = 0; x < w; x += stepX)
            {
                hash ^= p[row + x] & 0x00FFFFFFu;
                hash *= 1099511628211UL;
            }
        }
        return hash;
    }

    public unsafe void RenderOpticalCapsule(
        nint dibBitsPtr,
        int winW, int winH,
        int dstX, int dstY,
        int ox, int oy, int cw, int ch,
        EdgeSide side,
        float radius,
        bool isExpanded,
        bool hoverHighlight)
    {
        if (dibBitsPtr == nint.Zero || winW <= 0 || winH <= 0)
            return;

        float bezelDepth = isExpanded ? Math.Clamp(Math.Min(cw, ch) * 0.24f, 9f, 20f) : Math.Clamp(Math.Min(cw, ch) * 0.55f, 4f, 8f);
        float refractMax = isExpanded ? 11.0f : 5.5f;
        float dispPx = isExpanded ? 1.8f : 0.9f;
        bool lightBg = IsLightBackdrop;
        bool hasBg = HasBackdrop;

        // Extend virtual SDF past the screen-docked edge so there is zero diagonal miter crease or bezel wall line
        float dockExt = bezelDepth + radius + 14f;
        float sdfLeft = side == EdgeSide.Left ? ox - dockExt : ox;
        float sdfRight = side == EdgeSide.Right ? ox + cw + dockExt : ox + cw;
        float sdfTop = side == EdgeSide.Top ? oy - dockExt : oy;
        float sdfBottom = oy + ch;

        float halfW = Math.Max(1f, (sdfRight - sdfLeft) * 0.5f);
        float halfH = Math.Max(1f, (sdfBottom - sdfTop) * 0.5f);
        float cx = sdfLeft + halfW;
        float cy = sdfTop + halfH;

        uint* dst = (uint*)dibBitsPtr;
        int capX = _capX, capY = _capY, capW = _capW, capH = _capH;

        fixed (uint* sharpPtr = _sharpBg)
        fixed (uint* blurPtr = _blurBg)
        {
            for (int py = 0; py < winH; py++)
            {
                int rowOff = py * winW;
                float dy = py + 0.5f - cy;
                for (int px = 0; px < winW; px++)
                {
                    bool offScreenEdge =
                        (side == EdgeSide.Right && px >= ox + cw) ||
                        (side == EdgeSide.Left && px < ox) ||
                        (side == EdgeSide.Top && py < oy);
                    if (offScreenEdge)
                    {
                        dst[rowOff + px] = 0u;
                        continue;
                    }

                    float dx = px + 0.5f - cx;
                    float sd = SignedDistRoundedBox(dx, dy, halfW, halfH, radius);

                    if (sd >= 1.0f)
                    {
                        if (sd < 9.5f)
                        {
                            // Clean neutral ambient contact shadow (no colored halo)
                            float sh = MathF.Exp(-sd * 0.36f) * (hoverHighlight ? 0.30f : (isExpanded ? 0.25f : 0.18f));
                            uint a = (uint)Math.Clamp((int)(sh * 255f), 0, 255);
                            dst[rowOff + px] = a << 24;
                        }
                        else
                        {
                            dst[rowOff + px] = 0u;
                        }
                        continue;
                    }

                    float cov = Math.Clamp(0.5f - sd, 0f, 1f);
                    float edgeT = Math.Clamp(-sd / bezelDepth, 0f, 1f); // 0 = rim, 1 = deep interior
                    float meniscus = MathF.Pow(1f - edgeT, 2.2f);

                    ComputeNormal(dx, dy, halfW, halfH, radius, out float nx, out float ny);

                    float brR, brG, brB;
                    if (hasBg && sharpPtr != null && blurPtr != null)
                    {
                        float sxBase = (dstX + px) - capX;
                        float syBase = (dstY + py) - capY;

                        float shift = meniscus * refractMax;
                        float rx = sxBase - nx * (shift + dispPx * meniscus);
                        float ry = syBase - ny * (shift + dispPx * meniscus);
                        float gx = sxBase - nx * shift;
                        float gy = syBase - ny * shift;
                        float bx = sxBase - nx * (shift - dispPx * meniscus);
                        float by = syBase - ny * (shift - dispPx * meniscus);

                        // Crystal-clear refracted rim transitioning to silky frosted interior
                        float blurMix = Math.Clamp(edgeT * 1.1f + 0.20f, 0f, 0.90f);
                        float rSharp = SampleCh(sharpPtr, capW, capH, rx, ry, 16);
                        float gSharp = SampleCh(sharpPtr, capW, capH, gx, gy, 8);
                        float bSharp = SampleCh(sharpPtr, capW, capH, bx, by, 0);

                        float rBlur = SampleCh(blurPtr, capW, capH, gx, gy, 16);
                        float gBlur = SampleCh(blurPtr, capW, capH, gx, gy, 8);
                        float bBlur = SampleCh(blurPtr, capW, capH, gx, gy, 0);

                        brR = rSharp * (1f - blurMix) + rBlur * blurMix;
                        brG = gSharp * (1f - blurMix) + gBlur * blurMix;
                        brB = bSharp * (1f - blurMix) + bBlur * blurMix;
                    }
                    else
                    {
                        brR = 32f; brG = 34f; brB = 38f;
                    }

                    // Pure neutral Apple-style Liquid Glass tint (ZERO purple!)
                    float tintAlpha;
                    float tR, tG, tB;
                    if (hoverHighlight)
                    {
                        // Subtle bright crystal frosted elevation when dragging a file over the pill
                        tintAlpha = lightBg ? 0.36f : 0.26f;
                        tR = 250f; tG = 251f; tB = 253f;
                    }
                    else if (lightBg)
                    {
                        tintAlpha = isExpanded ? 0.28f : 0.24f;
                        tR = 248f; tG = 250f; tB = 252f;
                    }
                    else
                    {
                        tintAlpha = isExpanded ? 0.22f : 0.20f;
                        tR = 28f; tG = 30f; tB = 34f;
                    }

                    float outR = brR * (1f - tintAlpha) + tR * tintAlpha;
                    float outG = brG * (1f - tintAlpha) + tG * tintAlpha;
                    float outB = brB * (1f - tintAlpha) + tB * tintAlpha;

                    // Subtle top-down neutral glass gloss
                    float gradY = Math.Clamp(0.5f - (dy / (halfH * 2f)), 0f, 1f);
                    float sheen = gradY * (hoverHighlight ? 16f : 11f);
                    outR += sheen; outG += sheen; outB += sheen;

                    // Dual-layer neutral Fresnel meniscus specular catchlights
                    float keyDot = Math.Clamp(-(nx * 0.60f + ny * 0.80f), 0f, 1f);
                    float bounceDot = Math.Clamp(nx * 0.55f + ny * 0.83f, 0f, 1f);
                    float wideRim = MathF.Pow(1f - edgeT, 3.0f) * (0.07f + keyDot * 0.18f + bounceDot * 0.10f);
                    float tightRim = MathF.Pow(1f - edgeT, 9.0f) * (0.14f + keyDot * 0.56f + bounceDot * 0.26f);
                    float spec = (wideRim + tightRim) * (hoverHighlight ? 1.25f : 1.0f);

                    outR += spec * 252f;
                    outG += spec * 253f;
                    outB += spec * 255f;

                    // Razor-clean frosted outer rim highlight (neutral white)
                    if (sd > -1.9f)
                    {
                        float rim = (1f - Math.Clamp(-sd / 1.9f, 0f, 1f)) * (0.36f + 0.44f * MathF.Max(keyDot, bounceDot * 0.75f));
                        float mix = Math.Clamp(rim * (hoverHighlight ? 0.72f : 0.54f), 0f, 0.85f);
                        outR = outR * (1f - mix) + 255f * mix;
                        outG = outG * (1f - mix) + 255f * mix;
                        outB = outB * (1f - mix) + 255f * mix;
                    }

                    uint aByte = (uint)Math.Clamp((int)(cov * 255f), 0, 255);
                    dst[rowOff + px] = Premultiply(
                        aByte,
                        Math.Clamp((int)outR, 0, 255),
                        Math.Clamp((int)outG, 0, 255),
                        Math.Clamp((int)outB, 0, 255));
                }
            }
        }
    }

    private static float SignedDistRoundedBox(float dx, float dy, float hw, float hh, float r)
    {
        float maxR = Math.Min(hw, hh);
        r = Math.Clamp(r, 0f, maxR);
        float qx = MathF.Abs(dx) - hw + r;
        float qy = MathF.Abs(dy) - hh + r;
        float ox = MathF.Max(qx, 0f);
        float oy = MathF.Max(qy, 0f);
        return MathF.Sqrt(ox * ox + oy * oy) + MathF.Min(MathF.Max(qx, qy), 0f) - r;
    }

    private static void ComputeNormal(float dx, float dy, float hw, float hh, float r, out float nx, out float ny)
    {
        const float eps = 0.6f;
        float gx = SignedDistRoundedBox(dx + eps, dy, hw, hh, r) - SignedDistRoundedBox(dx - eps, dy, hw, hh, r);
        float gy = SignedDistRoundedBox(dx, dy + eps, hw, hh, r) - SignedDistRoundedBox(dx, dy - eps, hw, hh, r);
        float len = MathF.Sqrt(gx * gx + gy * gy);
        if (len > 1e-4f)
        {
            nx = gx / len;
            ny = gy / len;
        }
        else
        {
            nx = 0f;
            ny = -1f;
        }
    }

    private static unsafe float SampleCh(uint* buf, int w, int h, float fx, float fy, int shift)
    {
        int x = Math.Clamp((int)MathF.Round(fx), 0, w - 1);
        int y = Math.Clamp((int)MathF.Round(fy), 0, h - 1);
        return (buf[y * w + x] >> shift) & 0xFF;
    }

    private static uint Premultiply(uint a, int r, int g, int b)
    {
        if (a == 0) return 0u;
        if (a == 255) return 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
        uint pr = (uint)((r * (int)a + 127) / 255);
        uint pg = (uint)((g * (int)a + 127) / 255);
        uint pb = (uint)((b * (int)a + 127) / 255);
        return (a << 24) | (pr << 16) | (pg << 8) | pb;
    }

    private static void FastBoxBlur2Pass(uint[] src, uint[] temp, uint[] dst, int w, int h, int radius)
    {
        BoxBlurH(src, temp, w, h, radius);
        BoxBlurV(temp, dst, w, h, radius);
        BoxBlurH(dst, temp, w, h, radius);
        BoxBlurV(temp, dst, w, h, radius);
    }

    private static void BoxBlurH(uint[] src, uint[] dst, int w, int h, int r)
    {
        int diam = r * 2 + 1;
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            int sr = 0, sg = 0, sb = 0;
            for (int x = -r; x <= r; x++)
            {
                uint c = src[row + Math.Clamp(x, 0, w - 1)];
                sr += (int)((c >> 16) & 0xFF);
                sg += (int)((c >> 8) & 0xFF);
                sb += (int)(c & 0xFF);
            }
            for (int x = 0; x < w; x++)
            {
                dst[row + x] = 0xFF000000u | ((uint)(sr / diam) << 16) | ((uint)(sg / diam) << 8) | (uint)(sb / diam);
                uint addC = src[row + Math.Min(x + r + 1, w - 1)];
                uint subC = src[row + Math.Max(x - r, 0)];
                sr += (int)((addC >> 16) & 0xFF) - (int)((subC >> 16) & 0xFF);
                sg += (int)((addC >> 8) & 0xFF) - (int)((subC >> 8) & 0xFF);
                sb += (int)(addC & 0xFF) - (int)(subC & 0xFF);
            }
        }
    }

    private static void BoxBlurV(uint[] src, uint[] dst, int w, int h, int r)
    {
        int diam = r * 2 + 1;
        for (int x = 0; x < w; x++)
        {
            int sr = 0, sg = 0, sb = 0;
            for (int y = -r; y <= r; y++)
            {
                uint c = src[Math.Clamp(y, 0, h - 1) * w + x];
                sr += (int)((c >> 16) & 0xFF);
                sg += (int)((c >> 8) & 0xFF);
                sb += (int)(c & 0xFF);
            }
            for (int y = 0; y < h; y++)
            {
                dst[y * w + x] = 0xFF000000u | ((uint)(sr / diam) << 16) | ((uint)(sg / diam) << 8) | (uint)(sb / diam);
                uint addC = src[Math.Min(y + r + 1, h - 1) * w + x];
                uint subC = src[Math.Max(y - r, 0) * w + x];
                sr += (int)((addC >> 16) & 0xFF) - (int)((subC >> 16) & 0xFF);
                sg += (int)((addC >> 8) & 0xFF) - (int)((subC >> 8) & 0xFF);
                sb += (int)(addC & 0xFF) - (int)(subC & 0xFF);
            }
        }
    }

    private void ReleaseCaptureDib()
    {
        if (_capMemDc != nint.Zero)
        {
            if (_capOld != nint.Zero) Win32Interop.SelectObject(_capMemDc, _capOld);
            if (_capDib != nint.Zero) Win32Interop.DeleteObject(_capDib);
            Win32Interop.DeleteDC(_capMemDc);
        }
        _capMemDc = nint.Zero;
        _capDib = nint.Zero;
        _capOld = nint.Zero;
        _capBitsPtr = nint.Zero;
        _capBufW = 0;
        _capBufH = 0;
    }

    public void Dispose()
    {
        ClearBackdrop();
        ReleaseCaptureDib();
    }
}
