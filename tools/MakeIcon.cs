using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

internal static class MakeIcon
{
    private sealed class PngChunk
    {
        public int Size;
        public byte[] Data;
    }

    private static void Main(string[] args)
    {
        string outDir = args.Length > 0 ? args[0] : ".";
        Directory.CreateDirectory(outDir);

        using (var bmp512 = RenderIcon(512))
            bmp512.Save(Path.Combine(outDir, "icon-512.png"), ImageFormat.Png);

        using (var bmp192 = RenderIcon(192))
            bmp192.Save(Path.Combine(outDir, "icon-192.png"), ImageFormat.Png);

        using (var bmp180 = RenderIcon(180))
            bmp180.Save(Path.Combine(outDir, "apple-touch-icon.png"), ImageFormat.Png);

        SaveMultiSizeIco(Path.Combine(outDir, "CrossBeam.ico"), new[] { 16, 24, 32, 48, 64, 128, 256 });
        Console.WriteLine("Icons generated successfully.");
    }

    private static Bitmap RenderIcon(int size)
    {
        int hi = size * 2;
        using (var hiBmp = new Bitmap(hi, hi, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(hiBmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.Clear(Color.Transparent);

                float pad = hi * 0.05f;
                float box = hi - pad * 2f;
                float radius = hi * 0.22f;

                using (var squircle = RoundedRect(pad, pad, box, box, radius))
                {
                    using (var bgBrush = new LinearGradientBrush(
                        new PointF(pad, pad),
                        new PointF(pad + box, pad + box),
                        Color.FromArgb(255, 16, 25, 44),
                        Color.FromArgb(255, 10, 15, 28)))
                    {
                        g.FillPath(bgBrush, squircle);
                    }

                    g.SetClip(squircle);
                    using (var glowPath = new GraphicsPath())
                    {
                        glowPath.AddEllipse(hi * 0.42f, hi * 0.06f, hi * 0.72f, hi * 0.88f);
                        using (var pgb = new PathGradientBrush(glowPath))
                        {
                            pgb.CenterColor = Color.FromArgb(115, 56, 189, 248);
                            pgb.SurroundColors = new[] { Color.FromArgb(0, 56, 189, 248) };
                            g.FillPath(pgb, glowPath);
                        }
                    }
                    g.ResetClip();

                    using (var borderPen = new Pen(Color.FromArgb(46, 255, 255, 255), Math.Max(2f, hi * 0.008f)))
                    {
                        g.DrawPath(borderPen, squircle);
                    }
                }

                float barW = hi * 0.088f;
                float barH = hi * 0.56f;
                float barX = hi * 0.725f;
                float barY = (hi - barH) * 0.5f;
                using (var barPath = RoundedRect(barX, barY, barW, barH, barW * 0.5f))
                using (var barBrush = new LinearGradientBrush(
                    new PointF(barX, barY),
                    new PointF(barX, barY + barH),
                    Color.FromArgb(255, 56, 189, 248),
                    Color.FromArgb(255, 99, 102, 241)))
                {
                    g.FillPath(barBrush, barPath);
                }

                float cy = hi * 0.5f;
                float shaftX1 = hi * 0.21f;
                float shaftX2 = hi * 0.61f;
                float stroke = Math.Max(4f, hi * 0.082f);

                using (var arrowPen = new Pen(Color.White, stroke))
                {
                    arrowPen.StartCap = LineCap.Round;
                    arrowPen.EndCap = LineCap.Round;
                    arrowPen.LineJoin = LineJoin.Round;

                    using (var trailBrush = new SolidBrush(Color.FromArgb(120, 186, 230, 253)))
                    {
                        float dotD = stroke * 0.85f;
                        g.FillEllipse(trailBrush, shaftX1 - dotD * 0.5f, cy - dotD * 0.5f, dotD, dotD);
                    }

                    float lineStart = shaftX1 + stroke * 1.45f;
                    g.DrawLine(arrowPen, lineStart, cy, shaftX2, cy);

                    float headSize = hi * 0.145f;
                    g.DrawLines(arrowPen, new[]
                    {
                        new PointF(shaftX2 - headSize * 0.88f, cy - headSize),
                        new PointF(shaftX2, cy),
                        new PointF(shaftX2 - headSize * 0.88f, cy + headSize)
                    });
                }
            }

            var finalBmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var gf = Graphics.FromImage(finalBmp))
            {
                gf.InterpolationMode = InterpolationMode.HighQualityBicubic;
                gf.SmoothingMode = SmoothingMode.HighQuality;
                gf.PixelOffsetMode = PixelOffsetMode.HighQuality;
                gf.DrawImage(hiBmp, new Rectangle(0, 0, size, size));
            }
            return finalBmp;
        }
    }

    private static GraphicsPath RoundedRect(float x, float y, float w, float h, float r)
    {
        float d = r * 2f;
        var p = new GraphicsPath();
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private static void SaveMultiSizeIco(string icoPath, int[] sizes)
    {
        var pngChunks = new List<PngChunk>();
        foreach (int sz in sizes)
        {
            using (var bmp = RenderIcon(sz))
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                pngChunks.Add(new PngChunk { Size = sz, Data = ms.ToArray() });
            }
        }

        using (var fs = new FileStream(icoPath, FileMode.Create, FileAccess.Write))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write((ushort)0);
            bw.Write((ushort)1);
            bw.Write((ushort)pngChunks.Count);

            int offset = 6 + pngChunks.Count * 16;
            foreach (var chunk in pngChunks)
            {
                bw.Write((byte)(chunk.Size >= 256 ? 0 : chunk.Size));
                bw.Write((byte)(chunk.Size >= 256 ? 0 : chunk.Size));
                bw.Write((byte)0);
                bw.Write((byte)0);
                bw.Write((ushort)1);
                bw.Write((ushort)32);
                bw.Write(chunk.Data.Length);
                bw.Write(offset);
                offset += chunk.Data.Length;
            }

            foreach (var chunk in pngChunks)
                bw.Write(chunk.Data);
        }
    }
}
