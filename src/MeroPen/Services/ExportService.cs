using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MeroPen.Models;
using MeroPen.Rendering;

namespace MeroPen.Services;

public static class ExportService
{
    public static RenderTargetBitmap Render(
        BackgroundMode mode,
        Bitmap? frozenBackground,
        IReadOnlyList<Annotation> shapes,
        double widthDip,
        double heightDip,
        double scaling)
    {
        var width = Math.Max(1.0, widthDip);
        var height = Math.Max(1.0, heightDip);
        var scale = scaling > 0 ? scaling : 1.0;
        var pixelWidth = Math.Max(1, (int)Math.Round(width * scale));
        var pixelHeight = Math.Max(1, (int)Math.Round(height * scale));

        var bitmap = new RenderTargetBitmap(new PixelSize(pixelWidth, pixelHeight), new Vector(96 * scale, 96 * scale));
        using (var context = bitmap.CreateDrawingContext())
        {
            var bounds = new Rect(0, 0, width, height);
            switch (mode)
            {
                case BackgroundMode.Freeze when frozenBackground is not null:
                    context.DrawImage(frozenBackground, bounds);
                    break;
                case BackgroundMode.Whiteboard:
                    context.FillRectangle(Brushes.White, bounds);
                    break;
                case BackgroundMode.Blackboard:
                    context.FillRectangle(new SolidColorBrush(Color.Parse("#0B0D12")), bounds);
                    break;
            }

            foreach (var shape in shapes)
                AnnotationRenderer.Render(context, shape);
        }

        return bitmap;
    }
}
