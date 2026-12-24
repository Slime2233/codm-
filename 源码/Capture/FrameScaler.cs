using System;
using System.Drawing;
using System.Drawing.Imaging;

/// <summary>
/// Locked 24bpp source view used for the hot capture pipeline. One LockBits
/// call per frame replaces the previous per-region GDI+ DrawImage scaling.
/// </summary>
sealed unsafe class FrameSource : IDisposable
{
    readonly Bitmap bitmap;
    BitmapData data;
    byte* scan0;
    readonly int width, height, stride;

    public FrameSource(Bitmap source)
    {
        if (source == null) throw new ArgumentNullException("source");
        bitmap = source;
        width = source.Width;
        height = source.Height;
        data = source.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        scan0 = (byte*)data.Scan0;
        stride = data.Stride;
    }

    public int Width { get { return width; } }
    public int Height { get { return height; } }
    public int Stride { get { return stride; } }
    public byte* Scan0 { get { return scan0; } }

    public void Dispose()
    {
        if (data != null)
        {
            try { bitmap.UnlockBits(data); } catch { }
            data = null;
        }
    }
}

static unsafe class FrameScaler
{
    /// <summary>
    /// Copy srcRect from a locked source into dst at the given destination box.
    /// Equal sizes are a plain row copy; upscaling is nearest-neighbour and
    /// downscaling uses area sampling.
    /// </summary>
    public static void CopyScaled(FrameSource source, Rectangle srcRect, Bitmap dst, int dstX, int dstY, int dstW, int dstH)
    {
        if (source == null) throw new ArgumentNullException("source");
        if (dst == null) throw new ArgumentNullException("dst");
        if (dstW <= 0 || dstH <= 0) throw new ArgumentOutOfRangeException("dstW");
        if (srcRect.Width <= 0 || srcRect.Height <= 0) throw new ArgumentOutOfRangeException("srcRect");
        if (srcRect.X < 0 || srcRect.Y < 0 || srcRect.X + srcRect.Width > source.Width || srcRect.Y + srcRect.Height > source.Height)
            throw new ArgumentOutOfRangeException("srcRect");

        BitmapData d = dst.LockBits(new Rectangle(0, 0, dst.Width, dst.Height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        try
        {
            byte* db = (byte*)d.Scan0;
            int ds = d.Stride;
            if (dstX < 0 || dstY < 0 || dstX + dstW > dst.Width || dstY + dstH > dst.Height)
                throw new ArgumentOutOfRangeException("dstX");

            byte* sb = source.Scan0;
            int ss = source.Stride;
            int x0 = srcRect.X, y0 = srcRect.Y, sw = srcRect.Width, sh = srcRect.Height;

            if (sw == dstW && sh == dstH)
            {
                int rowBytes = sw * 3;
                for (int y = 0; y < sh; y++)
                {
                    Buffer.MemoryCopy(sb + (long)(y0 + y) * ss + x0 * 3,
                                      db + (long)(dstY + y) * ds + dstX * 3, rowBytes, rowBytes);
                }
                return;
            }

            bool upscale = dstW >= sw && dstH >= sh;
            if (upscale)
            {
                for (int y = 0; y < dstH; y++)
                {
                    int sy = y0 + (int)((long)y * sh / dstH);
                    byte* srow = sb + (long)sy * ss + x0 * 3;
                    byte* drow = db + (long)(dstY + y) * ds + dstX * 3;
                    for (int x = 0; x < dstW; x++)
                    {
                        int sx = (int)((long)x * sw / dstW);
                        byte* sp = srow + sx * 3;
                        byte* dp = drow + x * 3;
                        dp[0] = sp[0]; dp[1] = sp[1]; dp[2] = sp[2];
                    }
                }
                return;
            }

            // Area average for downscaling. For mixed-axis scales the "small"
            // axis naturally samples one source pixel per destination row/column.
            for (int y = 0; y < dstH; y++)
            {
                int sy0 = y0 + (int)((long)y * sh / dstH);
                int sy1 = y0 + (int)((long)(y + 1) * sh / dstH);
                if (sy1 <= sy0) sy1 = sy0 + 1;
                if (sy1 > y0 + sh) sy1 = y0 + sh;
                byte* drow = db + (long)(dstY + y) * ds + dstX * 3;
                for (int x = 0; x < dstW; x++)
                {
                    int sx0 = x0 + (int)((long)x * sw / dstW);
                    int sx1 = x0 + (int)((long)(x + 1) * sw / dstW);
                    if (sx1 <= sx0) sx1 = sx0 + 1;
                    if (sx1 > x0 + sw) sx1 = x0 + sw;
                    long sum0 = 0, sum1 = 0, sum2 = 0, count = 0;
                    for (int sy = sy0; sy < sy1; sy++)
                    {
                        byte* sp = sb + (long)sy * ss + sx0 * 3;
                        for (int sx = sx0; sx < sx1; sx++, sp += 3)
                        {
                            sum0 += sp[0]; sum1 += sp[1]; sum2 += sp[2]; count++;
                        }
                    }
                    byte* dp = drow + x * 3;
                    if (count == 0) { dp[0] = dp[1] = dp[2] = 0; }
                    else { dp[0] = (byte)(sum0 / count); dp[1] = (byte)(sum1 / count); dp[2] = (byte)(sum2 / count); }
                }
            }
        }
        finally
        {
            try { dst.UnlockBits(d); } catch { }
        }
    }

    /// <summary>Fast, allocation-free frame fingerprint for unchanged-frame elision.</summary>
    public static ulong Fingerprint(FrameSource source)
    {
        if (source == null) return 0;
        byte* basePtr = source.Scan0;
        int stride = source.Stride;
        int rowBytes = source.Width * 3;
        ulong h = 14695981039346656037UL;
        for (int y = 0; y < source.Height; y++)
        {
            byte* row = basePtr + (long)y * stride;
            for (int x = 0; x < rowBytes; x++)
            {
                h ^= row[x];
                h *= 1099511628211UL;
            }
        }
        return h;
    }

    public static void Fill(Bitmap dst, byte b, byte g, byte r)
    {
        if (dst == null) return;
        BitmapData d = dst.LockBits(new Rectangle(0, 0, dst.Width, dst.Height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        try
        {
            byte* basePtr = (byte*)d.Scan0;
            for (int y = 0; y < dst.Height; y++)
            {
                byte* row = basePtr + (long)y * d.Stride;
                for (int x = 0; x < dst.Width; x++)
                {
                    row[x * 3] = b; row[x * 3 + 1] = g; row[x * 3 + 2] = r;
                }
            }
        }
        finally
        {
            try { dst.UnlockBits(d); } catch { }
        }
    }
}
