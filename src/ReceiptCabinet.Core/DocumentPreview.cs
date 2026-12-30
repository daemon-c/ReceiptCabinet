using SkiaSharp;

namespace ReceiptCabinet.Core;

public static class DocumentPreview
{
    public static byte[] CropToContent(string path)
    {
        using var source = SKBitmap.Decode(path) ?? throw new InvalidDataException("Cannot decode preview image.");
        var bounds = ContentBounds(source);
        if (bounds.Width <= 0 || bounds.Height <= 0) return File.ReadAllBytes(path);
        using var cropped = new SKBitmap(bounds.Width, bounds.Height, source.ColorType, source.AlphaType);
        if (!source.ExtractSubset(cropped, bounds)) return File.ReadAllBytes(path);
        using var image = SKImage.FromBitmap(cropped);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    static SKRectI ContentBounds(SKBitmap image)
    {
        var step = Math.Max(1, Math.Min(image.Width, image.Height) / 1800);
        var minX = image.Width; var minY = image.Height; var maxX = -1; var maxY = -1;
        for (var y = 0; y < image.Height; y += step)
            for (var x = 0; x < image.Width; x += step)
            {
                var p = image.GetPixel(x, y);
                var luminance = p.Red * .299 + p.Green * .587 + p.Blue * .114;
                if (p.Alpha > 0 && luminance < 242)
                {
                    minX = Math.Min(minX, x); minY = Math.Min(minY, y);
                    maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
                }
            }
        if (maxX < 0) return new SKRectI(0, 0, image.Width, image.Height);
        var margin = Math.Max(24, Math.Min(image.Width, image.Height) / 35);
        return new SKRectI(
            Math.Max(0, minX - margin), Math.Max(0, minY - margin),
            Math.Min(image.Width, maxX + margin + 1), Math.Min(image.Height, maxY + margin + 1));
    }
}
