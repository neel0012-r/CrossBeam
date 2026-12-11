using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace CrossBeam.Tools
{
    internal static class ProcessCustomIcons
    {
        public static int Main(string[] args)
        {
            if (args.Length < 2)
            {
                Console.WriteLine("Usage: ProcessCustomIcons.exe <inputPng> <assetsDir>");
                return 1;
            }

            string inputPath = args[0];
            string assetsDir = args[1];
            Directory.CreateDirectory(assetsDir);

            using (Bitmap srcRaw = new Bitmap(inputPath))
            using (Bitmap glyphMask = ExtractCleanGlyphBitmap(srcRaw))
            {
                // 1. App Icons (squircle dark obsidian + crisp centered white CB mark)
                using (Bitmap app512 = RenderAppSquircle(glyphMask, 512, rounded: true))
                using (Bitmap app192 = RenderAppSquircle(glyphMask, 192, rounded: true))
                using (Bitmap apple180 = RenderAppSquircle(glyphMask, 180, rounded: false))
                {
                    app512.Save(Path.Combine(assetsDir, "icon-512.png"), ImageFormat.Png);
                    app192.Save(Path.Combine(assetsDir, "icon-192.png"), ImageFormat.Png);
                    apple180.Save(Path.Combine(assetsDir, "apple-touch-icon.png"), ImageFormat.Png);
                }

                // Multi-size App .ico (PNG frames inside ICO container)
                WriteMultiSizeIco(
                    Path.Combine(assetsDir, "CrossBeam.ico"),
                    new int[] { 16, 24, 32, 48, 64, 128, 256 },
                    delegate(int sz) { return RenderAppSquircle(glyphMask, sz, rounded: true); });

                // 2. Tray Icon (transparent background, ONLY white CB glyph!)
                using (Bitmap trayPreview = RenderTransparentTrayGlyph(glyphMask, 128))
                {
                    trayPreview.Save(Path.Combine(assetsDir, "tray-preview.png"), ImageFormat.Png);
                }

                WriteMultiSizeIco(
                    Path.Combine(assetsDir, "tray.ico"),
                    new int[] { 16, 20, 24, 32, 48, 64 },
                    delegate(int sz) { return RenderTransparentTrayGlyph(glyphMask, sz); });
            }

            Console.WriteLine("Generated CrossBeam.ico, tray.ico, icon-512.png, icon-192.png, apple-touch-icon.png");
            return 0;
        }

        private static Bitmap ExtractCleanGlyphBitmap(Bitmap src)
        {
            int w = src.Width;
            int h = src.Height;

            // Clear stray white outer frame pixels (within outer 5% border) so only central CB mark remains
            int borderX = Math.Max(4, (int)(w * 0.05));
            int borderY = Math.Max(4, (int)(h * 0.05));

            byte[,] alpha = new byte[w, h];
            int minX = w, minY = h, maxX = -1, maxY = -1;

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (x < borderX || x >= w - borderX || y < borderY || y >= h - borderY)
                        continue;

                    Color c = src.GetPixel(x, y);
                    double lum = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) * (c.A / 255.0);
                    if (lum <= 24.0)
                        continue;

                    // Map luminance smoothly to anti-aliased pure-white alpha
                    double norm = (lum - 24.0) / 185.0;
                    if (norm < 0.0) norm = 0.0;
                    if (norm > 1.0) norm = 1.0;
                    byte a = (byte)Math.Round(norm * 255.0);
                    alpha[x, y] = a;

                    if (a > 40)
                    {
                        if (x < minX) minX = x;
                        if (y < minY) minY = y;
                        if (x > maxX) maxX = x;
                        if (y > maxY) maxY = y;
                    }
                }
            }

            if (maxX <= minX || maxY <= minY)
                throw new InvalidOperationException("Could not detect white CB glyph inside source image.");

            int cw = maxX - minX + 1;
            int ch = maxY - minY + 1;
            int side = Math.Max(cw, ch);
            int pad = Math.Max(2, side / 32);
            int outSide = side + pad * 2;
            int offX = (outSide - cw) / 2;
            int offY = (outSide - ch) / 2;

            Bitmap clean = new Bitmap(outSide, outSide, PixelFormat.Format32bppArgb);
            for (int y = 0; y < ch; y++)
            {
                for (int x = 0; x < cw; x++)
                {
                    byte a = alpha[minX + x, minY + y];
                    if (a > 0)
                        clean.SetPixel(offX + x, offY + y, Color.FromArgb(a, 255, 255, 255));
                }
            }
            return clean;
        }

        private static Bitmap RenderAppSquircle(Bitmap glyphMask, int size, bool rounded)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                if (rounded)
                {
                    float margin = size <= 48 ? 0.5f : Math.Max(0.5f, size * 0.01f);
                    float box = size - margin * 2f;
                    float rad = size * 0.22f;
                    using (GraphicsPath path = CreateRoundedRect(margin, margin, box, box, rad))
                    using (SolidBrush bg = new SolidBrush(Color.FromArgb(255, 13, 19, 31)))
                    {
                        g.FillPath(bg, path);
                    }
                    if (size >= 24)
                    {
                        using (GraphicsPath rimPath = CreateRoundedRect(margin + 0.5f, margin + 0.5f, box - 1f, box - 1f, rad))
                        using (Pen rim = new Pen(Color.FromArgb(88, 148, 163, 184), Math.Max(1f, size / 220f)))
                        {
                            g.DrawPath(rim, rimPath);
                        }
                    }
                }
                else
                {
                    g.Clear(Color.FromArgb(255, 13, 19, 31));
                }

                float glyphScale = rounded ? (size <= 48 ? 0.77f : 0.73f) : 0.75f;
                float gw = size * glyphScale;
                float gx = (size - gw) / 2f;
                float gy = (size - gw) / 2f;
                g.DrawImage(glyphMask, new RectangleF(gx, gy, gw, gw));
            }
            return bmp;
        }

        private static Bitmap RenderTransparentTrayGlyph(Bitmap glyphMask, int size)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                float pad = Math.Max(1f, size * 0.06f);
                float gw = size - pad * 2f;
                g.DrawImage(glyphMask, new RectangleF(pad, pad, gw, gw));
            }
            return bmp;
        }

        private static GraphicsPath CreateRoundedRect(float x, float y, float w, float h, float r)
        {
            GraphicsPath p = new GraphicsPath();
            float d = r * 2f;
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private static void WriteMultiSizeIco(string outPath, int[] sizes, Func<int, Bitmap> renderer)
        {
            List<byte[]> pngFrames = new List<byte[]>();
            foreach (int sz in sizes)
            {
                using (Bitmap b = renderer(sz))
                using (MemoryStream ms = new MemoryStream())
                {
                    b.Save(ms, ImageFormat.Png);
                    pngFrames.Add(ms.ToArray());
                }
            }

            using (FileStream fs = File.Create(outPath))
            using (BinaryWriter bw = new BinaryWriter(fs))
            {
                bw.Write((ushort)0);
                bw.Write((ushort)1);
                bw.Write((ushort)sizes.Length);

                int dataOffset = 6 + sizes.Length * 16;
                for (int i = 0; i < sizes.Length; i++)
                {
                    int sz = sizes[i];
                    byte wByte = sz >= 256 ? (byte)0 : (byte)sz;
                    bw.Write(wByte);
                    bw.Write(wByte);
                    bw.Write((byte)0);
                    bw.Write((byte)0);
                    bw.Write((ushort)1);
                    bw.Write((ushort)32);
                    bw.Write((uint)pngFrames[i].Length);
                    bw.Write((uint)dataOffset);
                    dataOffset += pngFrames[i].Length;
                }

                for (int i = 0; i < pngFrames.Count; i++)
                    bw.Write(pngFrames[i]);
            }
        }
    }
}
