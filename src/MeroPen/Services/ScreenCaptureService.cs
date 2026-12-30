using Avalonia;
using AvaloniaBitmap = Avalonia.Media.Imaging.Bitmap;
using DrawingBitmap = System.Drawing.Bitmap;

namespace MeroPen.Services;

public static class ScreenCaptureService
{
    public static AvaloniaBitmap Capture(PixelRect bounds)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Freeze screen is currently implemented for Windows.");

        var width = Math.Max(1, bounds.Width);
        var height = Math.Max(1, bounds.Height);
        using var bitmap = new DrawingBitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(bounds.X, bounds.Y, 0, 0, new System.Drawing.Size(width, height), System.Drawing.CopyPixelOperation.SourceCopy);
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        stream.Position = 0;
        return new AvaloniaBitmap(stream);
    }
}
