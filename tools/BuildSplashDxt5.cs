using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

internal static class BuildSplashDxt5
{
    private static ushort To565(int r, int g, int b)
    {
        int r5 = (r * 31 + 127) / 255;
        int g6 = (g * 63 + 127) / 255;
        int b5 = (b * 31 + 127) / 255;
        return (ushort)((r5 << 11) | (g6 << 5) | b5);
    }

    private static void EncodeDxt5Block(byte[,] rgba, int bx, int by, int width, int height, byte[] dst, int dstOff)
    {
        int[] pr = new int[16];
        int[] pg = new int[16];
        int[] pb = new int[16];
        int[] pa = new int[16];

        int minA = 255, maxA = 0;
        int minLum = int.MaxValue, maxLum = int.MinValue;
        int minIdx = 0, maxIdx = 0;
        bool hasOpaque = false;

        for (int py = 0; py < 4; py++)
        {
            int srcY = Math.Min(height - 1, by * 4 + py);
            int unityRow = (height - 1) - srcY;
            for (int px = 0; px < 4; px++)
            {
                int srcX = Math.Min(width - 1, bx * 4 + px);
                int i = py * 4 + px;
                // Unity origin bottom-left: py=0 is bottom row of the 4x4 block in flipped coords
                int readY = Math.Min(height - 1, Math.Max(0, (height - 1) - (by * 4 + py)));
                byte a = rgba[srcX, readY * 4 + 3];
                byte r = rgba[srcX, readY * 4 + 0];
                byte g = rgba[srcX, readY * 4 + 1];
                byte b = rgba[srcX, readY * 4 + 2];
                pr[i] = r; pg[i] = g; pb[i] = b; pa[i] = a;
                if (a < minA) minA = a;
                if (a > maxA) maxA = a;
                if (a > 12)
                {
                    hasOpaque = true;
                    int lum = r * 30 + g * 59 + b * 11;
                    if (lum < minLum) { minLum = lum; minIdx = i; }
                    if (lum > maxLum) { maxLum = lum; maxIdx = i; }
                }
            }
        }

        // Alpha block
        dst[dstOff + 0] = (byte)maxA;
        dst[dstOff + 1] = (byte)minA;
        ulong abits = 0;
        if (maxA == minA)
        {
            abits = 0;
        }
        else
        {
            byte[] palA = new byte[8];
            palA[0] = (byte)maxA;
            palA[1] = (byte)minA;
            for (int k = 1; k <= 6; k++) palA[k + 1] = (byte)(((7 - k) * maxA + k * minA) / 7);
            for (int i = 0; i < 16; i++)
            {
                int bestK = 0, bestDiff = int.MaxValue;
                for (int k = 0; k < 8; k++)
                {
                    int d = Math.Abs(pa[i] - palA[k]);
                    if (d < bestDiff) { bestDiff = d; bestK = k; }
                }
                abits |= ((ulong)bestK) << (i * 3);
            }
        }
        for (int k = 0; k < 6; k++) dst[dstOff + 2 + k] = (byte)((abits >> (8 * k)) & 0xFF);

        // Color block
        ushort c0 = 0, c1 = 0;
        if (hasOpaque)
        {
            c0 = To565(pr[maxIdx], pg[maxIdx], pb[maxIdx]);
            c1 = To565(pr[minIdx], pg[minIdx], pb[minIdx]);
        }
        if (c0 < c1) { ushort tmp = c0; c0 = c1; c1 = tmp; }
        dst[dstOff + 8] = (byte)(c0 & 0xFF);
        dst[dstOff + 9] = (byte)(c0 >> 8);
        dst[dstOff + 10] = (byte)(c1 & 0xFF);
        dst[dstOff + 11] = (byte)(c1 >> 8);

        int[] palR = new int[4], palG = new int[4], palB = new int[4];
        palR[0] = ((c0 >> 11) & 31) * 255 / 31; palG[0] = ((c0 >> 5) & 63) * 255 / 63; palB[0] = (c0 & 31) * 255 / 31;
        palR[1] = ((c1 >> 11) & 31) * 255 / 31; palG[1] = ((c1 >> 5) & 63) * 255 / 63; palB[1] = (c1 & 31) * 255 / 31;
        if (c0 > c1)
        {
            palR[2] = (2 * palR[0] + palR[1]) / 3; palG[2] = (2 * palG[0] + palG[1]) / 3; palB[2] = (2 * palB[0] + palB[1]) / 3;
            palR[3] = (palR[0] + 2 * palR[1]) / 3; palG[3] = (palG[0] + 2 * palG[1]) / 3; palB[3] = (palB[0] + 2 * palB[1]) / 3;
        }
        else
        {
            palR[2] = (palR[0] + palR[1]) / 2; palG[2] = (palG[0] + palG[1]) / 2; palB[2] = (palB[0] + palB[1]) / 2;
            palR[3] = 0; palG[3] = 0; palB[3] = 0;
        }

        uint cbits = 0;
        int nCols = (c0 > c1) ? 4 : 3;
        for (int i = 0; i < 16; i++)
        {
            int bestK = 0, bestErr = int.MaxValue;
            for (int k = 0; k < nCols; k++)
            {
                int dr = pr[i] - palR[k], dg = pg[i] - palG[k], db = pb[i] - palB[k];
                int err = dr * dr + dg * dg + db * db;
                if (err < bestErr) { bestErr = err; bestK = k; }
            }
            cbits |= ((uint)bestK) << (i * 2);
        }
        dst[dstOff + 12] = (byte)(cbits & 0xFF);
        dst[dstOff + 13] = (byte)((cbits >> 8) & 0xFF);
        dst[dstOff + 14] = (byte)((cbits >> 16) & 0xFF);
        dst[dstOff + 15] = (byte)((cbits >> 24) & 0xFF);
    }

    private static byte[,] BitmapToArray(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        byte[,] arr = new byte[w, h * 4];
        BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            byte[] row = new byte[bd.Stride];
            for (int y = 0; y < h; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(new IntPtr(bd.Scan0.ToInt64() + (long)y * bd.Stride), row, 0, bd.Stride);
                int yOff = y * 4;
                for (int x = 0; x < w; x++)
                {
                    arr[x, yOff + 0] = row[x * 4 + 2]; // R
                    arr[x, yOff + 1] = row[x * 4 + 1]; // G
                    arr[x, yOff + 2] = row[x * 4 + 0]; // B
                    arr[x, yOff + 3] = row[x * 4 + 3]; // A
                }
            }
        }
        finally { bmp.UnlockBits(bd); }
        return arr;
    }

    public static void Main(string[] args)
    {
        string srcJpg = args[0];
        string outResS = args[1];
        string outPreview = args[2];

        Bitmap cut = null;
        using (Bitmap raw = new Bitmap(srcJpg))
        {
            int rw = raw.Width, rh = raw.Height;
            Color bg = raw.GetPixel(4, 4);
            byte[,] px = BitmapToArray(raw);
            bool[,] visited = new bool[rw, rh];
            bool[,] isBg = new bool[rw, rh];
            Queue<int> q = new Queue<int>(8192);

            int[] seeds = new int[] { 0, rw - 1, (rh - 1) * rw, (rh - 1) * rw + rw - 1 };
            foreach (int s in seeds)
            {
                int sx = s % rw, sy = s / rw;
                visited[sx, sy] = true;
                q.Enqueue(s);
            }

            int[] dx = new int[] { 1, -1, 0, 0 };
            int[] dy = new int[] { 0, 0, 1, -1 };
            while (q.Count > 0)
            {
                int cur = q.Dequeue();
                int x = cur % rw, y = cur / rw;
                int yOff = y * 4;
                int dr = px[x, yOff + 0] - bg.R;
                int dg = px[x, yOff + 1] - bg.G;
                int db = px[x, yOff + 2] - bg.B;
                if (dr * dr + dg * dg + db * db <= 22 * 22)
                {
                    isBg[x, y] = true;
                    for (int d = 0; d < 4; d++)
                    {
                        int nx = x + dx[d], ny = y + dy[d];
                        if (nx >= 0 && nx < rw && ny >= 0 && ny < rh && !visited[nx, ny])
                        {
                            visited[nx, ny] = true;
                            q.Enqueue(ny * rw + nx);
                        }
                    }
                }
            }

            int minX = rw, maxX = -1, minY = rh, maxY = -1;
            cut = new Bitmap(rw, rh, PixelFormat.Format32bppArgb);
            BitmapData cd = cut.LockBits(new Rectangle(0, 0, rw, rh), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            byte[] row = new byte[cd.Stride];
            for (int y = 0; y < rh; y++)
            {
                int yOff = y * 4;
                for (int x = 0; x < rw; x++)
                {
                    if (isBg[x, y])
                    {
                        row[x * 4 + 0] = 0; row[x * 4 + 1] = 0; row[x * 4 + 2] = 0; row[x * 4 + 3] = 0;
                    }
                    else
                    {
                        bool edge = false;
                        for (int d = 0; d < 4; d++)
                        {
                            int nx = x + dx[d], ny = y + dy[d];
                            if (nx >= 0 && nx < rw && ny >= 0 && ny < rh && isBg[nx, ny]) { edge = true; break; }
                        }
                        byte a = 255;
                        if (edge)
                        {
                            int dr = px[x, yOff + 0] - bg.R;
                            int dg = px[x, yOff + 1] - bg.G;
                            int db = px[x, yOff + 2] - bg.B;
                            double dist = Math.Sqrt(dr * dr + dg * dg + db * db);
                            if (dist < 42.0) a = (byte)Math.Max(0, Math.Min(255, (int)((dist - 16.0) / 26.0 * 255.0)));
                        }
                        row[x * 4 + 0] = px[x, yOff + 2];
                        row[x * 4 + 1] = px[x, yOff + 1];
                        row[x * 4 + 2] = px[x, yOff + 0];
                        row[x * 4 + 3] = a;
                        if (a > 24)
                        {
                            if (x < minX) minX = x; if (x > maxX) maxX = x;
                            if (y < minY) minY = y; if (y > maxY) maxY = y;
                        }
                    }
                }
                System.Runtime.InteropServices.Marshal.Copy(row, 0, new IntPtr(cd.Scan0.ToInt64() + (long)y * cd.Stride), cd.Stride);
            }
            cut.UnlockBits(cd);

            // Fit tightly cropped artwork into 2048x1024
            Rectangle srcCrop = Rectangle.FromLTRB(Math.Max(0, minX - 12), Math.Max(0, minY - 12), Math.Min(rw, maxX + 13), Math.Min(rh, maxY + 13));
            using (Bitmap canvas = new Bitmap(2048, 1024, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(canvas))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                float padW = 1920f, padH = 920f;
                float scale = Math.Min(padW / srcCrop.Width, padH / srcCrop.Height);
                float dw = srcCrop.Width * scale, dh = srcCrop.Height * scale;
                g.DrawImage(cut, new RectangleF((2048f - dw) * 0.5f, (1024f - dh) * 0.5f, dw, dh), srcCrop, GraphicsUnit.Pixel);

                using (Bitmap prev = new Bitmap(1024, 512))
                using (Graphics pg = Graphics.FromImage(prev))
                {
                    pg.Clear(Color.FromArgb(255, 24, 28, 36));
                    pg.DrawImage(canvas, 0, 0, 1024, 512);
                    prev.Save(outPreview, ImageFormat.Png);
                }

                byte[] resBytes = new byte[2796240];
                int offset = 0;
                int mw = 2048, mh = 1024;
                for (int mip = 0; mip < 12; mip++)
                {
                    int bw = Math.Max(1, (mw + 3) / 4);
                    int bh = Math.Max(1, (mh + 3) / 4);
                    using (Bitmap mipBmp = new Bitmap(mw, mh, PixelFormat.Format32bppArgb))
                    using (Graphics mg = Graphics.FromImage(mipBmp))
                    {
                        mg.Clear(Color.Transparent);
                        mg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        mg.DrawImage(canvas, 0, 0, mw, mh);
                        byte[,] mipArr = BitmapToArray(mipBmp);
                        for (int by = 0; by < bh; by++)
                        {
                            for (int bx = 0; bx < bw; bx++)
                            {
                                EncodeDxt5Block(mipArr, bx, by, mw, mh, resBytes, offset);
                                offset += 16;
                            }
                        }
                    }
                    mw = Math.Max(1, mw / 2);
                    mh = Math.Max(1, mh / 2);
                }
                Console.WriteLine("Encoded DXT5 total bytes = " + offset + " (expected 2796240)");
                if (offset != 2796240) throw new Exception("Size mismatch: " + offset);
                File.WriteAllBytes(outResS, resBytes);
            }
        }
        if (cut != null) cut.Dispose();
    }
}
