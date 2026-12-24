using System;
using System.Drawing;
using System.Drawing.Imaging;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using D3DDevice = SharpDX.Direct3D11.Device;

/// <summary>
/// Desktop Duplication backend. The duplicated desktop texture is never kept;
/// only the requested region is copied to a staging texture and then to the
/// caller's 24bpp BGR Bitmap.
/// </summary>
sealed class DxgiScreenCapture : IDisposable
{
    Factory1 factory;
    Adapter1 adapterKeep;
    OutputDuplication duplication;
    D3DDevice device;
    DeviceContext context;
    Rectangle outputBounds;
    Texture2D staging;
    int stagingWidth, stagingHeight;
    bool firstAcquiredFrame = true;

    public bool TryCapture(Rectangle region, Bitmap destination, out bool newFrame)
    {
        newFrame = false;
        if (destination == null || destination.Width != region.Width || destination.Height != region.Height) return false;

        if (duplication == null)
        {
            if (!Initialize(region)) return false;
        }
        else if (!Contains(outputBounds, region))
        {
            Reset();
            if (!Initialize(region)) return false;
        }

        SharpDX.DXGI.Resource desktopResource = null;
        Texture2D desktop = null;
        bool acquired = false;
        try
        {
            OutputDuplicateFrameInformation info;
            Result result = duplication.TryAcquireNextFrame(0, out info, out desktopResource);
            if (result.Code == SharpDX.DXGI.ResultCode.WaitTimeout.Code)
                return true; // no new desktop frame; caller can reuse the last buffer

            if (result.Failure)
            {
                Reset();
                return false;
            }
            acquired = true;
            if (desktopResource == null) return false;
            desktop = desktopResource.QueryInterface<Texture2D>();
            int sx = region.X - outputBounds.Left;
            int sy = region.Y - outputBounds.Top;
            if (sx < 0 || sy < 0 || sx + region.Width > desktop.Description.Width || sy + region.Height > desktop.Description.Height)
            {
                Reset();
                return false;
            }

            EnsureStaging(region.Width, region.Height);
            ResourceRegion sourceBox = new ResourceRegion(sx, sy, 0, sx + region.Width, sy + region.Height, 1);
            context.CopySubresourceRegion(desktop, 0, sourceBox, staging, 0, 0, 0, 0);
            DataBox box = context.MapSubresource(staging, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
            bool anyPixel;
            try
            {
                anyPixel = CopyToBitmap(box, destination, region.Width, region.Height);
            }
            finally
            {
                context.UnmapSubresource(staging, 0);
            }
            if (firstAcquiredFrame)
            {
                firstAcquiredFrame = false;
                // Some drivers hand out an all-zero initial duplication frame.
                // Ignore that one blank frame; the next desktop update is real.
                if (!anyPixel) { newFrame = false; return true; }
            }
            newFrame = true;
            return true;
        }
        catch
        {
            Reset();
            return false;
        }
        finally
        {
            if (desktop != null) desktop.Dispose();
            if (desktopResource != null) desktopResource.Dispose();
            if (acquired && duplication != null)
            {
                try { duplication.ReleaseFrame(); } catch { Reset(); }
            }
        }
    }

    bool Initialize(Rectangle region)
    {
        Reset();
        try
        {
            if (factory == null) factory = new Factory1();
            int adapterCount = factory.GetAdapterCount1();
            for (int ai = 0; ai < adapterCount; ai++)
            {
                Adapter1 adapter = null;
                try { adapter = factory.GetAdapter1(ai); }
                catch { continue; }
                int outputCount;
                try { outputCount = adapter.GetOutputCount(); }
                catch { adapter.Dispose(); continue; }

                for (int oi = 0; oi < outputCount; oi++)
                {
                    Output candidate = null;
                    D3DDevice candidateDevice = null;
                    OutputDuplication candidateDuplication = null;
                    try
                    {
                        candidate = adapter.GetOutput(oi);
                        OutputDescription desc = candidate.Description;
                        if (desc.Rotation != DisplayModeRotation.Identity) continue;
                        Rectangle bounds = new Rectangle(desc.DesktopBounds.Left, desc.DesktopBounds.Top, desc.DesktopBounds.Right - desc.DesktopBounds.Left, desc.DesktopBounds.Bottom - desc.DesktopBounds.Top);
                        if (!Contains(bounds, region)) continue;
                        candidateDevice = new D3DDevice(adapter, DeviceCreationFlags.BgraSupport);
                        Output1 output1 = candidate.QueryInterface<Output1>();
                        try { candidateDuplication = output1.DuplicateOutput(candidateDevice); }
                        finally { output1.Dispose(); }
                        if (candidateDuplication == null) continue;

                        device = candidateDevice;
                        context = candidateDevice.ImmediateContext;
                        duplication = candidateDuplication;
                        outputBounds = bounds;
                        adapterKeep = adapter; adapter = null;
                        candidateDevice = null;
                        candidateDuplication = null;
                        return true;
                    }
                    catch
                    {
                    }
                    finally
                    {
                        if (candidate != null) candidate.Dispose();
                        if (candidateDuplication != null) candidateDuplication.Dispose();
                        if (candidateDevice != null) candidateDevice.Dispose();
                    }
                }
                adapter.Dispose();
            }
        }
        catch
        {
        }
        Reset();
        return false;
    }

    void EnsureStaging(int width, int height)
    {
        if (staging != null && stagingWidth == width && stagingHeight == height) return;
        if (staging != null) { try { staging.Dispose(); } catch { } staging = null; }
        Texture2DDescription desc = new Texture2DDescription
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CpuAccessFlags = CpuAccessFlags.Read,
            OptionFlags = ResourceOptionFlags.None
        };
        staging = new Texture2D(device, desc);
        stagingWidth = width;
        stagingHeight = height;
    }

    static bool CopyToBitmap(DataBox box, Bitmap destination, int width, int height)
    {
        bool any = false;
        BitmapData data = destination.LockBits(new Rectangle(0, 0, destination.Width, destination.Height),
            ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        try
        {
            unsafe
            {
                byte* src = (byte*)box.DataPointer;
                byte* dst = (byte*)data.Scan0;
                for (int y = 0; y < height; y++)
                {
                    byte* s = src + (long)y * box.RowPitch;
                    byte* d = dst + (long)y * data.Stride;
                    for (int x = 0; x < width; x++)
                    {
                        byte b = s[x * 4], g = s[x * 4 + 1], r = s[x * 4 + 2];
                        if ((b | g | r) != 0) any = true;
                        d[x * 3] = b;
                        d[x * 3 + 1] = g;
                        d[x * 3 + 2] = r;
                    }
                }
            }
        }
        finally
        {
            try { destination.UnlockBits(data); } catch { }
        }
        return any;
    }

    static bool Contains(Rectangle outer, Rectangle inner)
    {
        return inner.Width > 0 && inner.Height > 0 &&
               inner.X >= outer.X && inner.Y >= outer.Y &&
               inner.X + inner.Width <= outer.X + outer.Width &&
               inner.Y + inner.Height <= outer.Y + outer.Height;
    }

    void Reset()
    {
        try { if (staging != null) staging.Dispose(); } catch { }
        staging = null;
        stagingWidth = stagingHeight = 0;
        try { if (duplication != null) duplication.Dispose(); } catch { }
        duplication = null;
        try { if (context != null) context.Dispose(); } catch { }
        context = null;
        try { if (device != null) device.Dispose(); } catch { }
        device = null;
        try { if (adapterKeep != null) adapterKeep.Dispose(); } catch { }
        adapterKeep = null;
        outputBounds = Rectangle.Empty;
        firstAcquiredFrame = true;
    }

    public void Dispose()
    {
        Reset();
        try { if (factory != null) factory.Dispose(); } catch { }
        factory = null;
    }
}
