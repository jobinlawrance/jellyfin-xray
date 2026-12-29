using SkiaSharp;

namespace XRay.Core.Imaging;

/// <summary>Loads still images (cast headshots and thumbnails) into the pipeline's frame format.</summary>
public static class ImageLoader
{
    /// <summary>Decodes an image file, shrinking it so its longest side is at most <paramref name="maxSide"/>.</summary>
    /// <returns>The image, or null if the file cannot be decoded.</returns>
    public static RgbFrame? Load(string path, int maxSide = 1280)
    {
        using var decoded = SKBitmap.Decode(path);
        if (decoded is null)
        {
            return null;
        }

        var scale = Math.Min(1.0, (double)maxSide / Math.Max(decoded.Width, decoded.Height));
        var info = new SKImageInfo(
            Math.Max(1, (int)(decoded.Width * scale)),
            Math.Max(1, (int)(decoded.Height * scale)),
            SKColorType.Rgba8888,
            SKAlphaType.Unpremul);

        using var bitmap = decoded.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        if (bitmap is null)
        {
            return null;
        }

        return ToFrame(bitmap);
    }

    internal static SKBitmap? Open(string path) => SKBitmap.Decode(path);

    /// <summary>Cuts out part of an image and enlarges it.</summary>
    internal static RgbFrame Crop(SKBitmap source, int left, int top, int width, int height, int enlargement)
    {
        using var target = new SKBitmap(new SKImageInfo(width * enlargement, height * enlargement, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using var image = SKImage.FromBitmap(source);
        using (var canvas = new SKCanvas(target))
        {
            canvas.DrawImage(
                image,
                SKRect.Create(left, top, width, height),
                SKRect.Create(target.Width, target.Height),
                new SKSamplingOptions(SKCubicResampler.Mitchell));
        }

        return ToFrame(target);
    }

    /// <summary>Compresses a frame to WebP, for keeping.</summary>
    internal static byte[] ToWebP(RgbFrame frame, int quality)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(frame.Width, frame.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        var rgba = bitmap.GetPixelSpan();
        var pixels = frame.Pixels;
        for (var y = 0; y < frame.Height; y++)
        {
            var row = y * bitmap.RowBytes;
            for (var x = 0; x < frame.Width; x++)
            {
                var from = ((y * frame.Width) + x) * 3;
                var to = row + (x * 4);
                rgba[to] = pixels[from];
                rgba[to + 1] = pixels[from + 1];
                rgba[to + 2] = pixels[from + 2];
                rgba[to + 3] = 255;
            }
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Webp, quality);
        return data.ToArray();
    }

    /// <summary>Reads a frame kept by <see cref="ToWebP"/>.</summary>
    internal static RgbFrame FromWebP(byte[] webp, double time)
    {
        using var decoded = SKBitmap.Decode(webp) ?? throw new InvalidDataException("A kept frame is damaged.");
        using var bitmap = decoded.ColorType == SKColorType.Rgba8888 ? null : decoded.Copy(SKColorType.Rgba8888);
        return ToFrame(bitmap ?? decoded) with { Time = time };
    }

    private static RgbFrame ToFrame(SKBitmap bitmap)
    {
        var rgba = bitmap.GetPixelSpan();
        var rgb = new byte[bitmap.Width * bitmap.Height * 3];
        for (var y = 0; y < bitmap.Height; y++)
        {
            var row = rgba.Slice(y * bitmap.RowBytes, bitmap.Width * 4);
            var target = y * bitmap.Width * 3;
            for (var x = 0; x < bitmap.Width; x++)
            {
                rgb[target++] = row[x * 4];
                rgb[target++] = row[(x * 4) + 1];
                rgb[target++] = row[(x * 4) + 2];
            }
        }

        return new RgbFrame(bitmap.Width, bitmap.Height, rgb);
    }
}
