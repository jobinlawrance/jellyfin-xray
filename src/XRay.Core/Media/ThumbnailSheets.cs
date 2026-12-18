using XRay.Core.Imaging;

namespace XRay.Core.Media;

/// <summary>Small pictures of a title at regular intervals, laid out in grids, such as Jellyfin's trickplay images.</summary>
/// <param name="Files">The grids in order.</param>
/// <param name="Width">Width of one picture.</param>
/// <param name="Height">Height of one picture.</param>
/// <param name="Columns">Pictures across a grid.</param>
/// <param name="Rows">Pictures down a full grid.</param>
/// <param name="Count">Pictures in all the grids.</param>
/// <param name="Interval">Seconds between pictures.</param>
public sealed record ThumbnailSheets(IReadOnlyList<string> Files, int Width, int Height, int Columns, int Rows, int Count, double Interval)
{
    // Enlarging lets the detector find faces that would otherwise be too small for it.
    private const int Enlargement = 2;

    public IEnumerable<RgbFrame> Read()
    {
        var index = 0;
        foreach (var file in Files)
        {
            using var sheet = ImageLoader.Open(file) ?? throw new InvalidDataException($"Could not read {file}.");
            for (var cell = 0; cell < Columns * Rows && index < Count; cell++, index++)
            {
                var left = cell % Columns * Width;
                var top = cell / Columns * Height;
                if (left + Width > sheet.Width || top + Height > sheet.Height)
                {
                    break;
                }

                yield return ImageLoader.Crop(sheet, left, top, Width, Height, Enlargement) with { Time = index * Interval };
            }
        }
    }
}
